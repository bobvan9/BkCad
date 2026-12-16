using System.Runtime.InteropServices;

namespace BkCad.App.Chrome;

/// <summary>
/// A flat ComboBox whose cached client size can never drift from the real window.
/// <para>
/// FlatStyle.Flat paints through WinForms' FlatComboAdapter, which snapshots
/// ClientRectangle. ComboBox.WndProc swallows one WM_WINDOWPOSCHANGED right after
/// a WM_SETFONT that arrives while Width == 0, and that message is the only
/// place the cached bounds are refreshed. When the swallowed message is a
/// resize, the adapter keeps drawing the flat arrow button at the old width
/// (seen on the properties palette's layer/linetype/lineweight combos).
/// </para>
/// </summary>
internal sealed class FlatComboBox : ComboBox
{
    private const int WmPaint = 0x000F;
    private const int WmWindowPosChanged = 0x0047;
    private const int WmPrintClient = 0x0318;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmPaint || m.Msg == WmPrintClient)
        {
            SyncBoundsToNative();
            base.WndProc(ref m);
            return;
        }
        var before = ClientRectangle.Size;
        base.WndProc(ref m);
        if (m.Msg != WmWindowPosChanged) return;
        UpdateBounds();
        if (ClientRectangle.Size != before) Invalidate();
    }

    private void SyncBoundsToNative()
    {
        if (!IsHandleCreated || !GetClientRect(Handle, out var r)) return;
        if (ClientRectangle.Width == r.Right && ClientRectangle.Height == r.Bottom) return;
        UpdateBounds();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
}
