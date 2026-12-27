using System.Windows;
using System.Windows.Media;

namespace DeskShell.Notch;

internal sealed partial class GlowStrip
{
    internal const double PaddingY = 7;
    double _barWidth;
    (double X, double Width, double Height, double Ear, double Radius) _opening;

    internal void SetContour(double barWidth, double x, double width, double height, double ear, double radius)
    {
        var opening = (x, width, height, ear, radius);
        if (_barWidth == barWidth && _opening == opening) return;
        _barWidth = barWidth;
        _opening = opening;
        InvalidateVisual();
    }

    // Draw only when the contour changes. The five sections share the same animated
    // transform, so opening a panel never restarts the scanner or needs a bitmap mask.
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_barWidth <= 0 || _light.Fill is not { } light) return;
        var (x, width, h, ear, radius) = _opening;
        var length = _barWidth + 2 * h;
        dc.PushTransform(new TranslateTransform(0, PaddingY));
        if (h <= 0)
            Horizontal(0, _barWidth, 0, 0);
        else
        {
            double l = x + ear, r = l + width;
            var e = Math.Min(ear, h / 2);
            var left = new StreamGeometry();
            using (var c = left.Open())
            {
                c.BeginFigure(new Point(x, 0), false, false);
                NotchShape.TraceLeft(c, l, h, e, radius);
            }
            var right = new StreamGeometry();
            using (var c = right.Open())
            {
                c.BeginFigure(new Point(r - radius, h), false, false);
                NotchShape.TraceRight(c, r, h, e, ear, radius);
            }
            Horizontal(0, x, 0, 0);
            // Distance along the edge is X + Y on the descent, X + 2h - Y on
            // the ascent. These agree with the straight runs at all four joins.
            Stroke(left, 1, 0);
            Horizontal(l + radius, r - radius, h, h);
            Stroke(right, -1, 2 * h);
            Horizontal(r + ear, _barWidth, 0, 2 * h);
        }
        dc.Pop();

        void Horizontal(double start, double end, double y, double offset)
        {
            if (end > start) Stroke(new LineGeometry(new Point(start, y), new Point(end, y)), 0, offset);
        }

        void Stroke(Geometry path, double slope, double offset)
        {
            var brush = light;
            if (light is GradientBrush source)
            {
                // Map screen coordinates to a single normalized strip. Keep the ripple
                // on its centreline even on the vertical sections.
                var mapping = new Matrix(1 / length, 0, slope / length, 1 / (100 * length), offset / length, 1);
                mapping.Invert();
                GradientBrush part = source is LinearGradientBrush
                    ? new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0) }
                    : new RadialGradientBrush { Center = new(.5, 1), GradientOrigin = new(.5, 1), RadiusX = .5, RadiusY = 1 };
                part.MappingMode = BrushMappingMode.Absolute;
                part.GradientStops = source.GradientStops;
                part.SpreadMethod = source.SpreadMethod;
                part.Transform = new TransformGroup { Children = { source.RelativeTransform, new MatrixTransform(mapping) } };
                brush = part;
            }
            foreach (var (size, opacity) in Strokes)
            {
                dc.PushOpacity(opacity);
                dc.DrawGeometry(null, new Pen(brush, size) { LineJoin = PenLineJoin.Round }, path);
                dc.Pop();
            }
        }
    }
}
