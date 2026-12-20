using Parking.Contracts;

namespace Parking.Logic.Analysis;

public sealed class MockSensor : ISensorSystem
{
    public IEnumerable<LaneScan> Scan(SensorPose sensor, Map world)
    {
        if (!double.IsFinite(sensor.X) || !double.IsFinite(sensor.Y) ||
            !double.IsFinite(sensor.Range) || sensor.Range < 0)
            throw new ArgumentOutOfRangeException(nameof(sensor));

        // Оставляем только те сечения полосы, которые целиком внутри круга.
        var lane = world.Lane;
        double dy = Math.Max(Math.Abs(sensor.Y - lane.Y), Math.Abs(sensor.Y - lane.Y - lane.Height));
        if (dy >= sensor.Range) yield break;
        double dx = Math.Sqrt(sensor.Range * sensor.Range - dy * dy);
        double left = Math.Max(lane.X, sensor.X - dx);
        double right = Math.Min(lane.X + lane.Width, sensor.X + dx);
        if (right <= left) yield break;

        var observed = lane with { X = left, Width = right - left };
        var blocked = world.Cars.Select(c => c.Bounds).Concat(world.Obstacles)
            .Where(observed.Overlaps)
            .Select(a => new Area(Math.Max(left, a.X), lane.Y,
                Math.Min(right, a.X + a.Width) - Math.Max(left, a.X), lane.Height))
            .ToArray();
        yield return new LaneScan(observed, blocked);
    }
}
