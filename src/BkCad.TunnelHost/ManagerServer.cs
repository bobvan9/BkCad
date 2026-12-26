using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using BkCad.Tunnel;

namespace BkCad.TunnelHost;

internal sealed class ManagerServer
{
    private readonly TunnelManager _manager;
    private readonly string _pipeName;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private NamedPipeServerStream? _listening;

    public ManagerServer(
        IScm scm, TunnelPaths paths, string hostExePath, Action<string> log,
        string? pipeName = null, Func<string, TunnelStats?>? stats = null)
    {
        _manager = new TunnelManager(scm, paths, hostExePath, log, stats);
        _pipeName = pipeName ?? TunnelProtocol.PipeName;
        _log = log;
    }

    public TunnelManager Manager => _manager;

    public void Stop()
    {
        try { _stop.Cancel(); } catch (ObjectDisposedException) { }
        try { _listening?.Dispose(); } catch (ObjectDisposedException) { }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            _manager.ReconcileOnStartup();
        }
        catch (Exception ex)
        {
            _log("reconcile failed: " + ex.Message);
        }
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
                TunnelResponse response;
                if (line == null)
                {
                    response = Fail(TunnelErrorCodes.InvalidRequest, "Empty request.");
                }
                else if (line.Length > TunnelConfigPolicy.MaxConfigChars * 2 + 4096)
                {
                    response = Fail(TunnelErrorCodes.InvalidRequest, "Request too large.");
                }
                else
                {
                    TunnelRequest? request;
                    try
                    {
                        request = TunnelProtocol.Deserialize<TunnelRequest>(line);
                    }
                    catch (JsonException)
                    {
                        request = null;
                    }
                    response = request == null
                        ? Fail(TunnelErrorCodes.InvalidRequest, "Malformed request.")
                        : await DispatchAsync(request).ConfigureAwait(false);
                }
                byte[] bytes = Encoding.UTF8.GetBytes(TunnelProtocol.Serialize(response) + "\n");
                await pipe.WriteAsync(bytes).ConfigureAwait(false);
                await pipe.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException)
            {
                _log("pipe connection ended: " + ex.Message);
            }
        }
    }

    private async Task<TunnelResponse> DispatchAsync(TunnelRequest request)
    {
        if (request.Version != TunnelProtocol.Version)
            return Fail(TunnelErrorCodes.Unsupported, $"Unsupported protocol version {request.Version}.");
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            string command = (request.Command ?? "").Trim().ToLowerInvariant();
            switch (command)
            {
                case TunnelCommands.Ping:
                    return new TunnelResponse { Ok = true };
                case TunnelCommands.Apply:
                    return _manager.Apply(request.Name, request.Config);
                case TunnelCommands.Start:
                    return _manager.Start(request.Name);
                case TunnelCommands.Stop:
                    return _manager.Stop(request.Name);
                case TunnelCommands.Remove:
                    return _manager.Remove(request.Name);
                case TunnelCommands.Status:
                    return string.IsNullOrEmpty(request.Name) ? _manager.ListStatus() : _manager.Status(request.Name);
                case TunnelCommands.Reconcile:
                    _manager.Reconcile();
                    return _manager.ListStatus();
                default:
                    return Fail(TunnelErrorCodes.InvalidRequest, $"Unknown command '{request.Command}'.");
            }
        }
        catch (Exception ex)
        {
            _log($"{request.Command} failed: {ex}");
            return Fail(TunnelErrorCodes.ServiceError, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static TunnelResponse Fail(string code, string error) => new()
    {
        Ok = false,
        Code = code,
        Error = error,
    };
}
