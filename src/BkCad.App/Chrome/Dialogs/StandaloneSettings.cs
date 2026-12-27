// Options opened without a workspace window: the start page and the tray
// menu's gear both edit the stored settings directly, so the next workspace
// picks them up.

using System.Globalization;
using System.Security.Cryptography;
using BkCad.App.Mail;
using BkCad.App.Pdf;
using BkCad.App.Roam;
using BkCad.App.Translate;
using BkCad.App.ThreeD;
using BkCad.Editor;
using ThreeDSettings = BkCad.ThreeD.App.Settings;

namespace BkCad.App.Chrome;

internal static class StandaloneSettings
{
    public static void Show(IWin32Window? owner, Action refresh)
    {
        var settings = AppStore.LoadSettings();
        var theme = AppStore.LoadTheme();
        MailAccountBook book;
        try
        {
            book = MailAccountStore.Load();
        }
        catch (MailAccountStoreException ex)
        {
            AppLog.Warn("Options: mailbox accounts could not be read; the list starts empty.", ex);
            book = new MailAccountBook();
        }
        var storage = MailStorageSettingsStore.Load();
        var prefs = MailPreferencesStore.Load();

        void Notify(string text, string title, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            if (owner != null) MessageBox.Show(owner, text, title, buttons, icon);
            else MessageBox.Show(text, title, buttons, icon);
        }

        void ApplySetting(string key, object value)
        {
            switch (key)
            {
                case "polarInc":
                    settings.PolarInc = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "snapSpacing":
                    settings.SnapSpacing = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "gridSpacing":
                    settings.GridSpacing = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "pickbox":
                    settings.Pickbox = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "aperture":
                    settings.Aperture = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "gripSize":
                    settings.GripSize = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case "osnapModes":
                    settings.OsnapModes = ((IEnumerable<string>)value).ToList();
                    break;
                default:
                {
                    var b = Convert.ToBoolean(value);
                    if (b && key == "ortho") settings.Polar = false;
                    else if (b && key == "polar") settings.Ortho = false;
                    switch (key)
                    {
                        case "grid": settings.Grid = b; break;
                        case "snap": settings.Snap = b; break;
                        case "ortho": settings.Ortho = b; break;
                        case "polar": settings.Polar = b; break;
                        case "osnap": settings.Osnap = b; break;
                        case "otrack": settings.Otrack = b; break;
                        case "dyn": settings.Dyn = b; break;
                        case "lwDisplay": settings.LwDisplay = b; break;
                        case "selPreview": settings.SelPreview = b; break;
                        case "showUcs": settings.ShowUcs = b; break;
                        case "showCmdLine": settings.ShowCmdLine = b; break;
                        case "trackpadPan": settings.TrackpadPan = b; break;
                    }
                    break;
                }
            }
            AppStore.SaveSettings(settings);
        }

        void SetTheme(ThemeMode mode)
        {
            AppStore.SaveTheme(mode);
            ThemeManager.Set(mode);
            refresh();
        }

        void SetLanguage(Lang lang)
        {
            if (AppWindows.Current is { } windows)
            {
                windows.SetLanguage(lang);
            }
            else
            {
                AppStore.SaveLanguage(lang);
                Loc.Set(lang);
            }
            refresh();
        }

        ThreeDSettings GetThreeD()
        {
            ThreeDDesktop.Install();
            return ThreeDWorkspace.LoadStoredSettings();
        }

        void SetThreeD(ThreeDSettings next)
        {
            ThreeDDesktop.Install();
            ThreeDWorkspace.SaveStoredSettings(next);
        }

        void OpenDrafting(IWin32Window dialogOwner) => DraftingDialog.Show(dialogOwner, settings, ApplySetting);

        async void ApplyMailAccounts(MailAccountsDialogResult result)
        {
            try
            {
                await ApplyMailSettingsAsync(result);
            }
            catch (Exception ex) when (ex is MailBackendException or IOException or UnauthorizedAccessException or CryptographicException)
            {
                AppLog.Error("Options: could not save the mailbox settings.", ex);
                if (owner is Form { IsDisposed: true }) return;
                Notify(
                    ex is MailBackendException ? ex.Message : Loc.F("Could not save the mailbox settings: {0}", ex.Message),
                    Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void ApplyMailPreferences(MailPreferences next)
        {
            try
            {
                MailPreferencesStore.Save(next.Clone().Normalized());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("Options: could not save the mail preferences.", ex);
                if (owner is Form { IsDisposed: true }) return;
                Notify(Loc.F("Could not save the mail settings: {0}", ex.Message),
                    Loc.T("Mail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        var actions = new SettingsDialogActions(
            ApplySetting, SetTheme, SetLanguage,
            GetThreeD, SetThreeD, OpenDrafting,
            book, storage, prefs, ApplyMailAccounts, ApplyMailPreferences,
            AutoStart.IsEnabled, AutoStart.SetEnabled,
            GetTranslateService: TranslateBackgroundService.IsSettingEnabled,
            SetTranslateService: TranslateBackgroundService.SetEnabled,
            SaveModuleShortcuts: map =>
            {
                if (!AppStore.SaveModuleShortcuts(map)) return false;
                DimensionWindow.ApplyShortcutsAll(map[ModuleKind.Pdf]);
                return true;
            });
        var outcome = SettingsDialog.Show(owner, settings, theme, actions);
        if (outcome is SettingsDialogOutcome.DownloadCloud or SettingsDialogOutcome.UploadCloud)
            _ = RunRoamFromOptionsAsync(outcome == SettingsDialogOutcome.UploadCloud, owner, refresh);
    }

    private static async Task ApplyMailSettingsAsync(MailAccountsDialogResult result)
    {
        var nextStorage = result.Storage.Normalized();
        var oldStorage = MailStorageSettingsStore.Load();
        var storageChanged = !oldStorage.SameAs(nextStorage);
        var layoutChanged = storageChanged && !MailStorageLayout.For(oldStorage).SameAs(MailStorageLayout.For(nextStorage));
        var nextBook = result.Book.Clone();
        nextBook.Normalize();
        try
        {
            MailAccountStore.Save(nextBook);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new MailBackendException(Loc.F("Could not save the mailbox settings: {0}", ex.Message));
        }
        if (layoutChanged)
        {
            var from = MailStorageLayout.For(oldStorage);
            var to = MailStorageLayout.For(nextStorage);
            var migration = new MailMigrationResult(0, 0);
            for (var attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    migration = await Task.Run(() => MailStorageMigration.Migrate(from, to)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("Mail: storage migration attempt failed while saving Options.", ex);
                    migration = new MailMigrationResult(0, 1);
                }
                if (migration.FailedFiles == 0) break;
                if (attempt < 5) await Task.Delay(300 * (attempt + 1)).ConfigureAwait(false);
            }
            if (migration.FailedFiles > 0)
            {
                AppLog.Error($"Mail: storage migration failed; {migration.FailedFiles} file(s) could not be copied from {from.Root} to {to.Root}. The old folder stays in use.");
                throw new MailBackendException(Loc.F("Could not move the mail data to the new folder: {0} file(s) could not be copied. The old folder is still in use.", migration.FailedFiles));
            }
        }
        if (storageChanged)
        {
            try
            {
                MailStorageSettingsStore.Save(nextStorage);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new MailBackendException(Loc.F("Could not save the mail storage settings: {0}", ex.Message));
            }
        }
    }

    private static async Task RunRoamFromOptionsAsync(bool upload, IWin32Window? owner, Action refresh)
    {
        RoamManualResult result;
        try
        {
            result = upload ? await RoamService.Shared.UploadNowAsync() : await RoamService.Shared.DownloadNowAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Manual configuration sync from the start page failed.", ex);
            result = RoamManualResult.Failed;
        }
        if (owner is Form { IsDisposed: true }) return;
        refresh();
        var text = result switch
        {
            RoamManualResult.Ok => Loc.T(upload ? "Configuration uploaded to the cloud." : "Configuration downloaded from the cloud."),
            RoamManualResult.NotConnected => Loc.T("Sign in to the ERP workspace first to upload or download the configuration."),
            RoamManualResult.NoCloudConfig => Loc.T("No configuration is saved in the cloud yet."),
            _ => Loc.T("Could not upload or download the configuration. Check the network and try again."),
        };
        if (owner != null)
            MessageBox.Show(owner, text, "BkCad", MessageBoxButtons.OK,
                result == RoamManualResult.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        else
            MessageBox.Show(text, "BkCad", MessageBoxButtons.OK,
                result == RoamManualResult.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }
}
