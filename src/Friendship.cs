using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace DesktopCat;

// frames from Assets\Extra\cat (yawn etc.)
public static class ExtraCatFrames
{
    static readonly Dictionary<string, BitmapImage[]> Sets = new();

    public static BitmapImage[] Get(string name, int count)
    {
        if (Sets.TryGetValue(name, out var c)) return c;
        var arr = new BitmapImage[count];
        for (int i = 0; i < count; i++)
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.UriSource = new Uri($"pack://application:,,,/Assets/Extra/cat/{name}_{i + 1:00}.png");
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.EndInit();
            b.Freeze();
            arr[i] = b;
        }
        Sets[name] = arr;
        return arr;
    }
}

public sealed class SaveData
{
    public double Xp { get; set; }
    public double PetSeconds { get; set; }
    public double MinutesTogether { get; set; }
    public string? FirstMet { get; set; }
    public string? LastDaily { get; set; }
}

public sealed class Friendship
{
    static readonly double[] Thresholds = { 0, 60, 180, 400, 800, 1500 };
    static readonly string[] Names =
        { "Stranger", "Acquaintance", "Friend", "Good friend", "Best friend", "Soulmate" };
    static readonly string[] Unlocks =
    {
        "Shy: startles easily and rarely follows your cursor.",
        "Follows your cursor and relaxes around you.",
        "Leans into petting harder.",
        "Yawns, then stretches, after waking up.",
        "Catches butterflies more often, stays closer to you, more hearts.",
        "Soulmate: hearts whenever she sits near your cursor."
    };

    static string SavePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopCat", "save.json");

    readonly SaveData _d;
    double _bucket = 60, _saveT, _timeT;
    bool _leveled;
    string? _notice;

    public int Level { get; private set; }
    public double Xp => _d.Xp;

    public Friendship()
    {
        _d = Load();
        Level = LevelFor(_d.Xp);

        string today = DateTime.Now.ToString("yyyy-MM-dd");
        bool firstEver = _d.FirstMet == null;
        if (firstEver) _d.FirstMet = today;

        if (_d.LastDaily != today)
        {
            _d.LastDaily = today;
            Add(10);
            if (_notice == null)
                _notice = firstEver
                    ? "Hello! Move your cursor back and forth over her to pet her."
                    : "Welcome back! +10 friendship.";
        }
    }

    static int LevelFor(double xp)
    {
        int l = 1;
        for (int i = 1; i < Thresholds.Length; i++)
            if (xp >= Thresholds[i]) l = i + 1;
        return l;
    }

    public void Add(double xp)
    {
        if (xp <= 0) return;
        int old = Level;
        _d.Xp += xp;
        Level = LevelFor(_d.Xp);
        if (Level > old)
        {
            _leveled = true;
            _notice = $"Level {Level}: {Names[Level - 1]}! {Unlocks[Level - 1]}";
        }
    }

    // called every frame while she is being petted; slows down if you pet non-stop
    public void PetSecond(double dt)
    {
        _bucket = Math.Min(60, _bucket + 0.08 * dt);
        double full = Math.Min(dt, _bucket);
        _bucket -= full;
        Add(full * 2.0 + (dt - full) * 0.3);
        _d.PetSeconds += dt;
    }

    public void Tick(double dt)
    {
        _timeT += dt;
        if (_timeT >= 300) { _timeT = 0; _d.MinutesTogether += 5; Add(1); }
        _saveT += dt;
        if (_saveT >= 60) { _saveT = 0; Save(); }
    }

    public bool TakeLeveledUp()
    {
        bool v = _leveled;
        _leveled = false;
        return v;
    }

    public string? TakeNotice()
    {
        var n = _notice;
        _notice = null;
        return n;
    }

    public void DebugAdd() => Add(50);

    public string Info()
    {
        string next = Level < Thresholds.Length ? $" / {Thresholds[Level]:F0}" : " (max level)";
        return $"Level {Level} - {Names[Level - 1]}\n" +
               $"XP: {_d.Xp:F0}{next}\n" +
               $"Time petting: {_d.PetSeconds / 60:F0} min\n" +
               $"First met: {_d.FirstMet}\n\n" +
               "Unlocked:\n" +
               string.Join("\n", Unlocks.Take(Level).Select((u, i) => $"  L{i + 1}: {u}"));
    }

    static SaveData Load()
    {
        try
        {
            if (File.Exists(SavePath))
                return JsonSerializer.Deserialize<SaveData>(File.ReadAllText(SavePath)) ?? new SaveData();
        }
        catch { }
        return new SaveData();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SavePath)!);
            string tmp = SavePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_d));
            File.Move(tmp, SavePath, true);
        }
        catch { }
    }
}