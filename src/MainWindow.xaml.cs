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
    readonly CatBrain _brain;
    readonly WindowWorld _world = new();
    readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly DispatcherTimer _topTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _probeTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly DispatcherTimer _worldTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly Stopwatch _sw = Stopwatch.StartNew();
    readonly ScaleTransform _flip = new(1, 1);
    readonly TranslateTransform _shift = new();
    readonly RotateTransform _rot = new();
    TrayController? _tray;
    Rect? _obstacle;
    string _obstacleInfo = "Not scanned yet.";
    double _last;

    public MainWindow()
    {
        InitializeComponent();
        FrameLibrary.Preload();
        _brain = new CatBrain(_s);
        CatImage.RenderTransform = new TransformGroup { Children = { _flip, _shift } };
        Root.RenderTransform = _rot;
        ApplySize();

        Loaded += (_, _) =>
        {
            _tray = new TrayController(_s, ApplySize, () => Application.Current.Shutdown(),
                RefreshObstacle, () => _obstacleInfo);

            RefreshObstacle();
            _probeTimer.Tick += (_, _) => RefreshObstacle();
            _probeTimer.Start();

            RefreshWorld();
            _worldTimer.Tick += (_, _) => RefreshWorld();
            _worldTimer.Start();

            _timer.Tick += Tick;
            _timer.Start();

            _topTimer.Tick += (_, _) => NativeMethods.SetWindowPos(
                new WindowInteropHelper(this).Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            _topTimer.Start();
        };
        Closed += (_, _) => _tray?.Dispose();
    }

    void ApplySize()
    {
        double side = FrameLibrary.NativeW * _s.Scale;
        Width = side;
        Height = side;
        CatImage.Width = side;
        CatImage.Height = FrameLibrary.NativeH * _s.Scale;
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

    void Tick(object? sender, EventArgs e)
    {
        double now = _sw.Elapsed.TotalSeconds;
        double dt = Math.Min(0.1, now - _last);
        _last = now;

        var work = SystemParameters.WorkArea;
        double floorY = _s.TaskbarMode ? SystemParameters.PrimaryScreenHeight : work.Bottom;
        var bounds = new Rect(work.Left, work.Top, work.Width, Math.Max(200, floorY - work.Top));

        NativeMethods.GetCursorPos(out var p);
        var cur = new Point(p.X, p.Y);
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
            cur = src.CompositionTarget.TransformFromDevice.Transform(cur);

        Rect? obs = _s.TaskbarMode ? _obstacle : null;
        _brain.Update(dt, cur, bounds, new Rect(Left, Top, Width, Height), obs, _world);

        if (Math.Abs(Left - _brain.WinLeft) > 0.05) Left = _brain.WinLeft;
        if (Math.Abs(Top - _brain.WinTop) > 0.05) Top = _brain.WinTop;
        if (!ReferenceEquals(CatImage.Source, _brain.CurrentFrame)) CatImage.Source = _brain.CurrentFrame;
        _flip.ScaleX = _brain.FacingRight ? 1 : -1;
        _shift.X = _brain.Lean;
        _rot.Angle = _brain.Angle;
    }
}