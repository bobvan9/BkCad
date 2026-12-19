// The parametric workspace's ribbon: a shared RibbonBar with the Edit, Measure,
// View and Assembly pages. Every button is bound to a command in the registry, so its
// label, icon, enabled and checked states, description and shortcut follow the command table.

using BkCad.App.Chrome;
using BkCad.Editor;

namespace BkCad.App.ThreeD;

internal sealed partial class ThreeDWorkspace
{
    private RibbonBar? _ribbon;

    private float RibbonHeightCss => _ribbon?.HeightCss ?? 0f;

    private RibbonBar CreateRibbon()
    {
        var ribbon = new RibbonBar
        {
            AccessibleName = Loc.T("3D tools"),
            TakesFocus = true,
            Theme = static () => ModuleTheme.Ui(ModuleKind.ThreeD, ThreeDTheme.Ui()),
            Visible = false,
        };
        ribbon.SetTabs(new List<RibbonBarTab>
        {
            new()
            {
                Id = "edit", Label = "Edit",
                Panels =
                {
                    Panel("Position", ("centerOrigin", true), ("alignToXy", true), ("rotateZ", true)),
                    Panel("Scale", ("scaleUp", true), ("scaleDown", true), ("scaleRatio", true)),
                    Panel("Appearance", ("material", true), ("appearance", true)),
                },
            },
            new()
            {
                Id = "measure", Label = "Measure",
                Panels =
                {
                    Panel("Measure",
                        ("measure", true), ("quickMeasure", true),
                        ("measurePointToPoint", false), ("measurePointToLine", false), ("measurePointToFace", false),
                        ("measureLineToLine", false), ("measureLineToFace", false), ("measureFaceToFace", false),
                        ("measureRadius", false), ("measureDiameter", false), ("measureAngle", false)),
                    Panel("Analysis", ("massProperties", true), ("sectionView", true)),
                },
            },
            new()
            {
                Id = "view", Label = "View",
                Panels =
                {
                    Panel("Navigate", ("zoomFit", true), ("zoomIn", false), ("zoomOut", false), ("previousView", false)),
                    Panel("Orientation", ("normalTo", true),
                        ("viewFront", false), ("viewTop", false), ("viewRight", false),
                        ("viewBack", false), ("viewBottom", false), ("viewLeft", false),
                        ("viewIsometric", true)),
                    Panel("Display",
                        ("style:shadedEdges", true), ("style:shaded", true), ("style:wireframe", true),
                        ("style:hiddenRemoved", false), ("style:hiddenVisible", false), ("perspective", false)),
                },
            },
            new()
            {
                Id = "assembly", Label = "Assembly",
                Panels =
                {
                    Panel("Components", ("assemblyOpenPart", true), ("assemblyToggleVisible", true), ("assemblyShowAll", true)),
                    Panel("Structure", ("assemblyExpandAll", true), ("assemblyCollapseAll", true)),
                    Panel("Navigate", ("assemblyBack", true)),
                },
            },
        });
        ribbon.TabSelected += OnRibbonTabSelected;
        ribbon.HeightChanged += () =>
        {
            ArrangeChildren();
            Invalidate();
        };
        return ribbon;
    }

    private RibbonBarPanel Panel(string title, params (string Cmd, bool Big)[] items)
    {
        var panel = new RibbonBarPanel { Title = title };
        foreach (var (cmd, big) in items)
        {
            var id = cmd;
            panel.Items.Add(new RibbonBarItem
            {
                Id = id,
                Small = !big,
                LabelOf = () => _commands?.Label(id) ?? id,
                IconOf = () => _commands?.Get(id)?.Icon,
                Disabled = () => _commands == null || !_commands.IsEnabled(id),
                Checked = () => _commands != null && _commands.IsChecked(id),
                DescOf = () => _commands?.Get(id)?.Description,
                KeysOf = () =>
                {
                    var s = _commands?.Get(id)?.Shortcut;
                    return string.IsNullOrEmpty(s) ? null : ThreeDCommandRegistry.FormatShortcut(s);
                },
                Click = () => _commands?.Run(id),
            });
        }
        return panel;
    }

    private void OnRibbonTabSelected(string id)
    {
        _ribbonTab = id;
        ArrangeChildren();
        Invalidate();
    }

    private void SetRibbonTab(string id)
    {
        if (_ribbonTab == id) return;
        _ribbonTab = id;
        _ribbon?.SelectTab(id);
        ArrangeChildren();
        Invalidate();
    }
}
