using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace DesktopCat;

internal static class TaskbarProbe
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string cls, string? title);

    // Returns the search box rectangle in physical screen pixels, or null.
    public static Rect? FindSearchBox()
    {
        try
        {
            var h = FindWindow("Shell_TrayWnd", null);
            if (h == IntPtr.Zero) return null;
            var root = AutomationElement.FromHandle(h);
            var all = root.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);

            Rect best = Rect.Empty;
            double bestArea = 0;
            foreach (AutomationElement el in all)
            {
                string id, name;
                Rect r;
                try
                {
                    id = el.Current.AutomationId ?? "";
                    name = el.Current.Name ?? "";
                    r = el.Current.BoundingRectangle;
                }
                catch { continue; }

                bool match = id.Contains("Search", StringComparison.OrdinalIgnoreCase) ||
                             name.Equals("Search", StringComparison.OrdinalIgnoreCase);
                if (!match || r.IsEmpty || r.Width < 24 || r.Height < 16 || r.Height > 120) continue;

                double area = r.Width * r.Height;
                if (area > bestArea) { best = r; bestArea = area; }
            }
            return bestArea > 0 ? best : null;
        }
        catch { return null; }
    }
}