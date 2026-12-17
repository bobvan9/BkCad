// Windows accessory tools shared by the tray menu and the launch chooser.

using System.Diagnostics;

namespace BkCad.App.Chrome;

internal static class QuickTools
{
    public static void Screenshot()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
        }
        catch
        {
            Run("SnippingTool.exe");
        }
    }

    public static void Notepad() => Run("notepad.exe");

    public static void Calculator() => Run("calc.exe");

    private static void Run(string fileName)
    {
        try
        {
            Process.Start(new ProcessStartInfo(fileName) { UseShellExecute = true });
        }
        catch
        {
            // The tool is not installed; nothing else to do.
        }
    }
}
