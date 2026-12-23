using System;
using System.IO;
using System.Text;
using System.Windows.Media;

namespace DesktopCat;

public sealed class PurrPlayer : IDisposable
{
    readonly MediaPlayer _p = new();
    double _vol;
    bool _playing, _ok;

    public PurrPlayer()
    {
        try
        {
            string path = Path.Combine(Path.GetTempPath(), "DesktopCat_purr.wav");
            File.WriteAllBytes(path, MakeWav());
            _p.Open(new Uri(path));
            _p.Volume = 0;
            _p.MediaEnded += (_, _) => { _p.Position = TimeSpan.Zero; _p.Play(); };
            _ok = true;
        }
        catch { _ok = false; }
    }

    // target: 0..1 wanted loudness. Fades in quickly, out slowly.
    public void Update(double target, bool enabled, double dt)
    {
        if (!_ok) return;
        double t = enabled ? target : 0;
        double rate = t > _vol ? 2.0 : 1.0;
        if (Math.Abs(t - _vol) <= rate * dt) _vol = t;
        else _vol += Math.Sign(t - _vol) * rate * dt;

        _p.Volume = _vol * 0.5;
        if (_vol > 0.01 && !_playing) { _p.Play(); _playing = true; }
        else if (_vol <= 0.01 && _playing) { _p.Pause(); _playing = false; }
    }

    // 2-second seamless loop: a 25 Hz pulsing rumble with a slow "breathing" swell.
    static byte[] MakeWav()
    {
        const int sr = 22050;
        const int n = sr * 2;
        var rnd = new Random(7);
        var freqs = new double[24];
        var amps = new double[24];
        var ph = new double[24];
        for (int i = 0; i < 24; i++)
        {
            freqs[i] = rnd.Next(60, 320);               // whole Hz => loops without a click
            amps[i] = 0.2 + rnd.NextDouble() * 0.8;
            ph[i] = rnd.NextDouble() * Math.PI * 2;
        }

        var buf = new double[n];
        double peak = 1e-9;
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / sr;
            double tone = 0.6 * Math.Sin(2 * Math.PI * 90 * t) + 0.4 * Math.Sin(2 * Math.PI * 140 * t + 1);
            double noise = 0;
            for (int k = 0; k < 24; k++) noise += amps[k] * Math.Sin(2 * Math.PI * freqs[k] * t + ph[k]);
            noise /= 8;
            double pulse = 0.5 + 0.5 * Math.Sin(2 * Math.PI * 25 * t);
            pulse *= pulse;
            double breath = 0.75 + 0.25 * Math.Sin(2 * Math.PI * 0.5 * t);
            double v = (0.6 * tone + 0.5 * noise) * (0.25 + 0.75 * pulse) * breath;
            buf[i] = v;
            peak = Math.Max(peak, Math.Abs(v));
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + n * 2);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sr);
        bw.Write(sr * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(n * 2);
        for (int i = 0; i < n; i++)
            bw.Write((short)(buf[i] / peak * 0.8 * short.MaxValue));
        bw.Flush();
        return ms.ToArray();
    }

    public void Dispose()
    {
        try { _p.Stop(); _p.Close(); } catch { }
    }
}