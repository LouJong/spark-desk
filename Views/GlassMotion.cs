using System.Windows;
using System.Windows.Media;

namespace SparkDesk.Views;

/// <summary>Damped springs in normalized button coordinates. Position and velocity survive retargeting.</summary>
internal sealed class GlassMotion
{
    private struct Spring
    {
        public double Value;
        public double Speed;

        public void Step(double dt, double target, double stiffness, double drag)
        {
            Speed += dt * ((target - Value) * stiffness - Speed * drag);
            Value += dt * Speed;
        }
    }

    private Spring _x, _y, _hover, _press;
    private Point _target;
    private bool _over;
    public double X => _x.Value;
    public double Y => _y.Value;
    public double Press => _press.Value;
    public double Hover => _hover.Value;
    public double Pulse { get; private set; } = 1;
    public Point Origin { get; private set; }
    public bool Active => _over || Hover > 0.01 || Pulse < 1 || Math.Abs(Press) > 0.01;

    public void Aim(double x, double y)
    {
        _over = true;
        _target = new Point(Math.Clamp(2*x-1, -1, 1), Math.Clamp(2*y-1, -1, 1));
    }

    public void Leave() { _over = false; _target = default; }

    public void Reset()
    {
        Leave();
        _x = _y = _hover = _press = default;
        Pulse = 1;
    }

    public void Impulse()
    {
        Origin = new Point(0.5 + 0.5 * _target.X, 0.5 + 0.5 * _target.Y);
        _press.Speed = 13;
        Pulse = 0;
    }

    public void Advance(double seconds, bool pressed)
    {
        Pulse = Math.Min(1, Pulse + seconds / 0.58);
        // Small substeps keep the spring stable when the compositor misses a frame.
        int count = Math.Max(1, (int)Math.Ceiling(seconds * 120));
        var dt = seconds / count;
        for (var i = 0; i < count; i++)
        {
            _x.Step(dt, _target.X, 420, 28);
            _y.Step(dt, _target.Y, 420, 28);
            _hover.Step(dt, _over ? 1 : 0, 310, 25);
            _press.Step(dt, pressed ? 1 : 0, 330, 17);
        }
    }

    public Geometry Shape(double w, double h, double radius)
    {
        var scale = Math.Min(1, h / 50);
        var inflate = (1.25 * Hover + 2.6 * Press) * scale;
        var r = Math.Min(Math.Min(w, h) / 2 - 1, radius + Press * 4);
        var right = w - 1;
        var bottom = h - 1;
        var shape = new StreamGeometry();
        using var path = shape.Open();

        // Move the surface locally near the finger, leaving the opposite side anchored.
        Point Flex(double x, double y)
        {
            double u = 2 * x / w - 1, v = 2 * y / h - 1;
            double dx = (u - X) * 1.35, dy = v - Y;
            var pull = scale * (3.8 + 3 * Press) / (1 + dx*dx + dy*dy);
            var shift = Math.Clamp(_x.Speed * 0.12, -2.3, 2.3);
            return new Point(x + u*inflate + X*pull + shift * scale, y + v*inflate + Y*pull);
        }

        // Four cubic corners and flexible sides, with tangent continuity at the joins.
        const double k = 0.552285;
        void Side(double x, double y, double x2, double y2)
        {
            var a = Flex(x,y);
            var b = Flex(x2,y2);
            var mid = Flex((x+x2)/2,(y+y2)/2);
            var tangent = new Vector((x2-x)/6,(y2-y)/6);
            path.BezierTo(a+tangent,mid-tangent,mid,true,true);
            path.BezierTo(mid+tangent,b-tangent,b,true,true);
        }
        path.BeginFigure(Flex(1+r,1),true,true);
        Side(1+r,1,right-r,1);
        path.BezierTo(Flex(right-r+k*r,1),Flex(right,1+r-k*r),Flex(right,1+r),true,true);
        Side(right,1+r,right,bottom-r);
        path.BezierTo(Flex(right,bottom-r+k*r),Flex(right-r+k*r,bottom),Flex(right-r,bottom),true,true);
        Side(right-r,bottom,1+r,bottom);
        path.BezierTo(Flex(1+r-k*r,bottom),Flex(1,bottom-r+k*r),Flex(1,bottom-r),true,true);
        Side(1,bottom-r,1,1+r);
        path.BezierTo(Flex(1,1+r-k*r),Flex(1+r-k*r,1),Flex(1+r,1),true,true);
        return shape;
    }
}
