using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;

namespace DesktopCat;

public static class FrameLibrary
{
    public const double NativeW = 211, NativeH = 158;

    static readonly Dictionary<string, int> Counts = new()
    {
        ["walk"] = 7, ["run"] = 7, ["idle"] = 5, ["sit"] = 4, ["sleep"] = 4,
        ["stretch"] = 5, ["jump"] = 6, ["play"] = 6, ["sitlook"] = 4
    };
    static readonly Dictionary<string, BitmapImage[]> Sets = new();

    public static void Preload()
    {
        foreach (var k in Counts.Keys) Get(k);
    }

    public static BitmapImage[] Get(string name)
    {
        if (Sets.TryGetValue(name, out var cached)) return cached;
        int n = Counts[name];
        var arr = new BitmapImage[n];
        for (int i = 0; i < n; i++)
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.UriSource = new Uri($"pack://application:,,,/Assets/Frames/{name}_{i + 1:00}.png");
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.EndInit();
            b.Freeze();
            arr[i] = b;
        }
        Sets[name] = arr;
        return arr;
    }
}