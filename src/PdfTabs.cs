using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

sealed class PdfTabs : TabControl
{
    const int LeftDown = 0x0201;
    const int LeftUp = 0x0202;
    const int LeftDoubleClick = 0x0203;
    const int HorizontalScroll = 0x0114;
    const int ThumbPosition = 4;
    const int GetUpDownPosition = 0x0400 + 114;
    const int WheelNotch = 120;
    int wheelRemainder;
    TabPage pressedClose;

    public event Action<TabPage> CloseRequested;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr previous, string className, string windowName);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    public bool ScrollFromWheel(Point screenPoint, int delta)
    {
        if (TabCount < 2) return false;
        var point = PointToClient(screenPoint);
        var first = GetTabRect(0);
        if (!ClientRectangle.Contains(point) || point.Y < first.Top || point.Y >= first.Bottom) return false;

        var arrows = FindWindowEx(Handle, IntPtr.Zero, "msctls_updown32", null);
        if (arrows == IntPtr.Zero || !IsWindowVisible(arrows))
        {
            wheelRemainder = 0;
            return false;
        }

        wheelRemainder += delta;
        int steps = wheelRemainder / WheelNotch;
        wheelRemainder %= WheelNotch;
        if (steps == 0) return true;

        int current = SendMessage(arrows, GetUpDownPosition, IntPtr.Zero, IntPtr.Zero).ToInt32();
        int next = Math.Max(0, Math.Min(Math.Min(TabCount - 1, ushort.MaxValue), current - steps));
        if (next != current)
            SendMessage(Handle, HorizontalScroll, new IntPtr(ThumbPosition | (next << 16)), arrows);
        return true;
    }

    public static Rectangle CloseBounds(Rectangle tab)
    {
        return new Rectangle(tab.Right - 27, tab.Top, 24, tab.Height);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == LeftDown || message.Msg == LeftDoubleClick)
        {
            pressedClose = CloseTarget(message.LParam);
            if (pressedClose != null)
            {
                Capture = true;
                return;
            }
        }
        else if (message.Msg == LeftUp && pressedClose != null)
        {
            var page = pressedClose;
            pressedClose = null;
            Capture = false;
            if (page == CloseTarget(message.LParam) && CloseRequested != null) CloseRequested(page);
            return;
        }
        base.WndProc(ref message);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) pressedClose = null;
        base.OnMouseCaptureChanged(e);
    }

    TabPage CloseTarget(IntPtr position)
    {
        long packed = position.ToInt64();
        var point = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
        if (!ClientRectangle.Contains(point)) return null;
        // The first tab is the permanent merge workspace.
        for (int i = 1; i < TabCount; i++)
            if (CloseBounds(GetTabRect(i)).Contains(point)) return TabPages[i];
        return null;
    }
}
