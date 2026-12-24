// Named-pipe client for the privileged BKRemoteHost service: one UTF-8 JSON
// request line and one response line per connection.

using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using BkCad.Editor;
using BkCad.Remote;

namespace BkCad.App.Remote;

internal sealed record RemoteHostReply(bool Ok, string Code, string Error, RemoteStatusDto? Status)
{
    /// <summary>The service is not installed, stopped or did not answer in time.</summary>
    public bool Unavailable => !Ok && Code is RemoteErrorCodes.Unavailable or RemoteErrorCodes.Timeout;

    public string Message => Error.Length > 0
        ? Error
        : Loc.T("The remote host service is not available. Install or repair the remote component.");
}

internal sealed class RemoteHostClient
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultExchangeTimeout = TimeSpan.FromSeconds(15);

    // Keep the singleton after the static fields above: the default constructor captures their values.
    public static RemoteHostClient Shared { get; } = new();

    private readonly string _pipeName;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _exchangeTimeout;

    internal RemoteHostClient() : this(RemoteProtocol.PipeName, DefaultConnectTimeout, DefaultExchangeTimeout)
    {
    }

    internal RemoteHostClient(string pipeName, TimeSpan connectTimeout, TimeSpan exchangeTimeout)
    {
        _pipeName = pipeName;
        _connectTimeout = connectTimeout;
        _exchangeTimeout = exchangeTimeout;
    }

    public Task<RemoteHostReply> PingAsync(CancellationToken ct = default) =>
        SendAsync(new RemoteRequest { Command = RemoteCommands.Ping }, ct);

    public Task<RemoteHostReply> StatusAsync(CancellationToken ct = default) =>
        SendAsync(new RemoteRequest { Command = RemoteCommands.Status }, ct);

    public Task<RemoteHostReply> GetIdAsync(CancellationToken ct = default) =>
        SendAsync(new RemoteRequest { Command = RemoteCommands.GetId }, ct);

    public Task<RemoteHostReply> RestartAsync(CancellationToken ct = default) =>
        SendAsync(new RemoteRequest { Command = RemoteCommands.Restart }, ct);

    public Task<RemoteHostReply> LinkHostAsync(int hostId, string apiBaseUrl, CancellationToken ct = default) =>
        SendAsync(new RemoteRequest
        {
            Command = RemoteCommands.LinkHost,
            HostId = hostId,
            ApiBaseUrl = apiBaseUrl,
        }, ct);

    public Task<RemoteHostReply> ConfigureAsync(string password, string? server, string? relay, string? key,
        CancellationToken ct = default) =>
        SendAsync(new RemoteRequest
        {
            Command = RemoteCommands.Configure,
            Password = password,
            Server = server,
            Relay = relay,
            Key = key,
        }, ct);

    private async Task<RemoteHostReply> SendAsync(RemoteRequest request, CancellationToken ct)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(_connectTimeout);
                try
                {
                    await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return Unavailable();
                }
                catch (TimeoutException)
                {
                    return Unavailable();
                }
            }

            using var exchangeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            exchangeCts.CancelAfter(_exchangeTimeout);
            try
            {
                byte[] payload = Utf8NoBom.GetBytes(RemoteProtocol.Serialize(request) + "\n");
                await pipe.WriteAsync(payload, exchangeCts.Token).ConfigureAwait(false);
                await pipe.FlushAsync(exchangeCts.Token).ConfigureAwait(false);
                using var reader = new StreamReader(pipe, Utf8NoBom, detectEncodingFromByteOrderMarks: false, 4096,
                    leaveOpen: true);
                string? line = await reader.ReadLineAsync(exchangeCts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line))
                    return Error(RemoteErrorCodes.ServiceError,
                        Loc.T("The remote host service closed the connection without a reply."));
                RemoteResponse? response;
                try
                {
                    response = RemoteProtocol.Deserialize<RemoteResponse>(line);
                }
                catch (JsonException)
                {
                    response = null;
                }
                if (response == null)
                    return Error(RemoteErrorCodes.ServiceError,
                        Loc.T("The remote host service returned an invalid reply."));
                return new RemoteHostReply(
                    response.Ok,
                    response.Code ?? (response.Ok ? "" : RemoteErrorCodes.ServiceError),
                    response.Error ?? "",
                    response.Status);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Error(RemoteErrorCodes.Timeout, Loc.T("The remote host service did not respond in time."));
            }
            catch (IOException ex)
            {
                return Error(RemoteErrorCodes.ServiceError,
                    Loc.F("The remote host service connection failed: {0}", ex.Message));
            }
            catch (UnauthorizedAccessException ex)
            {
                return Error(RemoteErrorCodes.ServiceError,
                    Loc.F("The remote host service connection failed: {0}", ex.Message));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unavailable();
        }
    }

    private static RemoteHostReply Unavailable() =>
        new(false, RemoteErrorCodes.Unavailable,
            Loc.T("The remote host service is not available. Install or repair the remote component."), null);

    private static RemoteHostReply Error(string code, string message) => new(false, code, message, null);
}
