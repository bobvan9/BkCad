using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BkCad.App;
using BkCad.App.Chrome;
using BkCad.Update;
using BkCad.UpdateHost;

namespace BkCad.Mail.Tests;

public sealed class LogUploadTests
{
    private sealed record CapturedRequest(string Method, string Path, string Headers, byte[] Body)
    {
        public string BodyText => Encoding.UTF8.GetString(Body);
    }

    private sealed class CaptureServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly List<CapturedRequest> _requests = new();
        private volatile int _status = 200;

        public CaptureServer()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public string BaseUrl => $"http://127.0.0.1:{Port}";

        public int Status
        {
            get => _status;
            set => _status = value;
        }

        public IReadOnlyList<CapturedRequest> Requests
        {
            get { lock (_requests) return _requests.ToList(); }
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    return;
                }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var headerBytes = new List<byte>(512);
                    var one = new byte[1];
                    while (headerBytes.Count < 65536)
                    {
                        int n = await stream.ReadAsync(one, _cts.Token);
                        if (n == 0) return;
                        headerBytes.Add(one[0]);
                        if (headerBytes.Count >= 4 && headerBytes[^4] == 13 && headerBytes[^3] == 10
                            && headerBytes[^2] == 13 && headerBytes[^1] == 10) break;
                    }
                    var headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
                    var lines = headerText.Split("\r\n");
                    var requestLine = lines[0].Split(' ');
                    string method = requestLine.Length > 0 ? requestLine[0] : "";
                    string path = requestLine.Length > 1 ? requestLine[1] : "/";
                    int contentLength = 0;
                    foreach (var line in lines)
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(line["Content-Length:".Length..].Trim(), out int len))
                            contentLength = len;
                    }
                    var body = new byte[contentLength];
                    int read = 0;
                    while (read < contentLength)
                    {
                        int n = await stream.ReadAsync(body.AsMemory(read), _cts.Token);
                        if (n == 0) break;
                        read += n;
                    }
                    lock (_requests) _requests.Add(new CapturedRequest(method, path, headerText, body));

                    int status = _status;
                    string reason = status == 200 ? "OK" : "Status";
                    string payload = "{}";
                    string header = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\n" +
                                    $"Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(header + payload), _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
                {
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }

    private sealed class EnvScope : IDisposable
    {
        private readonly string? _oldData;
        private readonly string? _oldErpApi;
        private readonly string? _oldUpdateData;
        private readonly string? _oldLogDir;

        public EnvScope(string erpApiBase)
        {
            _oldData = Environment.GetEnvironmentVariable("BKCad_DATA");
            _oldErpApi = Environment.GetEnvironmentVariable("BkCad_ERP_API");
            _oldUpdateData = Environment.GetEnvironmentVariable(UpdateServiceDefaults.DataEnvVar);
            _oldLogDir = Environment.GetEnvironmentVariable(BkCad.Core.BkCadLogPaths.EnvVar);
            Dir = Path.Combine(Path.GetTempPath(), "bkcad_log_upload_tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            UpdateDataDir = Path.Combine(Dir, "update-data");
            Directory.CreateDirectory(UpdateDataDir);
            Environment.SetEnvironmentVariable("BKCad_DATA", Dir);
            Environment.SetEnvironmentVariable("BkCad_ERP_API", erpApiBase);
            Environment.SetEnvironmentVariable(UpdateServiceDefaults.DataEnvVar, UpdateDataDir);
            Environment.SetEnvironmentVariable(BkCad.Core.BkCadLogPaths.EnvVar, null);
        }

        public string Dir { get; }
        public string UpdateDataDir { get; }
        public string UpdateLogsDir => Path.Combine(UpdateDataDir, "logs");

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("BKCad_DATA", _oldData);
            Environment.SetEnvironmentVariable("BkCad_ERP_API", _oldErpApi);
            Environment.SetEnvironmentVariable(UpdateServiceDefaults.DataEnvVar, _oldUpdateData);
            Environment.SetEnvironmentVariable(BkCad.Core.BkCadLogPaths.EnvVar, _oldLogDir);
            try { Directory.Delete(Dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Theory]
    [InlineData("2026-12-23T04:59:59", "2026-12-23T05:00:00")]
    [InlineData("2026-12-23T05:00:00", "2026-12-24T05:00:00")]
    [InlineData("2026-12-23T05:00:01", "2026-12-24T05:00:00")]
    [InlineData("2026-12-23T23:30:00", "2026-12-24T05:00:00")]
    public void NextDailyUpload_ReturnsNextFiveAm(string now, string expected)
    {
        var current = DateTime.Parse(now, CultureInfo.InvariantCulture);
        var due = DateTime.Parse(expected, CultureInfo.InvariantCulture);
        Assert.Equal(due, LogUploadService.NextDailyUpload(current));
    }

    [Fact]
    public async Task Upload_SendsAppAndCrashLogsWithTokenAndFields()
    {
        using var server = new CaptureServer();
        using var env = new EnvScope(server.BaseUrl);
        Directory.CreateDirectory(AppLog.Dir);
        Directory.CreateDirectory(env.UpdateLogsDir);
        File.WriteAllText(Path.Combine(AppLog.Dir, "app.log"), "line one\n");
        File.WriteAllText(Path.Combine(AppLog.Dir, "app.1.log"), "older line\n");
        File.WriteAllText(Path.Combine(AppLog.Dir, "crash-20261223-010203.log"), "boom\n");
        File.WriteAllText(Path.Combine(AppLog.Dir, "notes.txt"), "do not send\n");
        File.WriteAllText(Path.Combine(env.UpdateLogsDir, "update-20261228.log"), "service line\n");
        File.WriteAllText(Path.Combine(env.UpdateLogsDir, "update-20261227.log"), "service older line\n");
        File.WriteAllText(Path.Combine(env.UpdateLogsDir, "update-20261226.log"), "service stale line\n");

        bool ok = await LogUploadService.RunUploadAsync("manual", force: true);

        Assert.True(ok);
        var request = Assert.Single(server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/BkCad/Post/LogUpload", request.Path);
        Assert.Contains($"X-BkCad-Log-Token: {LogUploadService.UploadToken}", request.Headers);
        Assert.DoesNotContain("Authorization:", request.Headers, StringComparison.OrdinalIgnoreCase);
        var body = request.BodyText;
        Assert.Contains("name=machine", body);
        Assert.Contains("name=machineId", body);
        Assert.Contains("name=user", body);
        Assert.Contains("update-20261228.log", body);
        Assert.Contains("update-20261227.log", body);
        Assert.DoesNotContain("update-20261226.log", body);
        Assert.Contains("app.log", body);
        Assert.Contains("app.1.log", body);
        Assert.Contains("crash-20261223-010203.log", body);
        Assert.DoesNotContain("notes.txt", body);
        Assert.Contains("service line", body);
        Assert.Contains("service older line", body);
        Assert.DoesNotContain("service stale line", body);
        Assert.Contains("line one", body);
        Assert.Contains("older line", body);
        Assert.Contains("boom", body);
        string statePath = Path.Combine(AppStore.Dir, "log-upload.json");
        Assert.True(File.Exists(statePath));
        Assert.Contains(DateTime.Now.ToString("yyyy-MM-dd"), File.ReadAllText(statePath));
    }

    [Fact]
    public async Task Upload_WorksWithoutUpdateServiceLogs()
    {
        using var server = new CaptureServer();
        using var env = new EnvScope(server.BaseUrl);
        Directory.CreateDirectory(AppLog.Dir);
        File.WriteAllText(Path.Combine(AppLog.Dir, "app.log"), "only app\n");

        Assert.True(await LogUploadService.RunUploadAsync("manual", force: true));

        var request = Assert.Single(server.Requests);
        Assert.Contains("app.log", request.BodyText);
        Assert.DoesNotContain("filename=update-", request.BodyText);
    }

    [Fact]
    public async Task Upload_SkipsSecondRunSameDay()
    {
        using var server = new CaptureServer();
        using var env = new EnvScope(server.BaseUrl);
        Directory.CreateDirectory(AppLog.Dir);
        File.WriteAllText(Path.Combine(AppLog.Dir, "app.log"), "hello\n");

        Assert.True(await LogUploadService.RunUploadAsync("daily", force: true));
        Assert.Single(server.Requests);
        Assert.True(await LogUploadService.RunUploadAsync("daily"));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task Upload_ServerFailure_DoesNotMarkDay()
    {
        using var server = new CaptureServer { Status = 500 };
        using var env = new EnvScope(server.BaseUrl);
        Directory.CreateDirectory(AppLog.Dir);
        File.WriteAllText(Path.Combine(AppLog.Dir, "app.log"), "hello\n");

        Assert.False(await LogUploadService.RunUploadAsync("daily"));
        Assert.False(File.Exists(Path.Combine(AppStore.Dir, "log-upload.json")));

        server.Status = 200;
        Assert.True(await LogUploadService.RunUploadAsync("daily"));
        Assert.Equal(2, server.Requests.Count);
        Assert.True(File.Exists(Path.Combine(AppStore.Dir, "log-upload.json")));
    }

    [Fact]
    public async Task UpdateHostServer_ScheduledLogUpload_InvokesUploadAndLogs()
    {
        using var env = new EnvScope("http://127.0.0.1:1");
        using var http = UpdateFeed.CreateClient("1.0.0.0");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.0.0.0");
        var engine = new UpdateEngine(http, downloadHttp, Path.Combine(env.Dir, "cache"));
        var logs = new List<string>();
        int called = 0;
        var host = new UpdateHostServer(new UpdateHostPaths(Path.Combine(env.Dir, "update")), engine,
            msg => { lock (logs) logs.Add(msg); },
            currentVersion: () => "1.0.0.0", appRunning: () => false,
            pipeName: "BkCad.Test.Log." + Guid.NewGuid().ToString("N"),
            dailyLogUpload: _ => { Interlocked.Increment(ref called); return Task.CompletedTask; });

        await host.RunScheduledLogUploadAsync(CancellationToken.None);

        Assert.Equal(1, called);
        lock (logs)
        {
            Assert.Contains(logs, line => line.Contains("daily log upload starting.", StringComparison.Ordinal));
            Assert.Contains(logs, line => line.Contains("daily log upload finished.", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task UpdateHostServer_ScheduledLogUpload_FailureIsLogged()
    {
        using var env = new EnvScope("http://127.0.0.1:1");
        using var http = UpdateFeed.CreateClient("1.0.0.0");
        using var downloadHttp = UpdateFeed.CreateDownloadClient("1.0.0.0");
        var engine = new UpdateEngine(http, downloadHttp, Path.Combine(env.Dir, "cache"));
        var logs = new List<string>();
        var host = new UpdateHostServer(new UpdateHostPaths(Path.Combine(env.Dir, "update")), engine,
            msg => { lock (logs) logs.Add(msg); },
            currentVersion: () => "1.0.0.0", appRunning: () => false,
            pipeName: "BkCad.Test.LogFail." + Guid.NewGuid().ToString("N"),
            dailyLogUpload: _ => throw new InvalidOperationException("upload boom"));

        await host.RunScheduledLogUploadAsync(CancellationToken.None);

        lock (logs)
            Assert.Contains(logs, line => line.Contains("daily log upload failed: upload boom", StringComparison.Ordinal));
    }
}
