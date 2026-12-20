using Parking.Contracts;

namespace Parking.Physics;

// Круговой датчик. Прямоугольные контуры машин перекрывают лучи.
public sealed class RaySensor : ISensorSystem
{
    public IEnumerable<LaneScan> Scan(SensorPose sensor, Map world)
    {
        var lane = world.Lane;
        if (!double.IsFinite(sensor.Range) || sensor.Range <= 0) yield break;
        double dy = Math.Max(Math.Abs(sensor.Y - lane.Y), Math.Abs(sensor.Y - lane.Y - lane.Height));
        if (dy >= sensor.Range) yield break;
        double dx = Math.Sqrt(sensor.Range * sensor.Range - dy * dy);
        double left = Math.Max(lane.X, sensor.X - dx);
        double right = Math.Min(lane.X + lane.Width, sensor.X + dx);
        if (right <= left) yield break;

        var obstacles = world.Cars.Select(c => c.Bounds).Concat(world.Obstacles).ToArray();
        var edges = new SortedSet<double> { left, right };
        void Add(double x) { if (x > left && x < right) edges.Add(x); }
        foreach (var box in obstacles)
        {
            Add(box.X);
            Add(box.X + box.Width);
            foreach (double x in new[] { box.X, box.X + box.Width })
            foreach (double y in new[] { box.Y, box.Y + box.Height })
            foreach (double line in new[] { lane.Y, lane.Y + lane.Height })
            {
                if (Math.Abs(y - sensor.Y) < 1e-9) continue;
                double scale = (line - sensor.Y) / (y - sensor.Y);
                if (scale >= 1) Add(sensor.X + (x - sensor.X) * scale);
            }
        }
        var xs = edges.ToArray();
        for (int i = 1; i < xs.Length; i++)
        {
            if (xs[i] - xs[i - 1] < 1e-8) continue;
            double x = (xs[i] + xs[i - 1]) / 2;
            var slice = lane with { X = xs[i - 1], Width = xs[i] - xs[i - 1] };
            var blocking = obstacles.Where(b => b.Overlaps(slice)).ToArray();
            if (blocking.Length > 0)
            {
                if (blocking.Any(b => Visible(sensor, x, Math.Clamp(sensor.Y, b.Y, b.Y + b.Height),
                    obstacles, b))) yield return new LaneScan(slice, [slice]);
            }
            else if (Visible(sensor, x, lane.Y, obstacles) &&
                     Visible(sensor, x, lane.Y + lane.Height, obstacles))
                yield return new LaneScan(slice, []);
        }
    }

    public static bool Visible(SensorPose sensor, double x, double y, IEnumerable<Area> obstacles, Area? target = null)
    {
        double dx = x - sensor.X, dy = y - sensor.Y;
        if (dx * dx + dy * dy > sensor.Range * sensor.Range + 1e-8) return false;
        foreach (var box in obstacles)
        {
            if (target == box) continue;
            double start = 0, end = 1 - 1e-7;
            if (Clip(sensor.X, dx, box.X, box.X + box.Width, ref start, ref end) &&
                Clip(sensor.Y, dy, box.Y, box.Y + box.Height, ref start, ref end))
                return false;
        }
        return true;
    }

    public static double? Cast(SensorPose origin, double headingDegrees, IEnumerable<Area> obstacles)
    {
        double radians = headingDegrees * Math.PI / 180;
        double dx = Math.Cos(radians) * origin.Range, dy = Math.Sin(radians) * origin.Range;
        double nearest = 1;
        bool hit = false;
        foreach (var box in obstacles)
        {
            double start = 0, end = nearest;
            if (!Clip(origin.X, dx, box.X, box.X + box.Width, ref start, ref end) ||
                !Clip(origin.Y, dy, box.Y, box.Y + box.Height, ref start, ref end)) continue;
            nearest = start;
            hit = true;
        }
        return hit ? nearest * origin.Range : null;
    }

    // Луч переводится в локальные координаты кузова, поэтому повёрнутая
    // машина не даёт ложного отражения от угла охватывающего прямоугольника.
    public static double? CastBodies(SensorPose origin, double heading, ReadOnlySpan<TrafficPose> bodies)
    {
        double nearest = 1;
        bool hit = false;
        foreach (var b in bodies)
        {
            double a = b.HeadingDegrees * Math.PI / 180;
            double dx = origin.X - b.X, dy = origin.Y - b.Y;
            double x = dx * Math.Cos(a) + dy * Math.Sin(a);
            double y = -dx * Math.Sin(a) + dy * Math.Cos(a);
            double ray = heading * Math.PI / 180 - a;
            double start = 0, end = nearest;
            if (!Clip(x, origin.Range * Math.Cos(ray), -b.Length / 2, b.Length / 2, ref start, ref end) ||
                !Clip(y, origin.Range * Math.Sin(ray), -b.Width / 2, b.Width / 2, ref start, ref end)) continue;
            nearest = start;
            hit = true;
        }
        return hit ? nearest * origin.Range : null;
    }

    private static bool Clip(double origin, double direction, double min, double max, ref double start, ref double end)
    {
        if (Math.Abs(direction) < 1e-10) return origin > min && origin < max;
        double a = (min - origin) / direction, b = (max - origin) / direction;
        start = Math.Max(start, Math.Min(a, b));
        end = Math.Min(end, Math.Max(a, b));
        return start < end - 1e-9;
    }
}
