using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DesktopCat;

public partial class MainWindow : Window
{
    readonly CatSettings _s = new();
    readonly Friendship _friend = new();
    readonly Companion _comp;
    readonly CatBrain _brain;
    readonly WindowWorld _world = new();
    readonly PurrPlayer _purr = new();
    readonly HeartWindow _hearts = new();
    readonly Toys _toys = new();
    readonly Random _rnd = new();
    readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly DispatcherTimer _topTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _probeTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly DispatcherTimer _worldTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly Stopwatch _sw = Stopwatch.StartNew();
    readonly RotateTransform _wig = new();
    readonly ScaleTransform _flip = new(1, 1);
    readonly TranslateTransform _shift = new();
    readonly RotateTransform _rot = new();
    TrayController? _tray;
    Rect? _obstacle;
    Rect _lastBounds = new(0, 0, 1920, 1080);
    string _obstacleInfo = "Not scanned yet.";
    double _last;
    double _toyT = 15;

    public MainWindow()
    {
        InitializeComponent();
        FrameLibrary.Preload();
        _comp = new Companion(_s);
        _brain = new CatBrain(_s, _friend, _comp);
        CatImage.RenderTransform = new TransformGroup { Children = { _wig, _flip, _shift } };
        Root.RenderTransform = _rot;
        ApplySize();

        Loaded += (_, _) =>
        {
            _hearts.Show();
            _toys.Init();

            _tray = new TrayController(_s, ApplySize, () => Application.Current.Shutdown(),
                RefreshObstacle, () => _obstacleInfo, _brain.Feed, _brain.MoodInfo,
                ReleaseButterfly, TossYarn, _friend.Info, _friend.DebugAdd, _comp.TriggerBreak);

            RefreshObstacle();
            _probeTimer.Tick += (_, _) => RefreshObstacle();
            _probeTimer.Start();

            RefreshWorld();
            _worldTimer.Tick += (_, _) => RefreshWorld();
            _worldTimer.Start();

            _timer.Tick += Tick;
            _timer.Start();

            _topTimer.Tick += (_, _) =>
            {
                const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;
                NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle,
                    NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
                NativeMethods.SetWindowPos(new WindowInteropHelper(_hearts).Handle,
                    NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
                NativeMethods.SetWindowPos(_toys.FlyWin.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
                NativeMethods.SetWindowPos(_toys.YarnWin.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
            };
            _topTimer.Start();
        };
        Closed += (_, _) =>
        {
            _friend.Save();
            _comp.Dispose();
            _tray?.Dispose();
            _purr.Dispose();
            _hearts.Close();
            _toys.Dispose();
        };
    }

    void ReleaseButterfly() => _toys.ReleaseButterfly(_lastBounds);

    void TossYarn()
    {
        double x = _lastBounds.Left + _lastBounds.Width * (0.25 + 0.5 * _rnd.NextDouble());
        double v = (_rnd.Next(2) == 0 ? -1 : 1) * (250 + _rnd.NextDouble() * 150);
        _toys.TossYarn(_lastBounds, x, v);
    }

    void ApplySize()
    {
        double side = FrameLibrary.NativeW * _s.Scale;
        Width = side;
        Height = side;
        CatImage.Width = side;
        CatImage.Height = FrameLibrary.NativeH * _s.Scale;
        _wig.CenterX = side * 0.2;
        _wig.CenterY = CatImage.Height * 0.85;
    }

    void RefreshWorld()
    {
        var inv = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice
                  ?? Matrix.Identity;
        _world.Refresh(SystemParameters.WorkArea, FrameLibrary.NativeH * _s.Scale, inv);
    }

    void RefreshObstacle()
    {
        var inv = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice
                  ?? Matrix.Identity;
        Task.Run(() =>
        {
            var found = TaskbarProbe.FindSearchBox();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (found is Rect r)
                {
                    var a = inv.Transform(new Point(r.Left, r.Top));
                    var b = inv.Transform(new Point(r.Right, r.Bottom));
                    var rect = new Rect(a, b);
                    _obstacle = rect;
                    _obstacleInfo = $"Search bar found: x {rect.Left:F0} to {rect.Right:F0}, " +
                                    $"y {rect.Top:F0} to {rect.Bottom:F0}.";
                }
                else
                {
                    _obstacle = null;
                    _obstacleInfo = "Search bar NOT detected. The cat will walk straight across the taskbar.";
                }
            }));
        });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = new WindowInteropHelper(this).Handle;
        int ex = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(h, NativeMethods.GWL_EXSTYLE,
            ex | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED |
            NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
    }

    void AutoSpawnToys(double dt)
    {
        _toyT -= dt;
        if (_toyT > 0) return;
        _toyT = 20;
        if (!_s.ToysEnabled || _s.Paused || _s.StudyMode || (_s.NightMode && _comp.IsNight)) return;

        var m = _brain.Mood;
        bool lively = m == Mood.Playful || m == Mood.Bored || m == Mood.Curious;
        bool playful = m == Mood.Playful || m == Mood.Bored;

        if (!_toys.FlyAlive && lively && _rnd.NextDouble() < 0.35) ReleaseButterfly();
        if (!_toys.YarnAlive && playful && _rnd.NextDouble() < 0.2) TossYarn();
    }

    void Tick(object? sender, EventArgs e)
    {
        double now = _sw.Elapsed.TotalSeconds;
        double dt = Math.Min(0.1, now - _last);
        _last = now;

        var work = SystemParameters.WorkArea;
        double floorY = _s.TaskbarMode ? SystemParameters.PrimaryScreenHeight : work.Bottom;
        var bounds = new Rect(work.Left, work.Top, work.Width, Math.Max(200, floorY - work.Top));
        _lastBounds = bounds;

        NativeMethods.GetCursorPos(out var p);
        var cur = new Point(p.X, p.Y);
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
            cur = src.CompositionTarget.TransformFromDevice.Transform(cur);

        _comp.Update(dt);

        if (!_s.Paused)
        {
            AutoSpawnToys(dt);
            _toys.Update(dt, bounds, _s.Scale);
        }

        Rect? obs = _s.TaskbarMode ? _obstacle : null;
        _brain.Update(dt, cur, bounds, new Rect(Left, Top, Width, Height), obs, _world, _toys);

        if (Math.Abs(Left - _brain.WinLeft) > 0.05) Left = _brain.WinLeft;
        if (Math.Abs(Top - _brain.WinTop) > 0.05) Top = _brain.WinTop;
        if (!ReferenceEquals(CatImage.Source, _brain.CurrentFrame)) CatImage.Source = _brain.CurrentFrame;
        _flip.ScaleX = _brain.FacingRight ? 1 : -1;
        _shift.X = _brain.Lean;
        _rot.Angle = _brain.Angle;
        _wig.Angle = _brain.WiggleDeg;

        _purr.Update(_s.Paused ? 0 : _brain.PurrTarget, _s.SoundEnabled, dt);

        while (_brain.TryTakeHeart()) _hearts.Spawn();
        while (_brain.TryTakeZ()) _hearts.SpawnZ();
        _hearts.SetBubble(_brain.Bubble);

        if (_tray != null)
        {
            var note = _friend.TakeNotice() ?? _comp.TakeNotice();
            if (note != null) _tray.Notify("Desktop Cat", note);
        }

        double side = Width;
        double thick = FrameLibrary.NativeH * _s.Scale;
        double cx = _brain.WinLeft + side / 2;
        var anchor = _brain.Surf == Surface.Floor
            ? new Point(cx + (_brain.FacingRight ? 1 : -1) * side * 0.2, _brain.WinTop + side - thick)
            : new Point(cx, _brain.WinTop + side / 2);
        _hearts.Tick(dt, anchor);
    }
}