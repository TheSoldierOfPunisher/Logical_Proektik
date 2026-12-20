using Parking.Contracts;

namespace Parking.Logic.Analysis;

public static class GapDetector
{
    // Проецируем все препятствия в полосе на продольную ось X.
    public static IEnumerable<Area> Find(KnownMap memory) =>
        memory.Observed.SelectMany(section => Find(section, memory.Blocked));

    // Только для генератора мира и его тестов.
    internal static IEnumerable<Area> Find(Map map) =>
        Find(map.Lane, map.Cars.Select(c => c.Bounds).Concat(map.Obstacles));

    private static IEnumerable<Area> Find(Area lane, IEnumerable<Area> obstacles)
    {
        double cursor = lane.X;
        double end = lane.X + lane.Width;
        var blocked = obstacles
            .Where(lane.Overlaps).OrderBy(a => a.X);

        foreach (var a in blocked)
        {
            if (a.X - cursor > 1e-9)
                yield return new Area(cursor, lane.Y, a.X - cursor, lane.Height);
            cursor = Math.Max(cursor, a.X + a.Width);
        }
        if (end - cursor > 1e-9)
            yield return new Area(cursor, lane.Y, end - cursor, lane.Height);
    }

    public static bool Fits(Area gap, double length, double width, double margin) =>
        gap.Width + 1e-9 >= length + 2 * margin && gap.Height >= width;
}
