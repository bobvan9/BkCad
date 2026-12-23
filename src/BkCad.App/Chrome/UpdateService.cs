using System.Diagnostics;
using System.Net.Http;
using System.Text.Json.Nodes;
using BkCad.App.ThreeD;
using BkCad.Editor;
using BkCad.Update;

namespace BkCad.App.Chrome;

internal enum AutoUpdatePhase
{
    Idle,
    Checking,
    Downloading,
    Ready,
    Installing,
}

internal sealed record AutoUpdateStatus(AutoUpdatePhase Phase, ReleaseInfo? Release, long Received = 0, long Total = 0);

internal sealed record AutoUpdateAttempt(bool Updated, bool Postponed = false, bool Busy = false, string? Error = null, bool Cancelled = false);

internal sealed class UpdateState
{
    public string LastRunVersion = "";
    public long LastCheckUtc;
    public string LatestVersion = "";
    public string LatestName = "";
    public string LatestNotes = "";
    public string LatestUrl = "";
    public string SkippedVersion = "";
}

/// <summary>
/// Update checks against the company mirror and GitHub Releases plus the
/// post-update notice. The automatic updater checks on every app start and
/// daily at a random time in the 02:00–05:00 local window, downloading and
/// launching a newer installer without asking; when the BKUpdateService Windows
/// service is installed the request goes through its pipe so the MSI runs
/// silently as LocalSystem without a UAC prompt. update.json keeps the last
/// version that ran so a version change shows what's new on the next launch.
/// </summary>
internal static class UpdateService
{
    private static readonly TimeSpan AutoUpdateTimerInterval = TimeSpan.FromSeconds(30);
    private static readonly HttpClient Http = UpdateFeed.CreateClient(AppInfo.VersionText);
    private static readonly HttpClient DownloadHttp = UpdateFeed.CreateDownloadClient(AppInfo.VersionText);
    private static readonly UpdateServiceClient ServiceClient = new();
    private static bool _startupDone;
    private static bool _manualBusy;
    private static readonly object AutoGate = new();
    private static AutoUpdateStatus _autoStatus = new(AutoUpdatePhase.Idle, null);
    private static System.Threading.Timer? _autoTimer;
    private static DateTime _nextDailyUpdate;
    private static int _autoStarted;
    private static bool _autoBusy;
    private static Func<bool>? _installBlocked;
    private static Func<string, bool>? _showUpdateNotice;
    private static Action? _exitForUpdate;
    private static volatile ReleaseInfo? _serviceRelease;

    public static event Action? AutoStatusChanged;

    public static AutoUpdateStatus AutoStatus
    {
        get { lock (AutoGate) return _autoStatus; }
    }

    /// <summary>Starts the process-wide automatic updater: once at startup, then daily at a
    /// random time in the 02:00–05:00 local window.
    /// <paramref name="installBlocked"/> postpones launching the installer while it returns true (unsaved work);
    /// the daily run ignores it and installs regardless.
    /// <paramref name="showUpdateNotice"/> shows the countdown notice before installing and returns whether
    /// to proceed; <paramref name="exitForUpdate"/> closes the app cleanly before the installer runs.</summary>
    public static void StartAutoUpdater(Func<bool>? installBlocked = null,
        Func<string, bool>? showUpdateNotice = null, Action? exitForUpdate = null)
    {
        if (Interlocked.Exchange(ref _autoStarted, 1) != 0) return;
        _installBlocked = installBlocked;
        _showUpdateNotice = showUpdateNotice;
        _exitForUpdate = exitForUpdate;
        lock (AutoGate)
            _nextDailyUpdate = NextDailyUpdate(DateTime.Now);
        _autoTimer = new System.Threading.Timer(_ => AutoUpdateTick(), null, AutoUpdateTimerInterval, AutoUpdateTimerInterval);
        _ = RunAutoUpdateAsync("startup");
    }

    public static void StopAutoUpdater()
    {
        if (Interlocked.Exchange(ref _autoStarted, 0) == 0) return;
        _installBlocked = null;
        _showUpdateNotice = null;
        _exitForUpdate = null;
        _autoTimer?.Dispose();
        _autoTimer = null;
        bool changed;
        lock (AutoGate)
        {
            changed = _autoStatus.Phase != AutoUpdatePhase.Idle;
            _autoStatus = new AutoUpdateStatus(AutoUpdatePhase.Idle, null);
        }
        if (changed) RaiseAutoStatusChanged();
    }

