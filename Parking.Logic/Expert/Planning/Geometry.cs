using Parking.Contracts;

namespace Parking.Logic.Expert.Planning;

public readonly record struct PointD(double X, double Y)
{
    public static PointD operator +(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);
    public static PointD operator -(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);
    public static PointD operator *(PointD a, double k) => new(a.X * k, a.Y * k);
}

// Геометрические примитивы для планирования траектории и проверки столкновений.
public static class Geometry
{
    public static double Rad(double degrees) => degrees * Math.PI / 180.0;
    public static double Deg(double radians) => radians * 180.0 / Math.PI;

    public static double NormalizeDegrees(double angle)
    {
        angle %= 360.0;
        if (angle > 180) angle -= 360;
        if (angle <= -180) angle += 360;
        return angle;
    }

    public static double WrapDegrees(double angle)
    {
        angle %= 360.0;
        if (angle < 0) angle += 360;
        return angle;
    }

    public static double Distance(double x1, double y1, double x2, double y2) =>
        Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));

    public static PointD[] Corners(double cx, double cy, double length, double width, double angleDegrees)
    {
        double rad = Rad(angleDegrees);
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double hl = length / 2, hw = width / 2;
        // Порядок углов: передний левый, передний правый, задний правый, задний левый.
        double[] along = [hl, hl, -hl, -hl];
        double[] across = [-hw, hw, hw, -hw];
        var result = new PointD[4];
        for (int i = 0; i < 4; i++)
        {
            result[i] = new PointD(cx + along[i] * cos - across[i] * sin,
                cy + along[i] * sin + across[i] * cos);
        }
        return result;
    }

    public static PointD[] RectCorners(Area a) =>
        [new(a.X, a.Y), new(a.X + a.Width, a.Y), new(a.X + a.Width, a.Y + a.Height), new(a.X, a.Y + a.Height)];

    // Пересечение двух выпуклых многоугольников (теорема о разделяющей оси).
    public static bool PolygonsIntersect(IReadOnlyList<PointD> a, IReadOnlyList<PointD> b)
    {
        if (a.Count < 3 || b.Count < 3) return false;
        return !HasSeparatingAxis(a, b) && !HasSeparatingAxis(b, a);
    }

    private static bool HasSeparatingAxis(IReadOnlyList<PointD> a, IReadOnlyList<PointD> b)
    {
        for (int i = 0; i < a.Count; i++)
        {
            var p1 = a[i];
            var p2 = a[(i + 1) % a.Count];
            double nx = -(p2.Y - p1.Y), ny = p2.X - p1.X;
            double len = Math.Sqrt(nx * nx + ny * ny);
            if (len < 1e-12) continue;
            nx /= len; ny /= len;
            Project(a, nx, ny, out double minA, out double maxA);
            Project(b, nx, ny, out double minB, out double maxB);
            if (maxA < minB - 1e-9 || maxB < minA - 1e-9) return true;
        }
        return false;
    }

    private static void Project(IReadOnlyList<PointD> points, double nx, double ny, out double min, out double max)
    {
        min = double.PositiveInfinity; max = double.NegativeInfinity;
        foreach (var p in points)
        {
            double v = p.X * nx + p.Y * ny;
            if (v < min) min = v;
            if (v > max) max = v;
        }
    }

    public static bool RectContains(Area gap, IReadOnlyList<PointD> points, double tolerance = 1e-6) =>
        points.All(p => p.X >= gap.X - tolerance && p.X <= gap.X + gap.Width + tolerance &&
                        p.Y >= gap.Y - tolerance && p.Y <= gap.Y + gap.Height + tolerance);

    public static Area Bounds(IEnumerable<PointD> points)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var p in points)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
        }
        return new Area(minX, minY, maxX - minX, maxY - minY);
    }

    // Выпуклая оболочка (алгоритм Эндрю) для полигона заметания кузова.
    public static PointD[] ConvexHull(IEnumerable<PointD> points)
    {
        var pts = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (pts.Count <= 2) return pts.ToArray();
        var lower = new List<PointD>();
        foreach (var p in pts)
        {
            while (lower.Count >= 2 && Cross(lower[^2], lower[^1], p) <= 0) lower.RemoveAt(lower.Count - 1);
            lower.Add(p);
        }
        var upper = new List<PointD>();
        for (int i = pts.Count - 1; i >= 0; i--)
        {
            var p = pts[i];
            while (upper.Count >= 2 && Cross(upper[^2], upper[^1], p) <= 0) upper.RemoveAt(upper.Count - 1);
            upper.Add(p);
        }
        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower.ToArray();
    }

    private static double Cross(PointD o, PointD a, PointD b) =>
        (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    public static double DistanceToSegment(PointD p, PointD a, PointD b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double len2 = dx * dx + dy * dy;
        if (len2 < 1e-12) return Distance(p.X, p.Y, a.X, a.Y);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
        return Distance(p.X, p.Y, a.X + t * dx, a.Y + t * dy);
    }
}
