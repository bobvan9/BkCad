// The modal dialogs of the parametric workspace (app/dialogs.ts): material,
// part properties, options, mass properties, shortcuts and about.

using System.Diagnostics;
using BkCad.Editor;
using BkCad.ThreeD;
using BkCad.ThreeD.Kernel;
using BkCad.ThreeD.Model;
using BkCad.ThreeD.Platform;

namespace BkCad.App.ThreeD;

internal sealed partial class ThreeDWorkspace
{
    /// <summary>Set while mass properties are calculated: running the command again then opens no second dialog.</summary>
    private static bool _massCalculating;

    private Task MaterialAsync()
    {
        MaterialRef? material;
        using (var dlg = new MaterialDialog(_session.Store.Doc))
        {
            if (dlg.ShowDialog(_host) != DialogResult.OK || dlg.ResultValue != "ok") return Task.CompletedTask;
            material = dlg.MaterialResult;
        }
        _session.Store.Change(Loc.T("Edit material"), d => d.Material = material);
        return Task.CompletedTask;
    }

    private async Task PropertiesAsync()
    {
        bool ok;
        string newName;
        UnitSystem units;
        int decimals;
        using (var dlg = new PropertiesDialog(_session.Store.Doc))
        {
            ok = dlg.ShowDialog(_host) == DialogResult.OK && dlg.ResultValue == "ok";
            newName = dlg.PartName;
            units = dlg.PartUnits;
            decimals = dlg.Decimals;
        }
        if (!ok) return;
        var oldName = _session.Store.Doc.Name;
        var renaming = newName != oldName;
        _session.Store.BeginBatch(Loc.T("Part properties"));
        _session.Store.Change(Loc.T("Part properties"), d =>
        {
            Document.ChangeUnits(d, units);
            d.Decimals = decimals;
        });
        if (renaming)
        {
            // The batch ends with the cloud rename: a failure then leaves the name unchanged.
            var open = true;
            Action? off = null;
            void End()
            {
                if (!open) return;
                open = false;
                off?.Invoke();
                _session.Store.EndBatch();
            }
            off = _session.Store.On(_ =>
            {
                if (_session.Store.Doc.Name != oldName) End();
            });
            try
            {
                await RenameAsync(newName);
            }
            finally
            {
                End();
            }
        }
        else
        {
            _session.Store.EndBatch();
        }
        Invalidate();
    }

    private Task OptionsAsync()
    {
        using var dlg = new OptionsDialog(() => _settings, ChangeSettings, SaveSettings, Theme.GetThemeChoice, SetThemeChoice, _commands);
        dlg.ShowDialog(_host);
        return Task.CompletedTask;
    }

    private Task AppearanceAsync()
    {
        using var dlg = new AppearanceDialog(this);
        dlg.ShowDialog(_host);
        return Task.CompletedTask;
    }

    private async Task MassPropertiesAsync()
    {
        if (_massCalculating) return;
        _massCalculating = true;
        // A large part takes a while: say so rather than seem to ignore the click.
        var busy = Loc.T("Calculating mass properties...");
        SetStatus(busy);
        var replaced = false;
        var off = _session.Store.On(reason =>
        {
            if (reason == "load") replaced = true;
        });
        MassProperties? mp = null;
        try
        {
            await Task.Yield();
            if (replaced) return;
            if (_session.Bbox == null)
            {
                AddToast("warning", null, Loc.T("There is no solid body yet."));
                return;
            }
            try
            {
                mp = _session.MassProperties();
            }
            catch (Exception e)
            {
                if (!replaced) AddToast("error", null, e.Message);
                return;
            }
            if (mp == null || replaced) return;
        }
        finally
        {
            _massCalculating = false;
            ClearStatus(busy);
            off();
        }
        using var dlg = new MassPropertiesDialog(_session.Store.Doc, mp, _session.Store,
            () => AddToast("info", null, Loc.T("Copied to the clipboard"), null, 1800));
        dlg.ShowDialog(_host);
    }

    private void ShowShortcuts()
    {
        using var dlg = new ThreeDShortcutsDialog(_commands);
        dlg.ShowDialog(_host);
    }

    private void ShowAbout()
    {
        using var dlg = new AboutDialog(OpenRepo, OpenNotices);
        dlg.ShowDialog(_host);
    }

    private void OpenNotices()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "licenses", "THIRD_PARTY_NOTICES.txt");
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return;
            }
            ShowInfoToast("The third-party notices are missing from this build.");
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
    }
}
