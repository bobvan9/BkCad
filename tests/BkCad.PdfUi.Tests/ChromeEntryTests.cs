using BkCad.App.Chrome;
using BkCad.Editor.Commands;

namespace BkCad.PdfUi.Tests;

public sealed class ChromeEntryTests
{
    private static string ArgKey(object? args) => args switch
    {
        null => "",
        CmdMisc.ZoomArgs zoom => "zoom:" + zoom.Mode,
        _ => args.ToString() ?? args.GetType().Name,
    };

    [Fact]
    public void CadRibbonRepeatsNoCommandAndLeavesQuickToolsToTheTitleBar()
    {
        var slots = new List<(string Key, string Where)>();
        foreach (var tab in RibbonDef.Tabs)
        {
            foreach (var panel in tab.Panels)
            {
                foreach (var item in panel.Items)
                {
                    switch (item)
                    {
                        case RibbonCmd { Variants: not null } cmd:
                            var local = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var variant in cmd.Variants)
                            {
                                var id = variant.Cmd ?? cmd.Cmd;
                                var key = id + "|" + ArgKey(variant.Args ?? cmd.Args);
                                if (local.Add(key))
                                    slots.Add((key, $"{tab.Id}/{panel.Title}/{variant.Label ?? id}"));
                            }
                            break;
                        case RibbonCmd cmd:
                            slots.Add((cmd.Cmd + "|" + ArgKey(cmd.Args),
                                $"{tab.Id}/{panel.Title}/{cmd.Label ?? cmd.Cmd}"));
                            break;
                        case RibbonRow row:
                            foreach (var child in row.Items)
                                slots.Add((child.Cmd + "|" + ArgKey(child.Args),
                                    $"{tab.Id}/{panel.Title}/{child.Label ?? child.Cmd}"));
                            break;
                    }
                }
                foreach (var more in panel.More ?? new List<RibbonMore>())
                    slots.Add((more.Cmd + "|" + ArgKey(more.Args),
                        $"{tab.Id}/{panel.Title}/{more.Label ?? more.Cmd}"));
            }
        }

        var duplicates = slots
            .GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} at {string.Join(" and ", g.Select(s => s.Where))}")
            .ToList();
        Assert.Empty(duplicates);

        var quickIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NEW", "OPEN", "CLOSE", "SAVE", "UNDO", "REDO", "PLOT", "OPTIONS",
        };
        var shared = slots
            .Where(s => quickIds.Contains(s.Key.Split('|')[0]))
            .Select(s => s.Where)
            .ToList();
        Assert.Empty(shared);
    }
}
