using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopCat;

public static class PropLibrary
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
            b.UriSource = new Uri($"pack://application:,,,/Assets/Extra/props/{name}_{i + 1:00}.png");
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.EndInit();
            b.Freeze();
            arr[i] = b;
        }
        Sets[name] = arr;
        return arr;
    }
}

// small transparent, click-through, always-on-top window that shows one sprite
public sealed class SpriteWindow : Window
{
    readonly Image _img = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    bool _visible = true;

    public SpriteWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Left = -3000;
        Top = -3000;
        Width = 60;
        Height = 60;
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);
        Content = _img;
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = Handle;
        int ex = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(h, NativeMethods.GWL_EXSTYLE,
            ex | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED |
            NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
    }

    public void SetSize(double w, double h)
    {
        if (Math.Abs(Width - w) > 0.1) Width = w;
        if (Math.Abs(Height - h) > 0.1) Height = h;
    }

    public void SetFrame(BitmapSource s)
    {
        if (!ReferenceEquals(_img.Source, s)) _img.Source = s;
    }

    public void MoveTo(double l, double t)
    {
        if (Math.Abs(Left - l) > 0.05) Left = l;
        if (Math.Abs(Top - t) > 0.05) Top = t;
    }

    public void SetVisible(bool v)
    {
        if (v == _visible) return;
        _visible = v;
        Visibility = v ? Visibility.Visible : Visibility.Hidden;
    }
}

public sealed class Toys : IDisposable
{
    const double FlyW = 56, FlyH = 48, YarnW = 72, YarnH = 56;

    readonly Random _r = new();
    readonly BitmapImage[] _flyFrames = PropLibrary.Get("butterfly", 4);
    readonly BitmapImage[] _yarnFrames = PropLibrary.Get("yarn", 4);
    readonly int[] _pingPong = { 0, 1, 2, 3, 2, 1 };

    public readonly SpriteWindow FlyWin = new();
    public readonly SpriteWindow YarnWin = new();

    Rect _b = new(0, 0, 1920, 1080);

    // butterfly
    public bool FlyAlive { get; private set; }
    public Point FlyPos { get; private set; }
    Vector _fv;
    Point _ftarget;
    double _ft, _flife, _fflee, _fphase;

    // yarn ball
    public bool YarnAlive { get; private set; }
    public double YarnX { get; private set; }
    double _yv, _ydist, _ylife;

    public void Init()
    {
        FlyWin.Show();
        YarnWin.Show();
        FlyWin.SetVisible(false);
        YarnWin.SetVisible(false);
    }

    public void ReleaseButterfly(Rect b)
    {
        _b = b;
        bool left = _r.Next(2) == 0;
        FlyPos = new Point(left ? b.Left - 30 : b.Right + 30,
                           Rnd(b.Top + b.Height * 0.35, b.Bottom - 120));
        _fv = new Vector(left ? 60 : -60, 0);
        _flife = Rnd(30, 50);
        _ft = 0;
        FlyAlive = true;
    }

    public void TossYarn(Rect b, double x, double vx)
    {
        _b = b;
        YarnX = Math.Clamp(x, b.Left + 60, b.Right - 60);
        _yv = vx;
        _ylife = 120;
        YarnAlive = true;
    }

    public void Scare()
    {
        if (!FlyAlive) return;
        _fflee = 1.4;
        double sign = _r.Next(2) == 0 ? -1 : 1;
        _ftarget = new Point(
            Math.Clamp(FlyPos.X + sign * Rnd(250, 400), _b.Left + 40, _b.Right - 40),
            Math.Max(_b.Top + 60, FlyPos.Y - Rnd(150, 260)));
        _ft = 1.4;
    }

    public void Catch() => FlyAlive = false;

    public void Bat(double vx)
    {
        if (!YarnAlive) return;
        _yv = vx;
        _ylife = 120;
    }

    double Rnd(double a, double c) => a + _r.NextDouble() * (c - a);

    public void Update(double dt, Rect b, double scale)
    {
        _b = b;
        UpdateFly(dt, scale);
        UpdateYarn(dt, scale);
    }

    void UpdateFly(double dt, double scale)
    {
        if (FlyAlive)
        {
            _fphase += dt;
            _flife -= dt;
            _ft -= dt;
            _fflee = Math.Max(0, _fflee - dt);

            if (_flife <= 0)
            {
                _ftarget = new Point(FlyPos.X, _b.Top - 140);
                _ft = 99;
            }
            else if (_ft <= 0 || (_ftarget - FlyPos).Length < 30)
            {
                _ft = Rnd(1.2, 2.6);
                _ftarget = new Point(Rnd(_b.Left + 40, _b.Right - 40),
                                     Rnd(_b.Top + _b.Height * 0.3, _b.Bottom - 100));
            }

            double speed = _fflee > 0 ? 300 : 85 + 35 * Math.Sin(_fphase * 1.7);
            var d = _ftarget - FlyPos;
            if (d.Length > 1) d.Normalize();
            var desired = d * speed;
            _fv += (desired - _fv) * Math.Min(1, dt * (_fflee > 0 ? 6 : 2.2));
            FlyPos += _fv * dt;

            if (_flife <= 0 && FlyPos.Y < _b.Top - 60) FlyAlive = false;
        }

        FlyWin.SetVisible(FlyAlive);
        if (!FlyAlive) return;

        double w = FlyW * scale, h = FlyH * scale;
        FlyWin.SetSize(w, h);
        FlyWin.SetFrame(_flyFrames[_pingPong[(int)(_fphase * 10) % 6]]);
        FlyWin.MoveTo(FlyPos.X - w / 2, FlyPos.Y - h / 2 + Math.Sin(_fphase * 6) * 5);
    }

    void UpdateYarn(double dt, double scale)
    {
        if (YarnAlive)
        {
            _ylife -= dt;
            if (_ylife <= 0) YarnAlive = false;
            else
            {
                YarnX += _yv * dt;
                _ydist += _yv * dt;
                double fr = Math.Min(Math.Abs(_yv), 140 * dt);       // rolling friction
                _yv -= Math.Sign(_yv) * fr;

                double half = 13 * 2 * scale;                         // ball radius on screen
                if (YarnX < _b.Left + half) { YarnX = _b.Left + half; _yv = Math.Abs(_yv) * 0.6; }
                if (YarnX > _b.Right - half) { YarnX = _b.Right - half; _yv = -Math.Abs(_yv) * 0.6; }
            }
        }

        YarnWin.SetVisible(YarnAlive);
        if (!YarnAlive) return;

        double w = YarnW * scale, h = YarnH * scale;
        YarnWin.SetSize(w, h);
        int idx = ((int)Math.Floor(_ydist / (14 * scale / 0.7)) % 4 + 4) % 4;
        YarnWin.SetFrame(_yarnFrames[idx]);
        // the ball sits at the left of its image; its bottom is 50 of 56 px down
        YarnWin.MoveTo(YarnX - 26 * scale, _b.Bottom - 50 * scale + 1);
    }

    public void Dispose()
    {
        FlyWin.Close();
        YarnWin.Close();
    }
}