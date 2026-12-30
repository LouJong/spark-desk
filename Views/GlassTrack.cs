using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SparkDesk.Services;

namespace SparkDesk.Views;

/// <summary>One continuous selection surface under a row or column of radio buttons.</summary>
public sealed class GlassTrack : Decorator
{
    private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        "Progress", typeof(double), typeof(GlassTrack), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty GlassProperty = DependencyProperty.Register(
        "Glass", typeof(bool), typeof(GlassTrack), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        "ColorBrush", typeof(Brush), typeof(GlassTrack), new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    private Rect _from;
    private Rect _current;
    private RadioButton? _selected;

    public GlassTrack()
    {
        SetResourceReference(GlassProperty,ThemeManager.GlassResourceKey);
        SetResourceReference(ColorProperty,"Brush.Accent");
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(Selected));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_,_) => InvalidateVisual()));
    }

    private void Selected(object sender, RoutedEventArgs args)
    {
        if (args.OriginalSource is not RadioButton button) return;
        _selected = button;
        if (IsVisible && (bool)GetValue(GlassProperty) && _current.Width > 0 && SystemParameters.ClientAreaAnimation)
        {
            _from = _current;
            BeginAnimation(ProgressProperty, new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(520)) { FillBehavior = FillBehavior.Stop });
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!(bool)GetValue(GlassProperty)) return;
        if (_selected?.IsChecked != true)
            _selected = (Child as Panel)?.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true);
        if (_selected == null || _selected.ActualWidth == 0) return;
        var target = new Rect(_selected.TranslatePoint(new Point(), this), _selected.RenderSize);
        var t = (double)GetValue(ProgressProperty);
        _current = t < 1 ? Interpolate(_from, target, t) : target;
        var color = (Brush)GetValue(ColorProperty);
        var radius = Math.Min(25, _current.Height / 2);
        dc.PushOpacity(0.19);
        dc.DrawRoundedRectangle(color, new Pen(color,5), _current,radius,radius);
        dc.Pop();
        dc.PushOpacity(0.88);
        dc.DrawRoundedRectangle(null, new Pen(color,2.1), _current,radius,radius);
        dc.Pop();
    }

    // The leading edge starts first, the trailing edge catches up, then both settle.
    private static Rect Interpolate(Rect start, Rect end, double t)
    {
        static double Spring(double p) => 1 - Math.Exp(-6*p)*(Math.Cos(8*p) + 0.75*Math.Sin(8*p));
        double Edge(double a, double b, bool far)
        {
            var p = (b>a) == far ? t : Math.Max(0,t-0.08)/0.92;
            var step = Spring(p);
            // A long jump across several choices should not overshoot the group.
            return step <= 1 ? a + (b-a)*step : b + Math.Clamp(b-a,-75,75)*(step-1);
        }
        var rect = new Rect(new Point(Edge(start.Left,end.Left,false),Edge(start.Top,end.Top,false)),
                            new Point(Edge(start.Right,end.Right,true),Edge(start.Bottom,end.Bottom,true)));
        double pinch = 3 * Math.Sin(t*Math.PI);
        rect.Inflate(0,-Math.Min(pinch,rect.Height/4));
        return rect;
    }
}
