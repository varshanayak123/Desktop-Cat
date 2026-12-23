using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DesktopCat;

public sealed class HeartWindow : Window
{
    sealed class Floater
    {
        public FrameworkElement Shape = null!;
        public double X, Vy, Age, Life, Phase, Sway, Size;
    }

    static readonly Geometry HeartGeo = MakeGeo();
    static readonly Brush Fill = Frozen(new SolidColorBrush(Color.FromRgb(255, 92, 128)));
    static readonly Brush Edge = Frozen(new SolidColorBrush(Color.FromRgb(180, 30, 80)));
    static readonly Brush ZBrush = Frozen(new SolidColorBrush(Color.FromRgb(140, 190, 255)));
    static readonly Brush BubbleFill = Frozen(new SolidColorBrush(Color.FromArgb(240, 255, 255, 255)));
    static readonly Brush BubbleEdge = Frozen(new SolidColorBrush(Color.FromRgb(70, 70, 80)));

    static Geometry MakeGeo()
    {
        var g = Geometry.Parse("M 50,90 C 5,55 0,25 25,10 C 40,2 50,12 50,22 C 50,12 60,2 75,10 C 100,25 95,55 50,90 Z");
        g.Freeze();
        return g;
    }
    static Brush Frozen(Brush b) { b.Freeze(); return b; }

    readonly Canvas _canvas = new() { IsHitTestVisible = false };
    readonly List<Floater> _items = new();
    readonly Random _r = new();
    Canvas? _bubble;
    string? _bubbleGlyph;

    public HeartWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Width = 120;
        Height = 180;
        Left = -2000;
        Top = -2000;
        Content = _canvas;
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

    public void Spawn()
    {
        double size = 12 + _r.NextDouble() * 8;
        var shape = new Path
        {
            Data = HeartGeo,
            Fill = Fill,
            Stroke = Edge,
            StrokeThickness = 2,
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size * 0.9,
            Opacity = 0
        };
        Add(shape, size, (_r.NextDouble() - 0.5) * 36, 55 + _r.NextDouble() * 30,
            1.6 + _r.NextDouble() * 0.6, 4 + _r.NextDouble() * 6);
    }

    public void SpawnZ()
    {
        double size = 12 + _r.NextDouble() * 8;
        var tb = new TextBlock
        {
            Text = _r.Next(2) == 0 ? "z" : "Z",
            FontSize = size,
            FontWeight = FontWeights.Bold,
            Foreground = ZBrush,
            Opacity = 0
        };
        Add(tb, size, (_r.NextDouble() - 0.2) * 20, 22 + _r.NextDouble() * 10, 2.6, 6);
    }

    void Add(FrameworkElement el, double size, double x, double vy, double life, double sway)
    {
        _canvas.Children.Add(el);
        _items.Add(new Floater
        {
            Shape = el, Size = size, X = x, Vy = vy, Life = life,
            Sway = sway, Phase = _r.NextDouble() * 6.28
        });
    }

    // Thought bubble above the cat's head. Pass null to hide it.
    public void SetBubble(string? glyph)
    {
        if (glyph == _bubbleGlyph) return;
        _bubbleGlyph = glyph;
        if (_bubble != null) { _canvas.Children.Remove(_bubble); _bubble = null; }
        if (glyph == null) return;

        var c = new Canvas { Width = 70, Height = 70, IsHitTestVisible = false };

        var t1 = new Ellipse { Width = 8, Height = 8, Fill = BubbleFill, Stroke = BubbleEdge, StrokeThickness = 1.2 };
        Canvas.SetLeft(t1, 16); Canvas.SetTop(t1, 58);
        var t2 = new Ellipse { Width = 5, Height = 5, Fill = BubbleFill, Stroke = BubbleEdge, StrokeThickness = 1.2 };
        Canvas.SetLeft(t2, 10); Canvas.SetTop(t2, 66);
        var bub = new Ellipse { Width = 48, Height = 36, Fill = BubbleFill, Stroke = BubbleEdge, StrokeThickness = 1.5 };
        Canvas.SetLeft(bub, 10); Canvas.SetTop(bub, 18);

        Brush fg = glyph == "?" ? new SolidColorBrush(Color.FromRgb(90, 60, 200))
                 : glyph.StartsWith("\U0001F4A2") ? new SolidColorBrush(Color.FromRgb(220, 30, 30))
                 : new SolidColorBrush(Color.FromRgb(0, 120, 150));
        var tb = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe UI Emoji, Segoe UI"),
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = fg,
            Width = 48,
            TextAlignment = TextAlignment.Center
        };
        Canvas.SetLeft(tb, 10); Canvas.SetTop(tb, 21);

        c.Children.Add(t2); c.Children.Add(t1); c.Children.Add(bub); c.Children.Add(tb);
        Canvas.SetLeft(c, Width / 2 - 14);
        Canvas.SetTop(c, Height - 24 - 125);
        _canvas.Children.Add(c);
        _bubble = c;
    }

    // anchor = screen point just above the cat's head (DIPs)
    public void Tick(double dt, Point anchor)
    {
        Left = anchor.X - Width / 2;
        Top = anchor.Y - Height + 24;

        for (int i = _items.Count - 1; i >= 0; i--)
        {
            var h = _items[i];
            h.Age += dt;
            if (h.Age >= h.Life)
            {
                _canvas.Children.Remove(h.Shape);
                _items.RemoveAt(i);
                continue;
            }
            double t = h.Age / h.Life;
            double x = Width / 2 + h.X + Math.Sin(h.Age * 3 + h.Phase) * h.Sway;
            double y = Height - 24 - h.Vy * h.Age;
            Canvas.SetLeft(h.Shape, x - h.Size / 2);
            Canvas.SetTop(h.Shape, y - h.Size / 2);
            h.Shape.Opacity = t < 0.15 ? t / 0.15 : (t > 0.6 ? (1 - t) / 0.4 : 1);
        }
    }
}