using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using BkCad.Remote;

namespace BkCad.RemoteHost;

internal sealed class RemoteHostServer
{
    private const int MaxRequestChars = 4096;
    private readonly RemoteHostSupervisor _supervisor;
    private readonly Action<string> _log;
    private readonly string _pipeName;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private NamedPipeServerStream? _listening;

    public RemoteHostServer(RemoteHostSupervisor supervisor, Action<string> log, string? pipeName = null)
    {
        _supervisor = supervisor;
        _log = log;
        _pipeName = pipeName ?? RemoteProtocol.PipeName;
    }

    public void Stop()
    {
        try { _stop.Cancel(); } catch (ObjectDisposedException) { }
        try { _listening?.Dispose(); } catch (ObjectDisposedException) { }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _supervisor.Start();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        var token = linked.Token;
        NamedPipeServerStream? listen = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                listen = CreatePipe();
                _listening = listen;
                await listen.WaitForConnectionAsync(token).ConfigureAwait(false);
                _listening = null;
                var connected = listen;
                listen = null;
                _ = Task.Run(() => HandleConnectionAsync(connected), CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            _listening = null;
            listen?.Dispose();
            try { await _supervisor.StopAsync().ConfigureAwait(false); }
            catch (Exception ex) { _log("stopping remote supervisor failed: " + ex.Message); }
        }
    }

    private NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var interactive = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
        security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(admins, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(interactive, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        SecurityIdentifier? creator = WindowsIdentity.GetCurrent().User;
        if (creator != null && creator != system && creator != admins)
        {
            security.AddAccessRule(new PipeAccessRule(creator,
                PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        }
        return NamedPipeServerStreamAcl.Create(
            _pipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe)
    {
        await using (pipe)
        {
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                string? line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                RemoteResponse response;
                if (line == null)
                {
                    response = Fail(RemoteErrorCodes.InvalidRequest, "Empty request.");
                }
                else if (line.Length > MaxRequestChars)
                {
                    response = Fail(RemoteErrorCodes.InvalidRequest, "Request too large.");
                }
                else
                {
                    RemoteRequest? request;
                    try
                    {
                        request = RemoteProtocol.Deserialize<RemoteRequest>(line);
                    }
                    catch (JsonException)
                    {
                        request = null;
                    }
                    response = request == null
                        ? Fail(RemoteErrorCodes.InvalidRequest, "Malformed request.")
                        : await DispatchAsync(request).ConfigureAwait(false);
                }
                byte[] bytes = Encoding.UTF8.GetBytes(RemoteProtocol.Serialize(response) + "\n");
                await pipe.WriteAsync(bytes).ConfigureAwait(false);
                await pipe.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException)
            {
                _log("pipe connection ended: " + ex.Message);
            }
        }
    }

    private async Task<RemoteResponse> DispatchAsync(RemoteRequest request)
    {
        if (request.Version != RemoteProtocol.Version)
            return Fail(RemoteErrorCodes.Unsupported, $"Unsupported protocol version {request.Version}.");
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            string command = (request.Command ?? "").Trim();
            if (string.Equals(command, RemoteCommands.Ping, StringComparison.OrdinalIgnoreCase))
                return new RemoteResponse { Ok = true };
            if (string.Equals(command, RemoteCommands.Status, StringComparison.OrdinalIgnoreCase))
                return Ok(_supervisor.Snapshot());
            if (string.Equals(command, RemoteCommands.GetId, StringComparison.OrdinalIgnoreCase))
                return Ok(_supervisor.RefreshId());
            if (string.Equals(command, RemoteCommands.Configure, StringComparison.OrdinalIgnoreCase))
                return Ok(_supervisor.Configure(request));
            if (string.Equals(command, RemoteCommands.Restart, StringComparison.OrdinalIgnoreCase))
                return Ok(_supervisor.Restart());
            if (string.Equals(command, RemoteCommands.LinkHost, StringComparison.OrdinalIgnoreCase))
                return Ok(_supervisor.LinkHost(request));
            return Fail(RemoteErrorCodes.InvalidRequest, $"Unknown command '{request.Command}'.");
        }
        catch (ArgumentException ex)
        {
            return Fail(RemoteErrorCodes.InvalidConfig, ex.Message);
        }
        catch (Exception ex)
        {
            _log($"{request.Command} failed: {ex}");
            return Fail(RemoteErrorCodes.ServiceError, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static RemoteResponse Ok(RemoteStatusDto status) => new() { Ok = true, Status = status };

    private static RemoteResponse Fail(string code, string error) => new()
    {
        Ok = false,
        Code = code,
        Error = error,
    };
}
