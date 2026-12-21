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

    public TrayController(CatSettings s, Action applySize, Action exit, Action rescan, Func<string> info)
    {
        var menu = new ContextMenuStrip();

        var pause = new ToolStripMenuItem("Pause cat");
        pause.Click += (_, _) => { s.Paused = !s.Paused; pause.Text = s.Paused ? "Resume cat" : "Pause cat"; };

        var chase = new ToolStripMenuItem("Chase cursor") { Checked = true, CheckOnClick = true };
        chase.CheckedChanged += (_, _) => s.ChaseEnabled = chase.Checked;

        var pet = new ToolStripMenuItem("Petting by hover") { Checked = true, CheckOnClick = true };
        pet.CheckedChanged += (_, _) => s.PettingEnabled = pet.Checked;

        var climb = new ToolStripMenuItem("Roam whole screen (climb)") { Checked = true, CheckOnClick = true };
        climb.CheckedChanged += (_, _) => s.ClimbEnabled = climb.Checked;

        var windows = new ToolStripMenuItem("Perch on windows") { Checked = true, CheckOnClick = true };
        windows.CheckedChanged += (_, _) => s.WindowsEnabled = windows.Checked;

        var follow = new ToolStripMenuItem("Follow active window") { Checked = true, CheckOnClick = true };
        follow.CheckedChanged += (_, _) => s.FollowActive = follow.Checked;

        var taskbar = new ToolStripMenuItem("Walk on taskbar (jump search bar)") { Checked = true, CheckOnClick = true };
        taskbar.CheckedChanged += (_, _) => s.TaskbarMode = taskbar.Checked;

        var probe = new ToolStripMenuItem("Search bar detection info");
        probe.Click += async (_, _) =>
        {
            rescan();
            await Task.Delay(1500);
            MessageBox.Show(info(), "Desktop Cat");
        };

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
            pause, chase, pet, climb, windows, follow, taskbar, probe, new ToolStripSeparator(),
            size, speed, startup, new ToolStripSeparator(), quit
        });

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Desktop Cat",
            Visible = true,
            ContextMenuStrip = menu
        };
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