    /// <summary>A random time in the daily 02:00–05:00 local window strictly after <paramref name="now"/>.</summary>
    internal static DateTime NextDailyUpdate(DateTime now) => UpdateSchedule.NextDaily(now);

    internal static DateTime NextDailyUpdate(DateTime now, Random random) => UpdateSchedule.NextDaily(now, random);

    private static void AutoUpdateTick()
    {
        var now = DateTime.Now;
        bool due;
        lock (AutoGate)
        {
            due = now >= _nextDailyUpdate;
            if (due) _nextDailyUpdate = NextDailyUpdate(now.Date.AddDays(1));
        }
        if (due) _ = RunAutoUpdateAsync("daily");
    }

    private static void SetAutoStatus(AutoUpdateStatus status)
    {
        lock (AutoGate)
            _autoStatus = status;
        RaiseAutoStatusChanged();
    }

    private static void RaiseAutoStatusChanged()
    {
        var handlers = AutoStatusChanged;
        if (handlers == null) return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action)handler)();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Update status listener failed.", ex);
            }
        }
    }

    /// <summary>
    /// Checks for a newer release, downloads it and starts its installer without asking.
    /// Runs on every process start, from the daily 02:00–05:00 random timer and from
    /// the manual "Update Now" action. With the BKUpdateService installed the service
    /// performs the update silently; the in-process path remains as a fallback when the
    /// service is unavailable.
    /// </summary>
    internal static async Task<bool> RunAutoUpdateAsync(
        string reason,
        Func<ReleaseInfo, Action<UpdateProgress>?, CancellationToken, Task<string>>? download = null,
        Func<string, Task>? launch = null,
        CancellationToken ct = default,
        Func<bool>? installBlocked = null,
        Func<string, bool>? showUpdateNotice = null,
        Action? exitForUpdate = null)
    {
        var attempt = await RunUpdateAttemptAsync(reason, download, launch, ct, installBlocked,
            showUpdateNotice, exitForUpdate).ConfigureAwait(false);
        return attempt.Updated;
    }

    internal static Task<AutoUpdateAttempt> RunManualUpdateAsync(
        Func<ReleaseInfo, Action<UpdateProgress>?, CancellationToken, Task<string>>? download = null,
        Func<string, Task>? launch = null,
        CancellationToken ct = default,
        Func<bool>? installBlocked = null,
        Func<string, bool>? showUpdateNotice = null,
        Action? exitForUpdate = null) =>
        RunUpdateAttemptAsync("manual", download, launch, ct, installBlocked, showUpdateNotice, exitForUpdate);

    private static async Task<AutoUpdateAttempt> RunUpdateAttemptAsync(
        string reason,
        Func<ReleaseInfo, Action<UpdateProgress>?, CancellationToken, Task<string>>? download,
        Func<string, Task>? launch,
        CancellationToken ct,
        Func<bool>? installBlocked,
        Func<string, bool>? showUpdateNotice,
        Action? exitForUpdate)
    {
        showUpdateNotice ??= _showUpdateNotice;
        exitForUpdate ??= _exitForUpdate;
        bool holdForProceed = showUpdateNotice != null || exitForUpdate != null;
        var exitCalled = false;
        void ExitOnce()
        {
            if (exitCalled) return;
            exitCalled = true;
            if (exitForUpdate == null) return;
            try
            {
                exitForUpdate();
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Automatic update ({reason}): exiting for the installer failed.", ex);
            }
        }
        bool useService = download == null && launch == null;
        bool dailyUnattended = string.Equals(reason, "daily", StringComparison.Ordinal);
        bool IsBlocked() => !dailyUnattended && IsInstallBlocked(installBlocked);
        download ??= (release, progress, token) => DownloadInstallerAsync(release, progress, token);
        lock (AutoGate)
        {
            if (_autoBusy) return new AutoUpdateAttempt(false, Busy: true);
            _autoBusy = true;
        }
        try
        {
            if (useService)
            {
                if (IsBlocked())
                {
                    AppLog.Info($"Automatic update ({reason}): install postponed until no document has unsaved changes.");
                    SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                    return new AutoUpdateAttempt(false, Postponed: true);
                }
                SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Checking, null));
                _serviceRelease = null;
                bool readyBlocked = false;
                bool noticeDeclined = false;
                bool ApproveReady(string version, CancellationToken token)
                {
                    if (IsBlocked())
                    {
                        readyBlocked = true;
                        AppLog.Info($"Automatic update ({reason}): install postponed until no document has unsaved changes.");
                        return false;
                    }
                    if (showUpdateNotice != null)
                    {
                        bool proceed;
                        try
                        {
                            proceed = showUpdateNotice(version);
                        }
                        catch (Exception ex)
                        {
                            AppLog.Warn($"Automatic update ({reason}): the update notice failed.", ex);
                            proceed = false;
                        }
                        if (!proceed)
                        {
                            noticeDeclined = true;
                            AppLog.Info($"Automatic update ({reason}): installing {version} was cancelled at the update notice.");
                            return false;
                        }
                    }
                    if (IsBlocked())
                    {
                        readyBlocked = true;
                        AppLog.Info($"Automatic update ({reason}): install postponed until no document has unsaved changes.");
                        return false;
                    }
                    return true;
                }
                UpdateClientOutcome outcome;
                try
                {
                    outcome = await ServiceClient.UpdateNowAsync(reason, OnServiceUpdateMessage, ct,
                        holdForProceed: holdForProceed,
                        approveReady: holdForProceed ? ApproveReady : null,
                        afterProceed: holdForProceed ? ExitOnce : null).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Automatic update ({reason}): update service request failed.", ex);
                    outcome = UpdateClientOutcome.Unavailable;
                }
                if (outcome.Handled)
                {
                    if (outcome.Updated)
                    {
                        if (holdForProceed) ExitOnce();
                        var serviceRelease = _serviceRelease ?? new ReleaseInfo(outcome.ReleaseVersion ?? "", "", "", "", "");
                        if (AutoStatus.Phase != AutoUpdatePhase.Installing)
                            SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Installing, serviceRelease, serviceRelease.AssetSize, serviceRelease.AssetSize));
                        AppLog.Info($"Automatic update ({reason}): update service started the silent installer for {serviceRelease.Version}.");
                        _ = ResetInstallingStatusLater(serviceRelease);
                        return new AutoUpdateAttempt(true);
                    }
                    if (!string.IsNullOrEmpty(outcome.Error))
                    {
                        AppLog.Warn($"Automatic update ({reason}): update service reported: {outcome.Error}");
                        SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                        return new AutoUpdateAttempt(false, Error: outcome.Error);
                    }
                    SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                    return new AutoUpdateAttempt(false, Postponed: readyBlocked, Cancelled: noticeDeclined);
                }
                AppLog.Info($"Automatic update ({reason}): update service is not available; using the built-in updater.");
            }
            SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Checking, null));
            var check = await CheckForUpdateCoreAsync().ConfigureAwait(false);
            if (check.Release == null)
            {
                SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                return new AutoUpdateAttempt(false, Error: check.Error);
            }
            var release = check.Release;
            AppLog.Info($"Automatic update ({reason}): BkCad {release.Version} is available; downloading.");
            SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Downloading, release, 0, release.AssetSize));
            string installer;
            try
            {
                installer = await download(release, progress =>
                    SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Downloading, release, progress.Received, progress.Total)), ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                return new AutoUpdateAttempt(false);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Automatic update ({reason}): download failed; will retry on the next check.", ex);
                SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                return new AutoUpdateAttempt(false, Error: ex.Message);
            }
            if (IsBlocked())
            {
                AppLog.Info($"Automatic update ({reason}): install postponed until no document has unsaved changes.");
                SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                return new AutoUpdateAttempt(false, Postponed: true);
            }
            if (showUpdateNotice != null)
            {
                SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Ready, release, release.AssetSize, release.AssetSize));
                bool proceed;
                try
                {
                    proceed = showUpdateNotice(release.Version);
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Automatic update ({reason}): the update notice failed.", ex);
                    proceed = false;
                }
                if (!proceed)
                {
                    AppLog.Info($"Automatic update ({reason}): installing {release.Version} was cancelled at the update notice.");
                    SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                    return new AutoUpdateAttempt(false, Cancelled: true);
                }
                if (IsBlocked())
                {
                    AppLog.Info($"Automatic update ({reason}): install postponed until no document has unsaved changes.");
                    SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                    return new AutoUpdateAttempt(false, Postponed: true);
                }
            }
            SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Installing, release, release.AssetSize, release.AssetSize));
            try
            {
                if (launch == null)
                    await Task.Run(() => LaunchInstaller(installer), ct).ConfigureAwait(false);
                else
                    await launch(installer).ConfigureAwait(false);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                AppLog.Warn($"Automatic update ({reason}): the elevation prompt was declined.");
                SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                return new AutoUpdateAttempt(false, Error: Loc.T("The elevation prompt was declined."));
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Automatic update ({reason}): the installer could not be started.", ex);
                SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Idle, null));
                return new AutoUpdateAttempt(false, Error: ex.Message);
            }
            if (exitForUpdate != null) ExitOnce();
            AppLog.Info($"Automatic update ({reason}): installer started ({installer}).");
            _ = ResetInstallingStatusLater(release);
            return new AutoUpdateAttempt(true);
        }
        finally
        {
            lock (AutoGate)
                _autoBusy = false;
        }
    }

    private static void OnServiceUpdateMessage(UpdateMessage message)
    {
        if (message.Type != UpdateMessageTypes.Status || string.IsNullOrEmpty(message.Phase)) return;
        if (message.Phase == UpdatePhases.Checking)
        {
            SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Checking, null));
            return;
        }
        if (message.Phase == UpdatePhases.Downloading)
        {
            var release = ServiceRelease(message.ReleaseVersion ?? "", message.Total);
            SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Downloading, release, message.Received, release.AssetSize));
            return;
        }
        if (message.Phase == UpdatePhases.Ready)
        {
            var release = ServiceRelease(message.ReleaseVersion ?? "", message.Total);
            SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Ready, release, release.AssetSize, release.AssetSize));
            return;
        }
        if (message.Phase == UpdatePhases.Installing)
        {
            var release = ServiceRelease(message.ReleaseVersion ?? "", message.Total);
            SetAutoStatus(new AutoUpdateStatus(AutoUpdatePhase.Installing, release, release.AssetSize, release.AssetSize));
        }
    }

    private static ReleaseInfo ServiceRelease(string version, long size)
    {
        var current = _serviceRelease;
        if (current != null && current.Version == version && (current.AssetSize != 0 || size == 0)) return current;
        var release = new ReleaseInfo(version, version.Length > 0 ? "v" + version : "", "", "", "", AssetSize: size);
        _serviceRelease = release;
        return release;
    }

    private static bool IsInstallBlocked(Func<bool>? check)
    {
        try
        {
            return (check ?? _installBlocked)?.Invoke() == true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Automatic update: the unsaved-work check failed; postponing the install.", ex);
            return true;
        }
    }

    private static async Task ResetInstallingStatusLater(ReleaseInfo release)
    {
        await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        bool reset;
        lock (AutoGate)
        {
            reset = (_autoStatus.Phase == AutoUpdatePhase.Installing || _autoStatus.Phase == AutoUpdatePhase.Ready)
                && ReferenceEquals(_autoStatus.Release, release);
            if (reset) _autoStatus = new AutoUpdateStatus(AutoUpdatePhase.Idle, null);
        }
        if (reset) RaiseAutoStatusChanged();
    }

    private static string StatePath => Path.Combine(AppStore.Dir, "update.json");

    private static readonly object StateGate = new();

    private static UpdateState LoadStateCore()
    {
        var s = new UpdateState();
        try
        {
            if (!File.Exists(StatePath)) return s;
            if (JsonNode.Parse(File.ReadAllText(StatePath)) is not JsonObject o) return s;
            s.LastRunVersion = Str(o, "lastRun");
            s.LastCheckUtc = Long(o, "lastCheckUtc");
            s.LatestVersion = Str(o, "latest");
            s.LatestName = Str(o, "latestName");
            s.LatestNotes = Str(o, "latestNotes");
            s.LatestUrl = Str(o, "latestUrl");
            s.SkippedVersion = Str(o, "skipped");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AppLog.Warn("Update state could not be read; starting fresh.", ex);
        }
        return s;
    }

    private static void SaveStateCore(UpdateState s)
    {
        var path = StatePath;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(AppStore.Dir);
            var o = new JsonObject
            {
                ["lastRun"] = s.LastRunVersion,
                ["lastCheckUtc"] = s.LastCheckUtc,
                ["latest"] = s.LatestVersion,
                ["latestName"] = s.LatestName,
                ["latestNotes"] = s.LatestNotes,
                ["latestUrl"] = s.LatestUrl,
                ["skipped"] = s.SkippedVersion,
            };
            File.WriteAllText(temp, o.ToJsonString());
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Update state could not be saved.", ex);
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Update state: temporary file could not be removed.", cleanup);
            }
        }
    }

    public static UpdateState LoadState()
    {
        lock (StateGate) return LoadStateCore();
    }

    public static void SaveState(UpdateState s)
    {
        lock (StateGate) SaveStateCore(s);
    }

    private static T MutateState<T>(Func<UpdateState, T> mutate)
    {
        lock (StateGate)
        {
            var s = LoadStateCore();
            var result = mutate(s);
            SaveStateCore(s);
            return result;
        }
    }

    private static void MutateState(Action<UpdateState> mutate) =>
        MutateState<object?>(s =>
        {
            mutate(s);
            return null;
        });

    public static Version NormalizeVersion(string? text) => UpdateVersions.NormalizeVersion(text);

    public static bool IsNewer(string candidate, string current) => UpdateVersions.IsNewer(candidate, current);

    public static bool SameVersion(string a, string b) => UpdateVersions.SameVersion(a, b);

    public static Task<ReleaseInfo> FetchLatestAsync() =>
        UpdateFeed.FetchLatestAsync(Http, (message, error) => AppLog.Warn(message, error));

    public static ReleaseInfo ParseRelease(string json) => UpdateFeed.ParseRelease(json);

    /// <summary>The installer file name of a release, derived from the version when the feed lists no asset.</summary>
    public static string SetupFileName(ReleaseInfo release) => UpdateFeed.SetupFileName(release);

    /// <summary>Download points in preference order: office share, company server, then GitHub.</summary>
    public static IReadOnlyList<UpdateSourceCandidate> DownloadSources(ReleaseInfo release) => UpdateFeed.DownloadSources(release);

    /// <summary>Checks for a newer release, records its version and notes, and returns it when it is newer.</summary>
    public static async Task<ReleaseInfo?> CheckForUpdateAsync() =>
        (await CheckForUpdateCoreAsync().ConfigureAwait(false)).Release;

    private static async Task<(ReleaseInfo? Release, string? Error)> CheckForUpdateCoreAsync()
    {
        ReleaseInfo release;
        try
        {
            release = await FetchLatestAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Offline or throttled: stay silent and retry on the next check.
            AppLog.Warn("Automatic update check failed.", ex);
            return (null, ex.Message);
        }
        var newer = MutateState(state =>
        {
            state.LastCheckUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            state.LatestVersion = release.Version;
            state.LatestName = release.Name;
            state.LatestNotes = release.Notes;
            state.LatestUrl = release.Url;
            return IsNewer(release.Version, AppInfo.VersionText);
        });
        return (newer ? release : null, null);
    }

    public static Task<string> DownloadInstallerAsync(ReleaseInfo release, Action<UpdateProgress>? progress, CancellationToken ct) =>
        DownloadInstallerAsync(release, DownloadSources(release), progress, ct);

    /// <summary>Downloads the installer into the update cache, trying each source until one passes the size and digest checks.</summary>
    public static Task<string> DownloadInstallerAsync(ReleaseInfo release, IReadOnlyList<UpdateSourceCandidate> sources,
        Action<UpdateProgress>? progress, CancellationToken ct) =>
        UpdateFeed.DownloadInstallerAsync(DownloadHttp, release, sources, progress, ct,
            Path.Combine(Path.GetTempPath(), "BkCad", "Updates"),
            (message, error) => AppLog.Warn(message, error));

    /// <summary>Starts the downloaded MSI elevated in the passive progress UI (fallback when the update service is not installed).</summary>
    public static void LaunchInstaller(string msiPath)
    {
        var msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        var psi = new ProcessStartInfo(msiexec, BuildFallbackInstallArguments(msiPath))
        {
            UseShellExecute = true,
            Verb = "runas",
        };
        Process.Start(psi)?.Dispose();
    }

    internal static string BuildFallbackInstallArguments(string msiPath) =>
        $"/i \"{msiPath}\" /passive /norestart BKRELAUNCHAPP=1";

    /// <summary>Runs once after the main window appears and shows the post-update notice.</summary>
    public static Task OnStartupAsync(Form owner)
    {
        if (_startupDone) return Task.CompletedTask;
        _startupDone = true;
        var current = AppInfo.VersionText;
        var (previous, latestVersion, latestNotes, upgraded) = MutateState(state =>
        {
            var prev = state.LastRunVersion;
            var upg = prev.Length > 0 && IsNewer(current, prev);
            state.LastRunVersion = current;
            return (prev, state.LatestVersion, state.LatestNotes, upg);
        });
        if (upgraded)
        {
            var notes = ReleaseNotes.For(current);
            if (notes.Length == 0 && SameVersion(latestVersion, current)) notes = latestNotes;
            Show(owner, UpdateDialog.WhatsNew(current, previous, notes));
        }
        return Task.CompletedTask;
    }

    /// <summary>The Help / app menu "Check for updates..." action.</summary>
    public static async Task CheckNowAsync(Form owner)
    {
        if (_manualBusy) return;
        _manualBusy = true;
        try
        {
            ReleaseInfo release;
            if (!owner.IsDisposed) owner.UseWaitCursor = true;
            try
            {
                release = await FetchLatestAsync();
            }
            catch (Exception e)
            {
                if (!owner.IsDisposed) owner.UseWaitCursor = false;
                Show(owner, UpdateDialog.Failed(Describe(e)));
                return;
            }
            if (owner.IsDisposed) return;
            owner.UseWaitCursor = false;
            var newer = MutateState(state =>
            {
                state.LastCheckUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                state.LatestVersion = release.Version;
                state.LatestName = release.Name;
                state.LatestNotes = release.Notes;
                state.LatestUrl = release.Url;
                return IsNewer(release.Version, AppInfo.VersionText);
            });
            if (newer) await PromptAvailableAsync(owner, release);
            else Show(owner, UpdateDialog.UpToDate());
        }
        finally
        {
            _manualBusy = false;
        }
    }

    private static async Task PromptAvailableAsync(Form owner, ReleaseInfo release)
    {
        string? action;
        using (var dlg = UpdateDialog.Available(release))
        {
            if (!Show(owner, dlg)) return;
            action = dlg.ResultValue;
        }
        if (action == "skip")
        {
            MutateState(state => state.SkippedVersion = release.Version);
            return;
        }
        if (action != "update") return;
        if (IsInstallBlocked(null))
        {
            ShowSaveFirst(owner);
            return;
        }
        AutoUpdateAttempt attempt;
        try
        {
            attempt = await RunManualUpdateAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Manual update failed.", ex);
            attempt = new AutoUpdateAttempt(false, Error: ex.Message);
        }
        if (owner.IsDisposed) return;
        if (attempt.Updated || attempt.Cancelled) return;
        if (attempt.Postponed)
        {
            ShowSaveFirst(owner);
            return;
        }
        if (attempt.Busy)
        {
            MessageBox.Show(owner, Loc.T("An update is already in progress."), Loc.T("Software Update"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!string.IsNullOrEmpty(attempt.Error))
        {
            Show(owner, UpdateDialog.UpdateFailed(attempt.Error));
            return;
        }
        Show(owner, UpdateDialog.UpToDate());
    }

    private static void ShowSaveFirst(Form owner)
    {
        if (owner.IsDisposed) return;
        MessageBox.Show(owner, Loc.T("Save your changes before updating BkCad."), Loc.T("Software Update"),
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static bool Show(Form owner, UpdateDialog dlg)
    {
        if (owner.IsDisposed) return false;
        dlg.ShowDialog(owner);
        return true;
    }

    private static string Describe(Exception e) => e switch
    {
        TaskCanceledException => Loc.T("The request timed out."),
        _ => e.Message,
    };

    private static string Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s ?? "" : "";

    private static long Long(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
}
