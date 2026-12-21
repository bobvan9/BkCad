using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BkCad.Update;

namespace BkCad.UpdateHost;

/// <summary>
/// Named pipe listener for the BkCad update client plus the daily 03:00 timer.
/// Requests only carry a reason string; the service itself asks the release
/// feed for the installer and verifies its size and SHA-256, so a local user
/// cannot point the SYSTEM service at an arbitrary MSI or command.
/// </summary>
internal sealed class UpdateHostServer
{
    private readonly UpdateHostPaths _paths;
    private readonly UpdateEngine _engine;
    private readonly Func<string> _currentVersion;
    private readonly Func<bool> _appRunning;
    private readonly Action<string> _log;
    private readonly string _pipeName;
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private NamedPipeServerStream? _listening;

    public UpdateHostServer(
        UpdateHostPaths paths, UpdateEngine engine, Action<string> log,
        Func<string>? currentVersion = null, Func<bool>? appRunning = null, string? pipeName = null)
    {
        _paths = paths;
        _engine = engine;
        _log = log;
        _currentVersion = currentVersion ?? InstalledAppVersion.Resolve;
        _appRunning = appRunning ?? AppProcess.IsRunning;
        _pipeName = string.IsNullOrEmpty(pipeName) ? UpdateServiceDefaults.PipeName : pipeName;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var pipeTask = AcceptLoopAsync(ct);
        var dailyTask = DailyLoopAsync(ct);
        try
        {
            await Task.WhenAll(pipeTask, dailyTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        NamedPipeServerStream? listen = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                listen = CreatePipe();
                _listening = listen;
                await listen.WaitForConnectionAsync(ct).ConfigureAwait(false);
                _listening = null;
                var connected = listen;
                listen = null;
                _ = Task.Run(() => HandleConnectionAsync(connected, ct), CancellationToken.None);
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

    private async Task DailyLoopAsync(CancellationToken ct)
    {
        var next = UpdateSchedule.NextDaily(DateTime.Now);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            var now = DateTime.Now;
            if (now < next) continue;
            do
            {
                next = next.AddDays(1);
            } while (next <= now);
            if (_appRunning())
            {
                // A running app runs its own 03:00 update after checking unsaved work;
                // it requests this service instead of downloading in-process.
                _log("daily update skipped: BkCad.App is running and handles its own daily update.");
                continue;
            }
            await RunScheduledUpdateAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task RunScheduledUpdateAsync(CancellationToken ct)
    {
        if (!await _updateGate.WaitAsync(0, ct).ConfigureAwait(false)) return;
        try
        {
            string current = _currentVersion();
            if (string.IsNullOrEmpty(current))
            {
                _log("daily update skipped: the installed BkCad version could not be determined.");
                return;
            }
            _log($"daily update starting (installed {current}).");
            var outcome = await _engine.RunAsync(current, "daily", emit: null, ct).ConfigureAwait(false);
            LogOutcome("daily", outcome);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log("daily update failed: " + ex.Message);
        }
        finally
        {
            _updateGate.Release();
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

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                string? line;
                bool tooLarge;
                (line, tooLarge) = await ReadRequestLineAsync(reader, ct)
                    .WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                if (tooLarge)
                {
                    await WriteMessageAsync(pipe, Error("Request too large."), ct).ConfigureAwait(false);
                    return;
                }
                if (line == null) return;
                UpdateRequest? request;
                try
                {
                    request = UpdateProtocol.Deserialize<UpdateRequest>(line);
                }
                catch (JsonException)
                {
                    request = null;
                }
                if (request == null)
                {
                    await WriteMessageAsync(pipe, Error("Malformed request."), ct).ConfigureAwait(false);
                    return;
                }
                if (request.Version != UpdateProtocol.Version)
                {
                    await WriteMessageAsync(pipe, Error($"Unsupported protocol version {request.Version}."), ct).ConfigureAwait(false);
                    return;
                }
                string command = (request.Command ?? "").Trim();
                if (string.Equals(command, UpdateCommands.Ping, StringComparison.OrdinalIgnoreCase))
                {
                    await WriteMessageAsync(pipe, new UpdateMessage
                    {
                        Type = UpdateMessageTypes.Pong,
                        Ok = true,
                        ServiceVersion = UpdateEngineVersion.Current,
                    }, ct).ConfigureAwait(false);
                    return;
                }
                if (string.Equals(command, UpdateCommands.Update, StringComparison.OrdinalIgnoreCase))
                {
                    await HandleUpdateAsync(pipe, request, ct).ConfigureAwait(false);
                    return;
                }
                await WriteMessageAsync(pipe, Error($"Unknown command '{request.Command}'."), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException)
            {
                _log("pipe connection ended: " + ex.Message);
            }
        }
    }

    private async Task HandleUpdateAsync(NamedPipeServerStream pipe, UpdateRequest request, CancellationToken ct)
    {
        if (!await _updateGate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            await WriteMessageAsync(pipe, new UpdateMessage
            {
                Type = UpdateMessageTypes.Result,
                Updated = false,
                Error = "An update is already in progress.",
                ServiceVersion = UpdateEngineVersion.Current,
            }, ct).ConfigureAwait(false);
            return;
        }
        try
        {
            var channel = Channel.CreateUnbounded<UpdateMessage>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true,
            });
            async Task PumpAsync()
            {
                try
                {
                    await foreach (var message in channel.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                    {
                        using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        writeCts.CancelAfter(TimeSpan.FromSeconds(15));
                        await WriteMessageAsync(pipe, message, writeCts.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
                {
                    // The client went away or stopped reading; keep the update going or winding down.
                }
            }
            var pump = PumpAsync();
            string reason = CleanReason(request.Reason);
            UpdateEngineOutcome outcome;
            string current = _currentVersion();
            if (string.IsNullOrEmpty(current))
            {
                outcome = new UpdateEngineOutcome(false, null, "Could not determine the installed BkCad version.");
            }
            else
            {
                _log($"update requested ({reason}); installed version {current}.");
                try
                {
                    outcome = await _engine.RunAsync(current, reason,
                        message => channel.Writer.TryWrite(message), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    channel.Writer.TryWrite(Result(new UpdateEngineOutcome(false, null, "cancelled")));
                    channel.Writer.TryComplete();
                    await pump.ConfigureAwait(false);
                    return;
                }
                catch (Exception ex)
                {
                    _log("update failed: " + ex);
                    outcome = new UpdateEngineOutcome(false, null, ex.Message);
                }
            }
            channel.Writer.TryWrite(Result(outcome));
            channel.Writer.TryComplete();
            await pump.ConfigureAwait(false);
            LogOutcome(reason, outcome);
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private static UpdateMessage Result(UpdateEngineOutcome outcome) => new()
    {
        Type = UpdateMessageTypes.Result,
        Updated = outcome.Updated,
        ReleaseVersion = outcome.ReleaseVersion,
        Error = outcome.Error,
        ServiceVersion = UpdateEngineVersion.Current,
    };

    private static UpdateMessage Error(string message) => new()
    {
        Type = UpdateMessageTypes.Error,
        Error = message,
        ServiceVersion = UpdateEngineVersion.Current,
    };

    private void LogOutcome(string reason, UpdateEngineOutcome outcome)
    {
        if (outcome.Updated)
            _log($"update ({reason}): silent installer started for {outcome.ReleaseVersion}.");
        else if (outcome.Error != null)
            _log($"update ({reason}) failed: {outcome.Error}");
        else
            _log($"update ({reason}): already up to date.");
    }

    private static string CleanReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "client";
        var chars = new List<char>(32);
        foreach (char c in reason.Trim())
        {
            if (char.IsControl(c) || chars.Count >= 64) break;
            chars.Add(c);
        }
        var cleaned = new string(chars.ToArray()).Trim();
        return cleaned.Length == 0 ? "client" : cleaned;
    }

    private static async Task<(string? Line, bool TooLarge)> ReadRequestLineAsync(StreamReader reader, CancellationToken ct)
    {
        var line = new StringBuilder(256);
        var buffer = new char[256];
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0) return (line.Length > 0 ? line.ToString() : null, false);
            for (int i = 0; i < read; i++)
            {
                char c = buffer[i];
                if (c == '\n')
                {
                    if (line.Length > 0 && line[^1] == '\r') line.Length--;
                    return (line.ToString(), false);
                }
                if (line.Length >= UpdateProtocol.MaxRequestChars) return (null, true);
                line.Append(c);
            }
        }
    }

    private static async Task WriteMessageAsync(NamedPipeServerStream pipe, UpdateMessage message, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(UpdateProtocol.Serialize(message) + "\n");
        await pipe.WriteAsync(bytes, ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
    }
}
