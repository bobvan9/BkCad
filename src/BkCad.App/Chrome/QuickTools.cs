// Windows accessory tools shared by the tray menu and the launch chooser.

using System.Diagnostics;
using BkCad.App.Translate;

namespace BkCad.App.Chrome;

internal static class QuickTools
{
    public static void Screenshot() => ScreenshotTool.Start();

    public static void ScreenTranslate() => ScreenTranslator.Start();

    public static void Notepad() => Run("notepad.exe");

    public static void Calculator() => Run("calc.exe");

    private static void Run(string fileName)
    {
        try
        {
            Process.Start(new ProcessStartInfo(fileName) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not start {fileName}.", ex);
        }
    }
}
