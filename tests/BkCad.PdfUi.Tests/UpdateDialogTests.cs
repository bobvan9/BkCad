using System.Reflection;
using BkCad.App.Chrome;
using BkCad.App.ThreeD;
using BkCad.Editor;
using BkCad.Update;

namespace BkCad.PdfUi.Tests;

public sealed class UpdateDialogTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Fact]
    public void AvailableDialogPrimaryActionStartsSilentUpdate()
    {
        UiHost.Run(() =>
        {
            var previous = Loc.Current;
            try
            {
                Loc.Set(Lang.Zh);
                var release = new ReleaseInfo("1.2.3.4", "v1.2.3.4", "BkCad 1.2.3.4", "Notes", "https://example.test/");
                using var dialog = UpdateDialog.Available(release);
                var foot = (Array)typeof(ThreeDFormDialog).GetField("_foot", AnyInstance)!.GetValue(dialog)!;
                var entries = foot.Cast<object>().Select(f => (
                    Label: (string)f.GetType().GetProperty("Label")!.GetValue(f)!,
                    Value: (string)f.GetType().GetProperty("Value")!.GetValue(f)!,
                    Primary: (bool)f.GetType().GetProperty("Primary")!.GetValue(f)!)).ToList();

                var primary = Assert.Single(entries, e => e.Primary);
                Assert.Equal("update", primary.Value);
                Assert.Equal("Update Now", primary.Label);
                Assert.Equal("立即更新", Loc.T(primary.Label));
                Assert.DoesNotContain(entries, e => e.Value == "download");
            }
            finally
            {
                Loc.Set(previous);
            }
        }, TimeSpan.FromSeconds(30));
    }
}
