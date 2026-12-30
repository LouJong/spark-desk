using System.Windows;
using System.Windows.Media;
using SparkDesk.Services;
using static SparkDesk.Views.GlassBorder;

namespace SparkDesk.Views;

/// <summary>A small, self-contained scene for the lens. Never samples the desktop or the account UI.</summary>
internal static class LiquidPreview
{
    private sealed record Palette(Brush Sky, Brush Back, Brush Front, Brush Icon, Geometry Glyph);
    private static Brush Silk(uint a, uint b, uint c, uint d) =>
        Fade(new Point(0.14,0), new Point(0.82,1), (0,a), (0.32,b), (0.66,c), (1,d));

    private static readonly Palette[] Palettes =
    {
        new(Silk(0xFFFFDEAE,0xFFFFAF6D,0xFFFF6433,0xFFFFB677),
            Silk(0xFFFFF6BD,0xFFFFAB55,0xFFFF4939,0xFFDB2755),
            Silk(0xFFFFCA8D,0xFFFF7454,0xFFEE3457,0xFFA91C49), Brushes.White,
            Geometry.Parse("M12,2 C12,7 19,9 19,15 A7,7 0 1 1 5,15 Q5,11 8,9 Q7,13 10,12 C13,10 8,8 12,2Z")),
        new(Silk(0xFFF6FCFF,0xFFD5ECFF,0xFF98C8FB,0xFFE3F5FF),
            Silk(0xFFFFFFFF,0xFFEBF9FF,0xFF85B7F8,0xFF699ADF),
            Silk(0xFFF6F9FF,0xFFB8DCFF,0xFFEEF8FF,0xFFB8C6FF), Brushes.MidnightBlue,
            Geometry.Parse("M7,12 A5,5 0 1 1 17,12 A5,5 0 1 1 7,12 M12,1 V3 M12,21 V23 M1,12 H3 M21,12 H23 M4,4 L5.6,5.6 M18.4,18.4 L20,20 M20,4 L18.4,5.6 M5.6,18.4 L4,20")),
        new(Silk(0xFF090F25,0xFF1D2C63,0xFF264EB1,0xFF75A9FF),
            Silk(0xFF78E3FF,0xFF3684F6,0xFF1538A6,0xFF111848),
            Silk(0xFF8782FF,0xFF403DAD,0xFF19173D,0xFF0D0E22), Brushes.White,
            Geometry.Parse("M20.7,15.6 A9.3,9.3 0 1 1 8.4,3.3 A9.3,9.3 0 0 0 20.7,15.6 Z")),
        new(Silk(0xFFF3FBFF,0xFFAFD4FF,0xFF354178,0xFF191E43),
            Silk(0xFFF7F8FF,0xFFABB6FA,0xFF5C57CD,0xFF162560),
            Silk(0xFFC6ECFF,0xFF69CCFB,0xFF234FB0,0xFF061733), Brushes.White,
            Geometry.Parse("M4,4 H20 Q22,4 22,6 V16 Q22,18 20,18 H4 Q2,18 2,16 V6 Q2,4 4,4 Z M12,18 V21 M8,21 H16"))
    };

    public static void Draw(DrawingContext dc, Rect area, ThemeChoice choice, GlassMotion motion, double phase)
    {
        var colors = Palettes[(int)choice];
        double w = area.Width, h = area.Height;
        double a = Math.Sin(phase * 0.8), b = Math.Cos(phase * 1.12);
        var scene = new DrawingGroup();
        using (var painter = scene.Open())
        {
            painter.DrawRectangle(colors.Sky,null,new Rect(0,0,w,h));
            void Fold(Brush brush, double start, double high, double low, double end)
            {
                var curve = new StreamGeometry();
                using (var path = curve.Open())
                {
                    path.BeginFigure(new Point(0,start*h),true,true);
                    path.BezierTo(new Point(w*(0.34+0.13*b),high*h),
                        new Point(w*(0.67+0.15*a),low*h),new Point(w,end*h),true,true);
                    path.LineTo(new Point(w,h+2),true,false);
                    path.LineTo(new Point(0,h+2),true,false);
                }
                painter.DrawGeometry(brush,new Pen(new SolidColorBrush(Color.FromArgb(105,255,255,255)),1.1),curve);
            }
            Fold(colors.Back, 0.21+0.2*a, -0.1+0.43*b, 1.6+0.2*a, 0.12+0.24*b);
            Fold(colors.Front, 0.86+0.24*b, 1.35+0.2*a, -0.45+0.35*b, 0.61+0.35*a);
            painter.DrawRectangle(Light(new Point(0.48+0.39*b,0.76+0.24*a),0.42,0.55,
                Color.FromArgb(75,232,250,255)),null,new Rect(0,0,w,h));
        }

        dc.PushTransform(new TranslateTransform(area.Left,area.Top));
        dc.PushClip(new RectangleGeometry(new Rect(0,0,w,h),17,17));
        dc.DrawDrawing(scene);
        var x = w*(0.5+0.28*motion.X)+3*a;
        var y = h*(0.5+0.12*motion.Y)+1.6*b;
        var center = new Point(x,y);
        double r = 22.5 + 2.5 * motion.Hover + 3.8 * motion.Press;
        double stretch = Math.Clamp(motion.X*motion.X*0.09 + motion.Press*0.065,0,0.2);
        var rx = r*(1+stretch);
        var ry = r*(1-stretch*0.55);
        dc.DrawEllipse(Light(new Point(0.5,0.5),0.5,0.5,Color.FromArgb(120,5,15,50)),
            null,new Point(x,y+6),rx*1.36,ry*1.32);

        // Concentric samples of the same moving scene, with stronger bending at the curved lip.
        for (int i = 0; i < 5; i++)
        {
            var fraction = 1 - i * 0.055;
            var sample = fraction * (0.74 + 0.62 * Math.Exp(-i) - 0.1 * motion.Press);
            var image = new DrawingBrush(scene)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(x-sample*rx, y-sample*ry, 2*sample*rx, 2*sample*ry)
            };
            dc.DrawEllipse(image, null, center,rx*fraction,ry*fraction);
        }
        var shine = new Point(0.22 + 0.18*a - 0.14*motion.X,0.10 - 0.12*motion.Y);
        var surface = Fade(new Point(0.25,0), new Point(0.62,1),
            (0,0x77FFFFFF), (0.27,0x19FFFFFF), (0.66,0x20385290), (1,0x80FFFFFF));
        var outline = Fade(new Point(0.18,0),new Point(0.82,1),
            (0,0xFFFFFFFF),(0.41,0x57FFFFFF),(0.65,0x37D7E5FF),(1,0xFFFFFFFF));
        dc.DrawEllipse(surface,new Pen(outline,1.35),center,rx,ry);
        dc.DrawEllipse(Light(shine,0.43,0.29,Color.FromArgb(140,255,255,255)),null,center,rx,ry);
        dc.PushTransform(new TranslateTransform(x-12,y-12));
        var pen = new Pen(colors.Icon,1.85) { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round, LineJoin=PenLineJoin.Round };
        dc.DrawGeometry(null,pen,colors.Glyph);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }
}
