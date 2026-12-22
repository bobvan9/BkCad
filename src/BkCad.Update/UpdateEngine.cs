using System.Diagnostics;
using System.Net.Http;

namespace BkCad.Update;

public sealed record UpdateEngineOutcome(bool Updated, string? ReleaseVersion, string? Error, bool Cancelled = false);

/// <summary>
/// One update cycle (check, download, silent install) with the privileges of
/// the calling process. Used by the BKUpdateService host to run msiexec /qn as
/// LocalSystem without a UAC prompt.
/// </summary>
public sealed class UpdateEngine
{
    private readonly HttpClient _http;
    private readonly HttpClient _downloadHttp;
    private readonly string _cacheDir;
    private readonly string? _msiLogDir;
    private readonly Action<string, Exception?>? _log;
    private readonly Func<ReleaseInfo, Action<UpdateProgress>?, CancellationToken, Task<string>>? _download;
    private readonly Func<string, Task>? _launch;

    public UpdateEngine(HttpClient http, HttpClient downloadHttp, string cacheDir, string? msiLogDir = null,
        Action<string, Exception?>? log = null,
        Func<ReleaseInfo, Action<UpdateProgress>?, CancellationToken, Task<string>>? download = null,
        Func<string, Task>? launch = null)
    {
        _http = http;
        _downloadHttp = downloadHttp;
        _cacheDir = cacheDir;
        _msiLogDir = msiLogDir;
        _log = log;
        _download = download;
        _launch = launch;
    }

    public async Task<UpdateEngineOutcome> RunAsync(
        string currentVersion,
        string reason,
        Action<UpdateMessage>? emit = null,
        CancellationToken ct = default,
        Func<ReleaseInfo, Action<UpdateProgress>?, CancellationToken, Task<string>>? download = null,
        Func<string, Task>? launch = null,
        Func<ReleaseInfo, CancellationToken, Task<bool>>? beforeInstall = null)
    {
        download ??= _download ?? ((release, progress, token) =>
            UpdateFeed.DownloadInstallerAsync(_downloadHttp, release, progress, token, _cacheDir, _log));
        launch ??= _launch ?? (path => Task.Run(() => LaunchInstaller(path, currentVersion, reason)));

        emit?.Invoke(new UpdateMessage
        {
            Type = UpdateMessageTypes.Status,
            Phase = UpdatePhases.Checking,
            CurrentVersion = currentVersion,
        });

        ReleaseInfo release;
        try
        {
            release = await UpdateFeed.FetchLatestAsync(_http, _log, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"update check failed ({reason}).", ex);
            return new UpdateEngineOutcome(false, null, "Update check failed: " + ex.Message);
        }

        if (!UpdateVersions.IsNewer(release.Version, currentVersion))
        {
            _log?.Invoke($"update check ({reason}): BkCad {currentVersion} is up to date (latest {release.Version}).", null);
            return new UpdateEngineOutcome(false, release.Version, null);
        }

        _log?.Invoke($"update ({reason}): BkCad {release.Version} is available (installed {currentVersion}); downloading.", null);
        emit?.Invoke(new UpdateMessage
        {
            Type = UpdateMessageTypes.Status,
            Phase = UpdatePhases.Downloading,
            ReleaseVersion = release.Version,
            Received = 0,
            Total = release.AssetSize,
            CurrentVersion = currentVersion,
        });

        string installer;
        try
        {
            installer = await download(release, p => emit?.Invoke(new UpdateMessage
            {
                Type = UpdateMessageTypes.Status,
                Phase = UpdatePhases.Downloading,
                ReleaseVersion = release.Version,
                Received = p.Received,
                Total = p.Total > 0 ? p.Total : release.AssetSize,
            }), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"update ({reason}): download failed; will retry on the next check.", ex);
            return new UpdateEngineOutcome(false, release.Version, "Download failed: " + ex.Message);
        }

        RemoveOldInstallers(installer);

        if (beforeInstall != null)
        {
            bool proceed;
            try
            {
                proceed = await beforeInstall(release, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Invoke($"update ({reason}): could not prepare the installer for {release.Version}.", ex);
                return new UpdateEngineOutcome(false, release.Version, "Could not prepare the installer: " + ex.Message);
            }
            if (!proceed)
            {
                _log?.Invoke($"update ({reason}): installing {release.Version} was cancelled before the installer started.", null);
                return new UpdateEngineOutcome(false, release.Version, null, Cancelled: true);
            }
        }

        emit?.Invoke(new UpdateMessage
        {
            Type = UpdateMessageTypes.Status,
            Phase = UpdatePhases.Installing,
            ReleaseVersion = release.Version,
            Received = release.AssetSize,
            Total = release.AssetSize,
            CurrentVersion = currentVersion,
        });

        try
        {
            await launch(installer).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"update ({reason}): the installer could not be started.", ex);
            return new UpdateEngineOutcome(false, release.Version, "Could not start the installer: " + ex.Message);
        }

        _log?.Invoke($"update ({reason}): silent installer started for {release.Version} ({installer}).", null);
        return new UpdateEngineOutcome(true, release.Version, null);
    }

    private void LaunchInstaller(string msiPath, string currentVersion, string reason)
    {
        var msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        string? logFile = null;
        if (!string.IsNullOrEmpty(_msiLogDir))
        {
            try
            {
                Directory.CreateDirectory(_msiLogDir);
                logFile = Path.Combine(_msiLogDir, $"install-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log?.Invoke("could not prepare the MSI log path.", ex);
            }
        }
        var psi = new ProcessStartInfo(msiexec, BuildSilentInstallArguments(msiPath, logFile, relaunchApp: true))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        using var process = Process.Start(psi);
        if (process == null)
            throw new InvalidOperationException("msiexec could not be started.");
        _log?.Invoke($"msiexec started (pid {process.Id}) for {msiPath} ({reason}, installed {currentVersion}).", null);
    }

    /// <summary>Fully silent MSI command line used by the LocalSystem update service (no UAC prompt).</summary>
    public static string BuildSilentInstallArguments(string msiPath, string? logPath = null, bool relaunchApp = false)
    {
        var args = $@"/i ""{msiPath}"" /qn /norestart";
        if (relaunchApp) args += " BKRELAUNCHAPP=1";
        if (!string.IsNullOrWhiteSpace(logPath))
            args += $@" /l*v ""{logPath}""";
        return args;
    }

    private void RemoveOldInstallers(string installerPath)
    {
        try
        {
            var keep = Path.GetFileName(installerPath);
            if (!Directory.Exists(_cacheDir)) return;
            foreach (var file in Directory.EnumerateFiles(_cacheDir, "*.msi"))
            {
                if (string.Equals(Path.GetFileName(file), keep, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log?.Invoke($"Update: could not remove old installer {file}.", ex);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke("Update: could not clean the update cache.", ex);
        }
    }
}
