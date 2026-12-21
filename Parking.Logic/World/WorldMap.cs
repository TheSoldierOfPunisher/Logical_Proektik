using Parking.Logic.Analysis;
using Parking.Contracts;
using System.Text.Json;

namespace Parking.Logic.World;

public record Settings(double InitialOccupancy = .7, double Arrival = .1,
    double Departure = .05, int IntervalSeconds = 5, bool Dynamic = true, bool CheckAccess = true,
    int? VehicleModel = null)
{
    public static readonly (double L, double W)[] VehicleSizes = [(1.8, .7), (2.2, .8), (3.7, 1.7), (4.6, 1.8), (4.8, 1.8), (4.4, 1.9), (4.5, 1.85), (4.9, 2), (5, 2), (5.4, 2), (5.5, 2.1), (6.5, 2.3), (6.8, 2.3)];

    internal VehicleSize? FilterSize()
    {
        if (VehicleModel is not int model) return null;
        if ((uint)model >= VehicleSizes.Length) throw new ArgumentOutOfRangeException(nameof(VehicleModel));
        var (length, width) = VehicleSizes[model];
        return new VehicleSize(length, width, .3);
    }
}

public sealed class WorldMap
{
    private Map map;
    private long nextId;
    private readonly Settings settings;
    private readonly Random random;


    public WorldMap(Map source, Settings settings, int seed)
    {
        foreach (var p in new[] { settings.InitialOccupancy, settings.Arrival, settings.Departure })
            if (!double.IsFinite(p) || p < 0 || p > 1)
                throw new ArgumentOutOfRangeException(nameof(settings));
        if (settings.IntervalSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(settings));

        settings.FilterSize();
        Validate(source);
        map = source with { Obstacles = [.. source.Obstacles], Cars = [.. source.Cars] };
        this.settings = settings;
        random = new Random(seed);
    }

    private static void Validate(Map m)
    {
        if (m is null || m.Cars is null || m.Obstacles is null ||
            !double.IsFinite(m.Width) || !double.IsFinite(m.Height) ||
            m.Width <= 0 || m.Height <= 0)
            throw new InvalidDataException("Некорректная карта.");

        var ids = new HashSet<string>();
        foreach (var s in m.Cars)
            if (s is null || string.IsNullOrWhiteSpace(s.Id) || !ids.Add(s.Id) || !m.Lane.Overlaps(s.Bounds))
                throw new InvalidDataException("Проверьте идентификатор и положение машины.");

        var lane = m.Lane;
        if (!(lane.X >= 0 && lane.Y >= 0 && lane.Width > 0 && lane.Height > 0 &&
              lane.X + lane.Width <= m.Width && lane.Y + lane.Height <= m.Height))
            throw new InvalidDataException("Проверьте границы парковочной полосы.");

        var seen = new List<Area>();
        foreach (var a in m.Obstacles.Concat(m.Cars.Select(s => s.Bounds)))
        {
            if (!(a.X >= 0 && a.Y >= 0 && a.Width > 0 && a.Height > 0 &&
                  a.X + a.Width <= m.Width && a.Y + a.Height <= m.Height)
                || seen.Any(a.Overlaps))
                throw new InvalidDataException($"Недопустимые границы или пересечение: {a}");
            seen.Add(a);
        }
    }

    public Map Snapshot() => map with { Obstacles = [.. map.Obstacles], Cars = [.. map.Cars] };

    public static WorldMap Load(string path, Settings settings, int seed) =>
        new(JsonSerializer.Deserialize<Map>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Пустая карта."), settings, seed);

    public void Save(string path) => File.WriteAllText(path,
        JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));

    public static WorldMap Generate(double length, Settings settings, int seed, double offset = 6, double laneWidth = 2.5)
    {
        var world = new WorldMap(new Map(length, offset + laneWidth, new Area(0, offset, length, laneWidth), [], []), settings, seed);
        double minimum = (settings.FilterSize()?.Length ?? 3.8) + .6;
        // Плотность определяет число попыток, координаты не привязаны к сетке.
        for (int i = 0; i < Math.Floor(length / 6); i++)
        {
            if (world.random.NextDouble() >= settings.InitialOccupancy) continue;
            var gaps = GapDetector.Find(world.map).Where(g => g.Width >= minimum - 1e-9).ToArray();
            if (gaps.Length == 0) break;
            if (world.Propose(gaps[world.random.Next(gaps.Length)]) is { } car)
                world.Commit(car, true);
        }
        return world;
    }

    private ParkedCar? Propose(Area gap, Settings? incoming = null)
    {
        const double margin = .3;
        // Начальную расстановку по seed сохраняем. Для въезда выбираем
        // транспорт с собственными габаритами, без растяжения под остаток места.
        double length, width;
        if ((incoming ?? settings).FilterSize() is { } size)
        {
            (length, width) = (size.Length, size.Width);
            if (!GapDetector.Fits(gap, length, width, margin)) return null;
        }
        else if (incoming != null)
        {
            (length, width) = random.Next(12) switch
            {
                0 => (1.8, .7), 1 => (2.2, .8), 2 => (6.5, 2.3),
                3 => (5.5, 2.1), 4 => (5.4, 2), 5 => (4.9, 2),
                6 => (3.7, 1.7), 7 => (4.8, 1.8), _ => (4.6, 1.8)
            };
            if (!GapDetector.Fits(gap, length, width, margin)) return null;
        }
        else
        {
            if (!GapDetector.Fits(gap, 3.8, 1.8, margin)) return null;
            length = 3.8 + random.NextDouble() * Math.Max(0, Math.Min(1.4, gap.Width - 4.4));
            width = 1.8;
        }
        double x = gap.X + margin + random.NextDouble() * (gap.Width - length - 2 * margin);
        var bounds = new Area(x, gap.Y + (gap.Height - width) / 2, length, width);
        string id;
        do { id = $"C{++nextId}"; } while (map.Cars.Any(c => c.Id == id));
        return new ParkedCar(id, bounds);
    }

    internal void Commit(ParkedCar car, bool arriving)
    {
        var next = map with { Cars = arriving ? [.. map.Cars, car] : map.Cars.Where(c => c != car).ToArray() };
        Validate(next);
        map = next;
    }

    internal List<TrafficRequest> Requests(int row, Settings? current = null)
    {
        var rates = current ?? settings;
        var requests = new List<TrafficRequest>();
        foreach (var car in map.Cars)
            if (random.NextDouble() < rates.Departure)
                requests.Add(new(row, car, false));
        foreach (var gap in GapDetector.Find(map))
            if (random.NextDouble() < rates.Arrival && Propose(gap, rates) is { } car)
                requests.Add(new(row, car, true));
        return requests;
    }
}
