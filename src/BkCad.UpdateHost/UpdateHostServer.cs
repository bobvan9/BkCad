using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BkCad.Update;

namespace BkCad.UpdateHost;

/// <summary>
/// Named pipe listener for the BkCad update client plus the daily update timer
/// (a random time inside the 02:00–05:00 local window) and the 05:00 log upload.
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
    private readonly Func<ReleaseInfo, CancellationToken, Task<bool>> _dailyNotice;
    private readonly Func<CancellationToken, Task> _dailyLogUpload;
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private readonly SemaphoreSlim _logUploadGate = new(1, 1);
    private NamedPipeServerStream? _listening;

    public UpdateHostServer(
        UpdateHostPaths paths, UpdateEngine engine, Action<string> log,
        Func<string>? currentVersion = null, Func<bool>? appRunning = null, string? pipeName = null,
        Func<ReleaseInfo, CancellationToken, Task<bool>>? dailyNotice = null,
        Func<CancellationToken, Task>? dailyLogUpload = null)
    {
        _paths = paths;
        _engine = engine;
        _log = log;
        _currentVersion = currentVersion ?? InstalledAppVersion.Resolve;
        _appRunning = appRunning ?? AppProcess.IsRunning;
        _pipeName = string.IsNullOrEmpty(pipeName) ? UpdateServiceDefaults.PipeName : pipeName;
        _dailyNotice = dailyNotice ?? ShowDailyNoticeAsync;
        _dailyLogUpload = dailyLogUpload ?? RunLogUploadProcessAsync;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var pipeTask = AcceptLoopAsync(ct);
        var dailyTask = DailyLoopAsync(ct);
        var logUploadTask = LogUploadLoopAsync(ct);
        try
        {
            await Task.WhenAll(pipeTask, dailyTask, logUploadTask).ConfigureAwait(false);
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
            next = UpdateSchedule.NextDaily(now.Date.AddDays(1));
            if (_appRunning())
            {
                // A running app runs its own daily update in the 02:00–05:00 window;
                // it requests this service instead of downloading in-process.
                _log("daily update skipped: BkCad.App is running and handles its own daily update.");
                continue;
            }
            await RunScheduledUpdateAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task LogUploadLoopAsync(CancellationToken ct)
    {
        var next = UpdateSchedule.NextDailyAt(DateTime.Now, 5);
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
                _log("daily log upload skipped: BkCad.App is running and handles its own log upload.");
                continue;
            }
            await RunScheduledLogUploadAsync(ct).ConfigureAwait(false);
        }
    }

    internal async Task RunScheduledLogUploadAsync(CancellationToken ct)
    {
        if (!await _logUploadGate.WaitAsync(0, ct).ConfigureAwait(false)) return;
        try
        {
            _log("daily log upload starting.");
            await _dailyLogUpload(ct).ConfigureAwait(false);
            _log("daily log upload finished.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log("daily log upload failed: " + ex.Message);
        }
        finally
        {
            _logUploadGate.Release();
        }
    }

    /// <summary>
    /// No app is running at 05:00. Start BkCad.App.exe --upload-logs in the user
    /// session so it can read the user's log folder and upload it, then exit.
    /// </summary>
    private async Task RunLogUploadProcessAsync(CancellationToken ct)
    {
        string? appExe = InstalledAppVersion.LocateAppExe();
        if (appExe == null)
            throw new InvalidOperationException("BkCad.App.exe could not be located.");
        string workDir = Path.GetDirectoryName(appExe) ?? "";
        using var process = InteractiveLauncher.Launch(appExe, "--upload-logs", workDir, _log);
        if (process == null)
            throw new InvalidOperationException("BkCad.App.exe could not be started in the user session.");
        _log($"log upload process started (pid {process.Id}).");
        var deadline = DateTime.UtcNow.AddSeconds(180);
        while (!process.HasExited)
        {
            if (DateTime.UtcNow >= deadline)
            {
                process.Kill();
                throw new TimeoutException("log upload process did not exit in time.");
            }
            try
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                throw;
            }
        }
        int? code = process.ExitCode;
        if (code != 0)
            throw new InvalidOperationException($"log upload process exited with code {code?.ToString() ?? "unknown"}.");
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
            var outcome = await _engine.RunAsync(current, "daily", emit: null, ct,
                beforeInstall: _dailyNotice).ConfigureAwait(false);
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

    /// <summary>
    /// No app is running at the daily update time. Show the same countdown notice
    /// in the user's window before installing silently; if it cannot be shown or
    /// another instance owns the session, the update waits for the next check.
    /// </summary>
    private async Task<bool> ShowDailyNoticeAsync(ReleaseInfo release, CancellationToken ct)
    {
        string? appExe = InstalledAppVersion.LocateAppExe();
        if (appExe == null)
        {
            _log("daily update skipped: BkCad.App.exe could not be located for the update notice.");
            return false;
        }
        string workDir = Path.GetDirectoryName(appExe) ?? "";
        string args = "--update-notice " + CommandLine.Quote(release.Version);
        using var notice = InteractiveLauncher.Launch(appExe, args, workDir, _log);
        if (notice == null)
        {
            _log("daily update skipped: the update notice could not be started in the user session.");
            return false;
        }
        _log($"update notice started (pid {notice.Id}) for {release.Version}.");
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!notice.HasExited)
        {
            if (DateTime.UtcNow >= deadline)
            {
                _log("daily update skipped: the update notice did not finish in time.");
                notice.Kill();
                return false;
            }
            try
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                notice.Kill();
                throw;
            }
        }
        int? code = notice.ExitCode;
        if (code == UpdateNoticeExitCodes.Ok)
        {
            _log("update notice finished; installing.");
            return true;
        }
        if (code == UpdateNoticeExitCodes.AlreadyRunning)
            _log("daily update skipped: another BkCad instance owns the session.");
        else
            _log($"daily update skipped: the update notice exited with code {code?.ToString() ?? "unknown"}.");
        return false;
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
                if (request.Version < UpdateProtocol.MinSupportedVersion || request.Version > UpdateProtocol.Version)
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
                    await HandleUpdateAsync(pipe, reader, request, ct).ConfigureAwait(false);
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

    private async Task HandleUpdateAsync(NamedPipeServerStream pipe, StreamReader reader, UpdateRequest request, CancellationToken ct)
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
                    Func<ReleaseInfo, CancellationToken, Task<bool>>? beforeInstall = null;
                    if (request.Hold && request.Version >= 2)
                    {
                        beforeInstall = async (release, token) =>
                        {
                            channel.Writer.TryWrite(new UpdateMessage
                            {
                                Type = UpdateMessageTypes.Status,
                                Phase = UpdatePhases.Ready,
                                ReleaseVersion = release.Version,
                                CurrentVersion = current,
                                Received = release.AssetSize,
                                Total = release.AssetSize,
                            });
                            return await WaitForProceedAsync(reader, reason, release, token).ConfigureAwait(false);
                        };
                    }
                    outcome = await _engine.RunAsync(current, reason,
                        message => channel.Writer.TryWrite(message), ct,
                        beforeInstall: beforeInstall).ConfigureAwait(false);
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

    private async Task<bool> WaitForProceedAsync(StreamReader reader, string reason, ReleaseInfo release, CancellationToken ct)
    {
        string? line;
        bool tooLarge;
        using var decisionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        decisionCts.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            (line, tooLarge) = await ReadRequestLineAsync(reader, decisionCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _log($"update ({reason}): the client did not answer the update notice in time; waiting for the next check.");
            return false;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _log($"update ({reason}): the client disconnected at the update notice.");
            return false;
        }
        if (tooLarge || line == null)
        {
            _log($"update ({reason}): the client cancelled at the update notice.");
            return false;
        }
        UpdateRequest? decision = null;
        try
        {
            decision = UpdateProtocol.Deserialize<UpdateRequest>(line);
        }
        catch (JsonException)
        {
        }
        string command = (decision?.Command ?? "").Trim();
        if (!string.Equals(command, UpdateCommands.Proceed, StringComparison.OrdinalIgnoreCase))
        {
            _log($"update ({reason}): the client cancelled installing {release.Version}.");
            return false;
        }
        _log($"update ({reason}): client approved installing {release.Version}; waiting for BkCad.App to exit.");
        await WaitForAppExitAsync(release, ct).ConfigureAwait(false);
        return true;
    }

    private async Task WaitForAppExitAsync(ReleaseInfo release, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_appRunning())
        {
            if (DateTime.UtcNow >= deadline)
            {
                _log($"update: BkCad.App is still running before installing {release.Version}; the installer will close it.");
                return;
            }
            try
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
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
        else if (outcome.Cancelled)
            _log($"update ({reason}): cancelled before installing {outcome.ReleaseVersion}.");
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
