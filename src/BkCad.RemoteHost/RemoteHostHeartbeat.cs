using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace BkCad.RemoteHost;

internal sealed record RemoteHostHeartbeatSnapshot(string ApiBaseUrl, int HostId, string RustDeskId, string Proof);

internal readonly record struct RemoteHostHeartbeatResult(bool Ok, string Error)
{
    public static RemoteHostHeartbeatResult Success => new(true, "");
    public static RemoteHostHeartbeatResult Failure(string error) => new(false, error);
}

internal static class RemoteHostHeartbeatHttp
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(4),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    public static async Task<RemoteHostHeartbeatResult> SendAsync(RemoteHostHeartbeatSnapshot snapshot,
        CancellationToken ct)
    {
        try
        {
            var payload = new JsonObject
            {
                ["hostId"] = snapshot.HostId,
                ["rustDeskId"] = snapshot.RustDeskId,
                ["proof"] = snapshot.Proof,
            }.ToJsonString();
            using var request = new HttpRequestMessage(HttpMethod.Post,
                snapshot.ApiBaseUrl + "/Remote/Post/HostHeartbeat")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return RemoteHostHeartbeatResult.Success;
            string detail = $"HTTP {(int)response.StatusCode}";
            try
            {
                string body = (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
                if (body.Length > 0) detail += ": " + (body.Length > 160 ? body[..160] : body);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
            }
            return RemoteHostHeartbeatResult.Failure(detail);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return RemoteHostHeartbeatResult.Failure("timeout");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            return RemoteHostHeartbeatResult.Failure(ex.Message);
        }
    }
}
