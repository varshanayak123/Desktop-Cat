using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace DesktopCat;

public sealed class WinInfo
{
    public IntPtr Hwnd;
    public Rect R;
    public bool Perchable;
}

public interface IWorld
{
    IReadOnlyList<WinInfo> Windows { get; }
    IntPtr Foreground { get; }
    Rect? RectOf(IntPtr h);
    bool Exposed(IntPtr h, double x);
}

public sealed class WindowWorld : IWorld
{
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);

    static readonly HashSet<string> SkipClasses = new()
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow"
    };

    Matrix _inv = Matrix.Identity;
    Rect _work = new(0, 0, 1920, 1080);
    double _thick = 120;
    List<WinInfo> _list = new();

    public IReadOnlyList<WinInfo> Windows => _list;
    public IntPtr Foreground { get; private set; }

    public void Refresh(Rect work, double catThickness, Matrix fromDevice)
    {
        _work = work;
        _thick = catThickness;
        _inv = fromDevice;

        var list = new List<WinInfo>();
        uint me = (uint)Environment.ProcessId;

        EnumProc cb = (h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == me) return true;
            if (Cloaked(h)) return true;

            int ex = GetWindowLong(h, -20);
            bool tool = (ex & 0x80) != 0, app = (ex & 0x40000) != 0, noact = (ex & 0x08000000) != 0;
            if ((tool || noact) && !app) return true;

            var cls = new StringBuilder(64);
            GetClassName(h, cls, 64);
            if (SkipClasses.Contains(cls.ToString())) return true;
            if (GetWindowTextLength(h) == 0) return true;
            if (!TryRect(h, out var r)) return true;

            list.Add(new WinInfo { Hwnd = h, R = r, Perchable = IsPerchable(r) });
            return true;
        };
        EnumWindows(cb, IntPtr.Zero);
        GC.KeepAlive(cb);

        _list = list;                       // EnumWindows gives top-most window first
        Foreground = GetForegroundWindow();
    }

    bool IsPerchable(Rect r) =>
        r.Width >= 300 && r.Height >= 160 &&
        r.Top >= _work.Top + _thick + 4 && r.Top <= _work.Bottom - 120 &&
        r.Right > _work.Left + 150 && r.Left < _work.Right - 150 &&
        !(r.Width >= _work.Width - 4 && r.Height >= _work.Height - 4);

    static bool Cloaked(IntPtr h) => DwmGetWindowAttribute(h, 14, out int v, 4) == 0 && v != 0;

    bool TryRect(IntPtr h, out Rect r)
    {
        r = default;
        if (DwmGetWindowAttribute(h, 9, out RECT rc, Marshal.SizeOf<RECT>()) != 0 &&
            !GetWindowRect(h, out rc)) return false;
        var a = _inv.Transform(new Point(rc.Left, rc.Top));
        var b = _inv.Transform(new Point(rc.Right, rc.Bottom));
        r = new Rect(a, b);
        return true;
    }

    // Live rectangle, or null if the window is gone / minimized / hidden.
    public Rect? RectOf(IntPtr h)
    {
        if (!IsWindow(h) || !IsWindowVisible(h) || IsIconic(h) || Cloaked(h)) return null;
        return TryRect(h, out var r) ? r : null;
    }

    // Is the top edge of window h visible (not covered by a window above it) at screen x?
    public bool Exposed(IntPtr h, double x)
    {
        var list = _list;
        int idx = -1;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Hwnd == h) { idx = i; break; }
        if (idx < 0) return false;

        var live = RectOf(h);
        if (live is not Rect r) return false;
        var pt = new Point(x, r.Top + 3);
        for (int j = 0; j < idx; j++)
            if (list[j].R.Contains(pt)) return false;
        return true;
    }
}