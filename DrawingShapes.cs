using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;

namespace MyDesk;

internal enum DrawingShape
{
    Line,
    Rectangle,
    Ellipse,
    Triangle,
    Arrow
}

internal static class DrawingShapes
{
    public static Stroke? Create(DrawingShape shape, Point start, Point end, DrawingAttributes pen)
    {
        if ((end - start).Length < 2)
        {
            return null;
        }

        var bounds = new Rect(start, end);
        if (shape is DrawingShape.Rectangle or DrawingShape.Ellipse or DrawingShape.Triangle &&
            (bounds.Width < 2 || bounds.Height < 2))
        {
            return null;
        }

        Point topCenter = new(bounds.Left + bounds.Width / 2, bounds.Top);
        Point[] points = shape switch
        {
            DrawingShape.Line => [start, end],
            DrawingShape.Rectangle => [bounds.TopLeft, bounds.TopRight, bounds.BottomRight, bounds.BottomLeft, bounds.TopLeft],
            DrawingShape.Ellipse => EllipsePoints(bounds),
            DrawingShape.Triangle => [topCenter, bounds.BottomRight, bounds.BottomLeft, topCenter],
            DrawingShape.Arrow => ArrowPoints(start, end, pen.Width),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };

        var outline = pen.Clone();
        outline.FitToCurve = false;
        outline.IgnorePressure = true;
        return new Stroke(new StylusPointCollection(points), outline);
    }

    private static Point[] EllipsePoints(Rect bounds)
    {
        const int segments = 64;
        var points = new Point[segments + 1];
        double radiusX = bounds.Width / 2;
        double radiusY = bounds.Height / 2;
        double centerX = bounds.Left + radiusX;
        double centerY = bounds.Top + radiusY;
        for (int index = 0; index < segments; index++)
        {
            double angle = index * Math.Tau / segments;
            points[index] = new Point(centerX + radiusX * Math.Cos(angle), centerY + radiusY * Math.Sin(angle));
        }

        points[^1] = points[0];
        return points;
    }

    private static Point[] ArrowPoints(Point start, Point end, double strokeWidth)
    {
        Vector direction = end - start;
        double length = direction.Length;
        direction /= length;
        double headLength = Math.Min(length * 0.4, Math.Max(13, 3.6 * strokeWidth));
        var wing = new Vector(-direction.Y, direction.X) * (headLength * 0.5);
        Point basePoint = end - direction * headLength;
        return [start, end, basePoint + wing, end, basePoint - wing];
    }
}
