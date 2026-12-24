using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DesktopCat;

internal sealed class TrayController : IDisposable
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly NotifyIcon _icon;

    public TrayController(CatSettings s, Action applySize, Action exit, Action rescan, Func<string> info,
                          Action feed, Func<string> moodInfo, Action releaseFly, Action tossYarn,
                          Func<string> friendInfo, Action debugXp, Action testBreak)
    {
        var menu = new ContextMenuStrip();

        var pause = new ToolStripMenuItem("Pause cat");
        pause.Click += (_, _) => { s.Paused = !s.Paused; pause.Text = s.Paused ? "Resume cat" : "Pause cat"; };

        var feedItem = new ToolStripMenuItem("Feed her");
        feedItem.Click += (_, _) => feed();

        var flyItem = new ToolStripMenuItem("Release butterfly");
        flyItem.Click += (_, _) => releaseFly();

        var yarnItem = new ToolStripMenuItem("Toss yarn ball");
        yarnItem.Click += (_, _) => tossYarn();

        var moodItem = new ToolStripMenuItem("Show mood");
        moodItem.Click += (_, _) => MessageBox.Show(moodInfo(), "Desktop Cat mood");

        var friendItem = new ToolStripMenuItem("Friendship level");
        friendItem.Click += (_, _) => MessageBox.Show(friendInfo(), "Desktop Cat friendship");

        var debugItem = new ToolStripMenuItem("Test: +50 friendship XP");
        debugItem.Click += (_, _) => debugXp();

        ToolStripMenuItem Toggle(string text, bool on, Action<bool> set)
        {
            var it = new ToolStripMenuItem(text) { Checked = on, CheckOnClick = true };
            it.CheckedChanged += (_, _) => set(it.Checked);
            return it;
        }

        // companion submenu
        var companion = new ToolStripMenuItem("Companion");
        companion.DropDownItems.Add(Toggle("Study mode (quiet sleep)", s.StudyMode, v => s.StudyMode = v));
        companion.DropDownItems.Add(Toggle("Break reminder (45 min)", s.BreakReminder, v => s.BreakReminder = v));
        companion.DropDownItems.Add(Toggle("Night mode (10pm-6am)", s.NightMode, v => s.NightMode = v));
        companion.DropDownItems.Add(Toggle("Battery awareness", s.BatteryAware, v => s.BatteryAware = v));
        companion.DropDownItems.Add(Toggle("Coding companion (sits on VS Code)", s.CodingCompanion, v => s.CodingCompanion = v));
        var testBreakItem = new ToolStripMenuItem("Test: break reminder now");
        testBreakItem.Click += (_, _) => testBreak();
        companion.DropDownItems.Add(testBreakItem);

        var chase = Toggle("Chase cursor", s.ChaseEnabled, v => s.ChaseEnabled = v);
        var pet = Toggle("Petting by hover", s.PettingEnabled, v => s.PettingEnabled = v);
        var sound = Toggle("Sounds (purr)", s.SoundEnabled, v => s.SoundEnabled = v);
        var hearts = Toggle("Floating hearts", s.HeartsEnabled, v => s.HeartsEnabled = v);
        var startle = Toggle("Startle on fast cursor", s.StartleEnabled, v => s.StartleEnabled = v);
        var toys = Toggle("Auto toys (butterflies, yarn)", s.ToysEnabled, v => s.ToysEnabled = v);
        var climb = Toggle("Roam whole screen (climb)", s.ClimbEnabled, v => s.ClimbEnabled = v);
        var windows = Toggle("Perch on windows", s.WindowsEnabled, v => s.WindowsEnabled = v);
        var follow = Toggle("Follow active window", s.FollowActive, v => s.FollowActive = v);
        var taskbar = Toggle("Walk on taskbar (jump search bar)", s.TaskbarMode, v => s.TaskbarMode = v);

        var probe = new ToolStripMenuItem("Search bar detection info");
        probe.Click += async (_, _) =>
        {
            rescan();
            await Task.Delay(1500);
            MessageBox.Show(info(), "Desktop Cat");
        };

        var personality = PersonalityMenu(s);

        var size = Group("Size", new[] { ("Small", 0.5), ("Medium", 0.7), ("Large", 1.0) },
            v => { s.Scale = v; applySize(); }, s.Scale);
        var speed = Group("Animation speed", new[] { ("Slow", 0.6), ("Normal", 1.0), ("Fast", 1.5) },
            v => s.Speed = v, s.Speed);

        var startup = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true, Checked = IsStartup() };
        startup.CheckedChanged += (_, _) => SetStartup(startup.Checked);

        var quit = new ToolStripMenuItem("Exit");
        quit.Click += (_, _) => exit();

        menu.Items.AddRange(new ToolStripItem[]
        {
            pause, companion, feedItem, flyItem, yarnItem, friendItem, moodItem, personality,
            new ToolStripSeparator(),
            pet, sound, hearts, startle, chase, toys, new ToolStripSeparator(),
            climb, windows, follow, taskbar, probe, new ToolStripSeparator(),
            size, speed, startup, debugItem, new ToolStripSeparator(), quit
        });

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Desktop Cat",
            Visible = true,
            ContextMenuStrip = menu
        };
    }

    public void Notify(string title, string text)
    {
        try { _icon.ShowBalloonTip(5000, title, text, ToolTipIcon.Info); } catch { }
    }

    static ToolStripMenuItem PersonalityMenu(CatSettings s)
    {
        var root = new ToolStripMenuItem("Personality");
        foreach (Personality p in Enum.GetValues(typeof(Personality)))
        {
            var it = new ToolStripMenuItem(p.ToString()) { Checked = s.Personality == p };
            it.Click += (_, _) =>
            {
                s.Personality = p;
                foreach (ToolStripMenuItem o in root.DropDownItems) o.Checked = o == it;
            };
            root.DropDownItems.Add(it);
        }
        return root;
    }

    static ToolStripMenuItem Group(string title, (string label, double val)[] opts, Action<double> set, double current)
    {
        var root = new ToolStripMenuItem(title);
        foreach (var (label, val) in opts)
        {
            var it = new ToolStripMenuItem(label) { Checked = Math.Abs(val - current) < 0.001 };
            it.Click += (_, _) =>
            {
                set(val);
                foreach (ToolStripMenuItem o in root.DropDownItems) o.Checked = o == it;
            };
            root.DropDownItems.Add(it);
        }
        return root;
    }

    static bool IsStartup()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue("DesktopCat") != null;
    }

    static void SetStartup(bool on)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (k == null) return;
        if (on) k.SetValue("DesktopCat", $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue("DesktopCat", false);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}