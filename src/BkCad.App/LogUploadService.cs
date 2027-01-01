// Uploads this PC's running logs (app.log, app.1.log, recent crash reports and
// the BKUpdateService's newest date-stamped update logs) to the company ERP API once
// a day at 05:00 local time. No ERP sign-in is needed on the PC: the request
// is authenticated with a fixed client token and carries only whitelisted log
// file names. The API stores them under
// BkCadLogs/<machine>_<id>/<user>/<yyyy-MM-dd>/ so they can be pulled when
// diagnosing a PC. If today's upload has not happened yet when the app starts
// after 05:00, it is sent right away.

using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using BkCad.App.Chrome;
using BkCad.App.Erp;
using BkCad.App.Roam;
using BkCad.Core;
using BkCad.Update;

namespace BkCad.App;

internal static class LogUploadService
{
    internal const string UploadToken = "e003a13550b4f7f8865a2f07fc0cdb55b2143704bf56c9c0";
    internal const string TokenHeader = "X-BkCad-Log-Token";
    internal const string UploadPath = "/BkCad/Post/LogUpload";
    private static readonly TimeSpan TimerInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(90);
    private const int MaxCrashFiles = 10;
    private const long MaxFileBytes = 4 * 1024 * 1024;
    private const long MaxTotalBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };
    private static readonly object Gate = new();
    private static readonly SemaphoreSlim UploadGate = new(1, 1);
    private static System.Threading.Timer? _timer;
    private static DateTime _nextDaily;
    private static int _started;

    /// <summary>Starts the daily 05:00 log upload plus a one-shot catch-up when started after 05:00.</summary>
    public static void StartAutoUploader()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        var now = DateTime.Now;
        lock (Gate) _nextDaily = NextDailyUpload(now);
        _timer = new System.Threading.Timer(_ => Tick(), null, TimerInterval, TimerInterval);
        if (now.TimeOfDay >= TimeSpan.FromHours(5) && !UploadedOn(now))
            _ = RunUploadAsync("startup");
    }

    public static void StopAutoUploader()
    {
        if (Interlocked.Exchange(ref _started, 0) == 0) return;
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>The next 05:00 local time strictly after <paramref name="now"/>.</summary>
    internal static DateTime NextDailyUpload(DateTime now) => UpdateSchedule.NextDailyAt(now, 5);

    private static void Tick()
    {
        var now = DateTime.Now;
        bool due;
        lock (Gate)
        {
            due = now >= _nextDaily;
            if (due)
            {
                do
                {
                    _nextDaily = _nextDaily.AddDays(1);
                } while (_nextDaily <= now);
            }
        }
        if (due) _ = RunUploadAsync("daily");
    }

    /// <summary>Runs the upload without opening any window; used by <c>BkCad.App.exe --upload-logs</c>.</summary>
    internal static async Task<int> RunHeadlessAsync()
    {
        try
        {
            return await RunUploadAsync("service").ConfigureAwait(false) ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException
                                       or OperationCanceledException or InvalidOperationException)
        {
            AppLog.Warn("Log upload (service) failed.", ex);
            return 1;
        }
    }

    /// <summary>
    /// Uploads today's logs once; returns true when the upload succeeded, had
    /// nothing to send, or had already run today. <paramref name="force"/>
    /// bypasses the once-a-day check (used by tests).
    /// </summary>
    internal static async Task<bool> RunUploadAsync(string reason, bool force = false, CancellationToken ct = default)
    {
        if (!await UploadGate.WaitAsync(0, ct).ConfigureAwait(false)) return true;
        try
        {
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            if (!force && UploadedOn(DateTime.Now))
            {
                AppLog.Info($"Log upload ({reason}): already uploaded on {today}; skipped.");
                return true;
            }

            var files = CollectLogs(AppLog.Dir);
            if (files.Count == 0)
            {
                AppLog.Info($"Log upload ({reason}): no log files to upload.");
                return true;
            }

            var machine = Sanitize(Environment.MachineName, "PC");
            var machineId = Sanitize(HardwareFingerprint.Current(), "");
            if (machineId.Length == 0) machineId = "unknown";
            var user = Sanitize(Environment.UserName, "user");
            var baseUrl = RoamClient.DefaultBaseUrl.TrimEnd('/');

            using var form = BuildForm(machine, machineId, user, files);
            using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + UploadPath);
            request.Headers.TryAddWithoutValidation(TokenHeader, UploadToken);
            request.Content = form;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);
            using var response = await Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string detail = await ReadErrorSnippetAsync(response, timeout.Token).ConfigureAwait(false);
                AppLog.Warn($"Log upload ({reason}) failed: HTTP {(int)response.StatusCode} {detail}".TrimEnd());
                return false;
            }

            SaveState(today);
            long bytes = files.Sum(f => (long)f.Bytes.Length);
            AppLog.Info($"Log upload ({reason}): uploaded {files.Count} file(s), {bytes} bytes.");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or OperationCanceledException or InvalidOperationException)
        {
            AppLog.Warn($"Log upload ({reason}) failed.", ex);
            return false;
        }
        finally
        {
            UploadGate.Release();
        }
    }

    internal static List<(string Name, byte[] Bytes)> CollectLogs(string dir, string? updateLogDir = null)
    {
        var files = new List<(string, byte[])>();
        long total = 0;

        void Add(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0 || info.Length > MaxFileBytes) return;
                if (total + info.Length > MaxTotalBytes) return;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var buffer = new MemoryStream((int)info.Length);
                stream.CopyTo(buffer);
                files.Add((info.Name, buffer.ToArray()));
                total += buffer.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Log upload: could not read {Path.GetFileName(path)}.", ex);
            }
        }

        string serviceLogs = updateLogDir ?? UpdateServiceDefaults.UpdateLogsDir;
        foreach (string updateLog in BkCadLogPaths.RecentDailyLogs(serviceLogs, "update", 2))
            Add(updateLog);
        Add(Path.Combine(dir, "app.log"));
        Add(Path.Combine(dir, "app.1.log"));
        if (Directory.Exists(dir))
        {
            try
            {
                var crashes = Directory.EnumerateFiles(dir, "crash-*.log")
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(info => info.LastWriteTimeUtc)
                    .Take(MaxCrashFiles)
                    .ToList();
                foreach (var crash in crashes) Add(crash.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Log upload: could not list crash reports.", ex);
            }
        }
        return files;
    }

    internal static string Sanitize(string value, string fallback)
    {
        var text = new StringBuilder();
        foreach (char c in value.Trim())
        {
            if (char.IsLetterOrDigit(c) || c is '.' or '_' or '-') text.Append(c);
            else if (c is ' ' or '\t') text.Append('_');
            if (text.Length >= 48) break;
        }
        var cleaned = text.ToString().Trim('.', '-', '_');
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    private static MultipartFormDataContent BuildForm(string machine, string machineId, string user,
        List<(string Name, byte[] Bytes)> files)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(machine, Encoding.UTF8), "machine");
        form.Add(new StringContent(machineId, Encoding.UTF8), "machineId");
        form.Add(new StringContent(user, Encoding.UTF8), "user");
        foreach (var (name, bytes) in files)
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
            form.Add(content, "file", name);
        }
        return form;
    }

    private static async Task<string> ReadErrorSnippetAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return text.Length > 160 ? text[..160] : text;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or HttpRequestException)
        {
            return "";
        }
    }

    private static string StatePath => Path.Combine(AppStore.Dir, "log-upload.json");

    private static bool UploadedOn(DateTime now)
    {
        try
        {
            if (!File.Exists(StatePath)) return false;
            if (JsonNode.Parse(File.ReadAllText(StatePath)) is not JsonObject state) return false;
            return state["lastDate"] is JsonValue value
                   && value.TryGetValue<string>(out var last)
                   && last == now.ToString("yyyy-MM-dd");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AppLog.Warn("Log upload state could not be read.", ex);
            return false;
        }
    }

    private static void SaveState(string day)
    {
        var path = StatePath;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(AppStore.Dir);
            var state = new JsonObject
            {
                ["lastDate"] = day,
                ["lastTimeUtc"] = DateTime.UtcNow.ToString("o"),
                ["version"] = AppInfo.VersionText,
            };
            File.WriteAllText(temp, state.ToJsonString(), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Log upload state could not be saved.", ex);
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
