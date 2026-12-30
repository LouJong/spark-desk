using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SparkDesk.Services;

namespace SparkDesk.Views;

public enum GlassKind { Standard, Primary, Tile, Navigation }

/// <summary>The hit area and label stay in place while the surface responds to the pointer.</summary>
public sealed class GlassBorder : Border
{
    public static readonly DependencyProperty GlassEnabledProperty =
        DependencyProperty.Register(nameof(GlassEnabled), typeof(bool), typeof(GlassBorder),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, StateChanged));

    public bool GlassEnabled
    {
        get => (bool)GetValue(GlassEnabledProperty);
        set => SetValue(GlassEnabledProperty, value);
    }

    public GlassKind Kind { get; set; }

    public static readonly DependencyProperty PressedProperty =
        DependencyProperty.Register(nameof(Pressed), typeof(bool), typeof(GlassBorder),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, StateChanged));

    public bool Pressed
    {
        get => (bool)GetValue(PressedProperty);
        set => SetValue(PressedProperty, value);
    }

    private static readonly DependencyProperty TintProperty =
        DependencyProperty.Register("Tint", typeof(Brush), typeof(GlassBorder),
            new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly GlassMotion _motion = new();
    private bool _running;
    private long _previous;
    private double _time;
    private Window? _window;

    public GlassBorder()
    {
        SetResourceReference(GlassEnabledProperty, ThemeManager.GlassResourceKey);
        SetResourceReference(TintProperty, "Brush.Accent");
        IsVisibleChanged += (_, _) => UpdateClock();
        IsEnabledChanged += (_, _) => UpdateClock();
        Loaded += (_, _) =>
        {
            // ButtonBase captures the mouse on press. Observe the owning button so a drag
            // keeps pulling the lens even when the pointer is no longer over a child.
            if (TemplatedParent is ButtonBase button)
            {
                button.PreviewMouseMove += TrackPointer;
                button.PreviewMouseDown += TrackPointer;
                button.MouseLeave += LeavePointer;
            }
            _window = Window.GetWindow(this);
            if (_window != null)
            {
                _window.Activated += WindowChanged;
                _window.Deactivated += WindowChanged;
            }
            SystemParameters.StaticPropertyChanged += SystemChanged;
            UpdateClock();
        };
        Unloaded += (_, _) =>
        {
            if (TemplatedParent is ButtonBase button)
            {
                button.PreviewMouseMove -= TrackPointer;
                button.PreviewMouseDown -= TrackPointer;
                button.MouseLeave -= LeavePointer;
            }
            SystemParameters.StaticPropertyChanged -= SystemChanged;
            if (_window != null)
            {
                _window.Activated -= WindowChanged;
                _window.Deactivated -= WindowChanged;
            }
            _window = null;
            Stop();
        };
    }

    private void WindowChanged(object? sender, EventArgs e) => UpdateClock();
    private void SystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) UpdateClock();
    }

    private static void StateChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var frame = (GlassBorder)sender;
        if (args.Property == GlassEnabledProperty) frame.UpdateClock();
        else if (frame.GlassEnabled && (bool)args.NewValue && SystemParameters.ClientAreaAnimation)
            frame._motion.Impulse();
    }

    private void UpdateClock()
    {
        if (!IsLoaded || !IsVisible || !IsEnabled || !GlassEnabled || _window?.IsActive != true ||
            !SystemParameters.ClientAreaAnimation)
        {
            Stop();
            return;
        }
        if (_running) return;
        _running = true;
        _previous = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += RenderFrame;
    }

    private void Stop()
    {
        if (_running) CompositionTarget.Rendering -= RenderFrame;
        _running = false;
        _motion.Reset();
        InvalidateVisual();
    }

    private void TrackPointer(object sender, MouseEventArgs e)
    {
        if (GlassEnabled && ActualWidth > 0 && ActualHeight > 0)
        {
            var p = e.GetPosition(this);
            _motion.Aim(p.X / ActualWidth, p.Y / ActualHeight);
        }
    }

    private void LeavePointer(object sender, MouseEventArgs e) => _motion.Leave();

    private void RenderFrame(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = Stopwatch.GetElapsedTime(_previous, now).TotalSeconds;
        if (dt < (Pressed || _motion.Active ? 0.009 : (Kind == GlassKind.Tile ? 0.032 : 0.065))) return;
        _previous = now;
        Advance(Math.Min(0.08, dt));
    }

    private void Advance(double seconds)
    {
        _time += seconds;
        _motion.Advance(seconds, Pressed);
        InvalidateVisual();
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters parameters)
    {
        if (!GlassEnabled) return base.HitTestCore(parameters);
        return new Rect(RenderSize).Contains(parameters.HitPoint)
            ? new PointHitTestResult(this, parameters.HitPoint) : null;
    }

    private static readonly Brush Frost = Fade(new Point(0, 0), new Point(0, 1),
        (0, 0x36FFFFFF), (0.18, 0x16FFFFFF), (0.56, 0x04AAE4FF), (0.84, 0x0F304777), (1, 0x33FFFFFF));
    private static readonly Brush Rim = Fade(new Point(0.1, 0), new Point(0.9, 1),
        (0, 0xFFFFFFFF), (0.35, 0x42FFFFFF), (0.63, 0x249ABEDD), (1, 0xDFFFFFFF));
    private static readonly Brush Shadow = new SolidColorBrush(Color.FromRgb(18, 40, 76));

    protected override void OnRender(DrawingContext dc)
    {
        if (!GlassEnabled || !IsEnabled || ActualWidth < 12 || ActualHeight < 12)
        {
            base.OnRender(dc);
            return;
        }

        double w = ActualWidth, h = ActualHeight;
        bool tile = Kind == GlassKind.Tile, primary = Kind == GlassKind.Primary;
        bool selected = TemplatedParent is ToggleButton { IsChecked: true };
        var accent = (SolidColorBrush)GetValue(TintProperty);
        var motion = _motion;
        var phase = _time * 1.22 + (tile && TemplatedParent is RadioButton { Tag: ThemeChoice mode }
            ? (int)mode : w / 85);
        var main = motion.Shape(w, h, tile ? 23 : h * 0.5);
        var response = Math.Max(0, motion.Hover + motion.Press);
        var x = 0.5 + 0.38 * Math.Sin(phase) * (1 - motion.Hover) + motion.X * 0.47;
        var y = 0.5 + 0.44 * Math.Cos(phase * 0.83) * (1 - motion.Hover) + motion.Y * 0.48;
        var source = new Point(x, y);

        void Layer(Brush brush, double opacity, double thickness = 0)
        {
            dc.PushOpacity(Math.Clamp(opacity, 0, 1));
            dc.DrawGeometry(thickness == 0 ? brush : null, thickness == 0 ? null : new Pen(brush, thickness), main);
            dc.Pop();
        }

        dc.PushTransform(new TranslateTransform(0, 1.5 + 2 * response));
        Layer(Shadow, 0.045 + 0.018 * response, 2.5);
        dc.Pop();
        Layer(Background ?? Brushes.Transparent, primary ? 0.98 : 0.34);
        Layer(accent, primary ? 0.14 : (selected ? 0.1 : 0.03) + response * 0.07);
        Layer(Frost, primary ? 0.45 : 0.78);

        // Two moving foci carry light across the body and along opposite sides of the rim.
        var glow = Light(source, 0.55, 0.94, Colors.White);
        var reflection = Light(new Point(1 - x, 1 - y), 0.55, 0.82, accent.Color);
        Layer(reflection, (primary ? 0.1 : 0.16) + 0.13 * response);
        Layer(glow, (primary ? 0.08 : 0.12) + 0.09 * response);
        if (!tile)
        {
            // A moving band of refracted light hugs the lower edge, bending towards the press.
            var band = new StreamGeometry();
            double crest = 0.5 + 0.34 * Math.Sin(phase * 1.4) + 0.11 * motion.X;
            using (var path = band.Open())
            {
                path.BeginFigure(new Point(0, h * 0.83), true, true);
                path.BezierTo(new Point(w * 0.32, h * (1.26 - crest)),
                    new Point(w * 0.66, h * (0.1 + crest)), new Point(w, h * 0.68), true, true);
                path.LineTo(new Point(w, h + 10), true, false);
                path.LineTo(new Point(0, h + 10), true, false);
            }
            dc.PushClip(main);
            dc.PushOpacity(0.10 + 0.11 * response);
            dc.DrawGeometry(primary ? Brushes.White : accent, new Pen(Brushes.White, 1.5), band);
            dc.Pop();
            dc.Pop();
        }
        Layer(Shadow, 0.16, 1.4);
        Layer(reflection, 0.42, 3.2);
        Layer(Rim, 0.86, 1.35);
        Layer(glow, 0.97, 2.6);
        if (motion.Pulse < 1)
        {
            var r = 0.07 + motion.Pulse * 1.25;
            var wave = Light(motion.Origin, r, w * r / h, Colors.White);
            wave.GradientStops.Insert(1, new GradientStop(Color.FromArgb(160,255,255,255),0.76));
            Layer(wave, 0.45 * (1 - motion.Pulse));
        }
        if (tile && TemplatedParent is RadioButton { Tag: ThemeChoice choice })
        {
            var rect = new Rect(6 + motion.X * 2, 6 + motion.Y * 2, w - 12, h - 45);
            if (rect.Width > 0 && rect.Height > 0) LiquidPreview.Draw(dc, rect, choice, motion, phase);
        }
        if (Kind is not (GlassKind.Tile or GlassKind.Navigation) && selected)
            Layer(accent, 0.7, 1.4);
    }

    internal static RadialGradientBrush Light(Point center, double rx, double ry, Color color) =>
        new(color, Color.FromArgb(0, color.R, color.G, color.B))
        {
            Center = center, GradientOrigin = center, RadiusX = rx, RadiusY = ry
        };

    internal static Brush Fade(Point start, Point end, params (double Offset, uint Argb)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach (var (offset, argb) in stops)
        {
            var color = Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
            brush.GradientStops.Add(new GradientStop(color, offset));
        }
        brush.Freeze();
        return brush;
    }
}
