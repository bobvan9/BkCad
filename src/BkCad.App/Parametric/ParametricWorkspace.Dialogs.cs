// The modal dialogs of the parametric workspace (app/dialogs.ts): equations,
// material, part properties, options, mass properties, shortcuts and about.

using System.Diagnostics;
using BkCad.Parametric;
using BkCad.Parametric.Kernel;
using BkCad.Parametric.Model;
using BkCad.Parametric.Platform;

namespace BkCad.App.Parametric;

internal sealed partial class ParametricWorkspace
{
    /// <summary>Set while mass properties are calculated: running the command again then opens no second dialog.</summary>
    private static bool _massCalculating;

    private Task EquationsAsync()
    {
        using (var dlg = new EquationsDialog(_session.Store.Doc))
        {
            if (dlg.ShowDialog(_host) != DialogResult.OK || dlg.ResultValue != "ok") return Task.CompletedTask;
            dlg.Apply(_session.Store);
        }
        return Task.CompletedTask;
    }

    private Task MaterialAsync()
    {
        MaterialRef? material;
        using (var dlg = new MaterialDialog(_session.Store.Doc))
        {
            if (dlg.ShowDialog(_host) != DialogResult.OK || dlg.ResultValue != "ok") return Task.CompletedTask;
            material = dlg.MaterialResult;
        }
        _session.Store.Change("Edit material", d => d.Material = material);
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
        var unlinked = new List<string>();
        _session.Store.BeginBatch("Part properties");
        _session.Store.Change("Part properties", d =>
        {
            unlinked = Document.ChangeUnits(d, units);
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
        UnitsChanged(unlinked);
    }

    private Task OptionsAsync()
    {
        using var dlg = new OptionsDialog(() => _settings, ChangeSettings, SaveSettings, Theme.GetThemeChoice, SetThemeChoice, _commands);
        dlg.ShowDialog(_host);
        return Task.CompletedTask;
    }

    private async Task MassPropertiesAsync()
    {
        if (_massCalculating) return;
        _massCalculating = true;
        // A large part takes a while: say so rather than seem to ignore the click.
        const string busy = "Calculating mass properties...";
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
                AddToast("warning", null, "There is no solid body yet.");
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
        using var dlg = new MassPropertiesDialog(_session.Store.Doc, _session.Store.BuiltCount, mp, _session.Store,
            () => AddToast("info", null, "Copied to the clipboard", null, 1800));
        dlg.ShowDialog(_host);
    }

    private void ShowShortcuts()
    {
        using var dlg = new ParaShortcutsDialog(_commands);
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

    /// <summary>unitsChanged (dialogs.ts): reports the equations that could not be converted.</summary>
    internal void UnitsChanged(List<string> unlinked)
    {
        if (unlinked.Count > 0)
            AddToast("warning", "Some equations were replaced by their values",
                "These could not be converted to the new units and keep their size as plain numbers: " + string.Join(", ", unlinked) + ".", null, 9000);
        Invalidate();
    }
}
