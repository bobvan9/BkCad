using System.IO.Pipes;
using System.Text;

namespace BkCad.Update;

/// <summary>
/// Client for the BKUpdateService named pipe. A missing service reports
/// <see cref="UpdateClientOutcome.Unavailable"/> so the app can fall back to its
/// in-process updater; once the service accepted the request the outcome is
/// always handled, even if the service stops mid-install (it stops itself when
/// the MSI replaces the update engine).
/// </summary>
public sealed class UpdateServiceClient
{
    private const int DefaultConnectTimeoutMs = 1500;
    private readonly string _pipeName;

    public UpdateServiceClient(string? pipeName = null)
    {
        _pipeName = string.IsNullOrEmpty(pipeName) ? UpdateServiceDefaults.PipeName : pipeName;
    }

    public string PipeName => _pipeName;

    public async Task<bool> PingAsync(int timeoutMs = 800, CancellationToken ct = default)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(timeoutMs);
            await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            writeCts.CancelAfter(timeoutMs);
            await WriteLineAsync(pipe, new UpdateRequest { Command = UpdateCommands.Ping }, writeCts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
            var line = await ReadLineAsync(reader, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            if (line == null) return false;
            var message = UpdateProtocol.Deserialize<UpdateMessage>(line);
            return message is { Type: UpdateMessageTypes.Pong, Ok: true };
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException
                                       or UnauthorizedAccessException or InvalidOperationException
                                       or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    public async Task<UpdateClientOutcome> UpdateNowAsync(string reason,
        Action<UpdateMessage>? onMessage = null, CancellationToken ct = default,
        bool holdForProceed = false,
        Func<string, CancellationToken, bool>? approveReady = null,
        Action? afterProceed = null)
    {
        NamedPipeClientStream pipe;
        try
        {
            pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(DefaultConnectTimeoutMs);
            await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException
                                       or UnauthorizedAccessException or InvalidOperationException)
        {
            return UpdateClientOutcome.Unavailable;
        }

        using (pipe)
        {
            var sawInstalling = false;
            var proceeded = false;
            var decidedReady = false;
            string? releaseVersion = null;
            try
            {
                await WriteLineAsync(pipe, new UpdateRequest
                {
                    Command = UpdateCommands.Update,
                    Reason = reason,
                    Hold = holdForProceed,
                }, ct).ConfigureAwait(false);
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                while (true)
                {
                    var line = await ReadLineAsync(reader, null, ct).ConfigureAwait(false);
                    if (line == null)
                    {
                        // The service closed the pipe. It stops itself when the MSI replaces the
                        // engine; an installing status means the install is already under way.
                        return new UpdateClientOutcome(true, sawInstalling || proceeded, releaseVersion, null);
                    }
                    UpdateMessage? message;
                    try
                    {
                        message = UpdateProtocol.Deserialize<UpdateMessage>(line);
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        return new UpdateClientOutcome(true, sawInstalling || proceeded, releaseVersion, "Malformed response from the update service.");
                    }
                    if (message == null) continue;
                    if (message.Type == UpdateMessageTypes.Status)
                    {
                        if (!string.IsNullOrEmpty(message.Phase))
                        {
                            if (message.Phase == UpdatePhases.Installing) sawInstalling = true;
                            if (!string.IsNullOrEmpty(message.ReleaseVersion)) releaseVersion = message.ReleaseVersion;
                            onMessage?.Invoke(message);
                            if (message.Phase == UpdatePhases.Ready && holdForProceed && !decidedReady)
                            {
                                decidedReady = true;
                                bool proceed;
                                try
                                {
                                    proceed = approveReady?.Invoke(releaseVersion ?? "", ct) ?? true;
                                }
                                catch (OperationCanceledException)
                                {
                                    proceed = false;
                                }
                                catch (Exception)
                                {
                                    proceed = false;
                                }
                                if (proceed)
                                {
                                    await WriteLineAsync(pipe, new UpdateRequest
                                    {
                                        Command = UpdateCommands.Proceed,
                                        Reason = reason,
                                    }, ct).ConfigureAwait(false);
                                    proceeded = true;
                                    afterProceed?.Invoke();
                                }
                                else
                                {
                                    await WriteLineAsync(pipe, new UpdateRequest
                                    {
                                        Command = UpdateCommands.Cancel,
                                        Reason = reason,
                                    }, ct).ConfigureAwait(false);
                                }
                            }
                        }
                    }
                    else if (message.Type == UpdateMessageTypes.Result)
                    {
                        if (!string.IsNullOrEmpty(message.ReleaseVersion)) releaseVersion = message.ReleaseVersion;
                        return new UpdateClientOutcome(true, message.Updated, releaseVersion, message.Error);
                    }
                    else if (message.Type == UpdateMessageTypes.Error)
                    {
                        if (message.Error != null &&
                            message.Error.StartsWith("Unsupported protocol version", StringComparison.OrdinalIgnoreCase))
                            return UpdateClientOutcome.Unavailable;
                        return new UpdateClientOutcome(true, false, releaseVersion, message.Error ?? "The update service returned an error.");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                return new UpdateClientOutcome(true, sawInstalling || proceeded, releaseVersion, ex.Message);
            }
            catch (OperationCanceledException)
            {
                return new UpdateClientOutcome(true, sawInstalling || proceeded, releaseVersion, "cancelled");
            }
        }
    }

    private static async Task WriteLineAsync(Stream stream, UpdateRequest request, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(UpdateProtocol.Serialize(request) + "\n");
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<string?> ReadLineAsync(StreamReader reader, TimeSpan? timeout, CancellationToken ct)
    {
        Task<string?> read = reader.ReadLineAsync(ct).AsTask();
        if (timeout.HasValue)
        {
            try
            {
                return await read.WaitAsync(timeout.Value, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return null;
            }
        }
        return await read.ConfigureAwait(false);
    }
}
