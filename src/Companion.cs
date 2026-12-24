using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DesktopCat;

// Watches the PC: idle time, work time, battery, active app, unlock.
public sealed class Companion : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO p);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    const double BreakAfter = 45 * 60;

    static readonly HashSet<string> CodingApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Code", "Code - Insiders", "Cursor", "devenv", "rider64", "idea64", "pycharm64",
        "webstorm64", "clion64", "sublime_text", "notepad++", "WindowsTerminal"
    };

    readonly CatSettings _s;
    readonly ConcurrentQueue<string> _notices = new();
    readonly SessionSwitchEventHandler _switchHandler;

    double _active, _batT;
    volatile bool _breakFlag, _welcomeFlag, _pluggedFlag, _wasIdle;
    bool _wasLow, _crit;
    IntPtr _lastFg, _coding;

    public double IdleSeconds { get; private set; }
    public IntPtr CodingHwnd { get; private set; }
    public bool BatteryLow { get; private set; }
    public int BatteryPercent { get; private set; }
    public bool IsNight
    {
        get { int h = DateTime.Now.Hour; return h >= 22 || h < 6; }
    }

    public Companion(CatSettings s)
    {
        _s = s;
        _switchHandler = (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                _welcomeFlag = true;
                _notices.Enqueue("Welcome back!");
            }
        };
        SystemEvents.SessionSwitch += _switchHandler;
    }

    public bool TakeBreak() { bool v = _breakFlag; _breakFlag = false; return v; }
    public bool TakeWelcome() { bool v = _welcomeFlag; _welcomeFlag = false; return v; }
    public bool TakePluggedIn() { bool v = _pluggedFlag; _pluggedFlag = false; return v; }
    public string? TakeNotice() => _notices.TryDequeue(out var n) ? n : null;

    public void TriggerBreak()
    {
        _breakFlag = true;
        _notices.Enqueue("You've been working for a while. Time for a short break!");
    }

    static double GetIdleSeconds()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref li)) return 0;
        uint idleMs = unchecked((uint)Environment.TickCount - li.dwTime);
        return idleMs / 1000.0;
    }

    public void Update(double dt)
    {
        IdleSeconds = GetIdleSeconds();

        // work-time tracking for the break reminder
        if (IdleSeconds >= 300) _active = 0;
        else if (IdleSeconds < 60) _active += dt;

        if (_s.BreakReminder && !_s.StudyMode && _active >= BreakAfter)
        {
            _active = BreakAfter - 15 * 60;          // remind again in 15 minutes if you keep working
            _breakFlag = true;
            _notices.Enqueue("You've been working for 45 minutes. Time for a short break - stretch and rest your eyes!");
        }

        // coming back after a long idle
        if (IdleSeconds >= 600) _wasIdle = true;
        else if (_wasIdle && IdleSeconds < 5) { _wasIdle = false; _welcomeFlag = true; }

        // which app is active
        var fg = GetForegroundWindow();
        if (fg != _lastFg)
        {
            _lastFg = fg;
            _coding = IsCoding(fg) ? fg : IntPtr.Zero;
        }
        CodingHwnd = _coding;

        _batT -= dt;
        if (_batT <= 0) { _batT = 30; PollBattery(); }
    }

    static bool IsCoding(IntPtr h)
    {
        if (h == IntPtr.Zero) return false;
        try
        {
            GetWindowThreadProcessId(h, out uint pid);
            using var p = Process.GetProcessById((int)pid);
            return CodingApps.Contains(p.ProcessName);
        }
        catch { return false; }
    }

    void PollBattery()
    {
        try
        {
            var ps = SystemInformation.PowerStatus;
            if ((ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0)
            {
                BatteryLow = false;
                return;
            }

            int pct = (int)Math.Round(Math.Min(1f, ps.BatteryLifePercent) * 100);
            bool online = ps.PowerLineStatus == PowerLineStatus.Online;
            BatteryPercent = pct;
            bool low = !online && pct <= 20;

            if (_s.BatteryAware)
            {
                if (low && !_wasLow)
                    _notices.Enqueue($"Battery is at {pct}%. Please plug in the charger soon!");
                if (!online && pct <= 10 && !_crit)
                {
                    _crit = true;
                    _notices.Enqueue($"Battery is critically low ({pct}%)!");
                }
            }
            if (online)
            {
                _crit = false;
                if (_wasLow) _pluggedFlag = true;
            }

            _wasLow = low;
            BatteryLow = low;
        }
        catch { }
    }

    public void Dispose() => SystemEvents.SessionSwitch -= _switchHandler;
}