using Parking.Contracts;
using System.Text.Json;

namespace Parking.Logic.World;

public record RoadOptions(int Length, double Width, double LaneWidth, int Rows, Settings Traffic, int Seed = 42);

public record Scenario(RoadOptions Road, VehicleSettings Vehicle, bool Vertical, int Seed, ParkedCar[][] Cars)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public ParkingRoad CreateRoad()
    {
        if (Road is not { Length: >= 16 and <= 200, Width: >= 3 and <= 16, LaneWidth: >= 2 and <= 5,
                Rows: 1 or 2, Traffic.IntervalSeconds: >= 1 and <= 300 } ||
            Cars == null || Cars.Length != Road.Rows)
            throw new InvalidDataException("Проверьте размеры дороги, число рядов и интервал.");
        if (Vehicle is not { Size.Length: >= 1 and <= 15, Size.Width: >= .5 and <= 6,
                Size.EndMargin: >= 0 and <= 5, SensorRange: >= 1 and <= 50,
                TurningRadius: >= .1 and <= 100, MaxSpeed: >= .1 and <= 100 } ||
            !Enum.IsDefined(Vehicle.Direction))
            throw new InvalidDataException("Проверьте параметры автомобиля.");
        var body = Vehicle.LocalBounds(new(Road.Length, Vertical));
        double center = body.X + body.Width/2;
        if (body.X < -1e-8 || body.Y < -1e-8 || body.X + body.Width > Road.Length + 1e-8 ||
            body.Y + body.Height > Road.Width + 1e-8 || Math.Abs(center*10 - Math.Round(center*10)) > 1e-7)
            throw new InvalidDataException("Проверьте стартовые координаты и шаг позиции 0,1 м.");
        for (int i = 0; i < Cars.Length; i++)
        {
            double top = Road.Width + i * Road.LaneWidth;
            if (Cars[i] == null || Cars[i].Any(c => c == null || c.Bounds.Y < top ||
                c.Bounds.Y + c.Bounds.Height > top + Road.LaneWidth))
                throw new InvalidDataException($"Машина вне ряда {i+1}.");
        }
        return new ParkingRoad(Road, Cars, Seed);
    }

    public void Save(string path)
    {
        CreateRoad();
        // Сначала полностью записываем новый файл рядом с исходным.
        var destination = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream) JsonSerializer.Serialize(stream, this, Json);
            File.Move(temp, destination, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public static Scenario Load(string path)
    {
        var scenario = JsonSerializer.Deserialize<Scenario>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("Пустой сценарий.");
        scenario.CreateRoad();
        return scenario;
    }

    public static Dictionary<string, Scenario> Examples()
    {
        double[] full = [0, 4.5, 9, 13.5, 18, 22.5, 27, 31.5];
        double[] single = [0, 4.5, 9, 22.5, 27, 31.5];
        Scenario Make(params double[][] positions) => new(
            new(36, 6, 2.5, positions.Length, new Settings(Dynamic: false)),
            new(new(4.5, 1.8, .5), 4.5, 18, Heading.North, 24, 5, 10), true, 42,
            positions.Select((row,i) => row.Select((x,j) =>
                new ParkedCar($"C{j+1}", new Area(x, 6.35 + i*2.5, 4.5, 1.8))).ToArray()).ToArray());
        var dynamicMap = Make(single, [0, 12, 24, 31.5]);
        return new()
        {
            ["Пустая парковка"] = Make([], []),
            ["Все места заняты"] = Make(full, full),
            ["Один промежуток"] = Make(single),
            ["Несколько вариантов"] = Make([0, 12, 24, 31.5], single),
            ["Второй ряд перекрыт"] = Make(full, single),
            ["Частичный доступ"] = Make([0, 4.5, 9, 13.5, 27, 31.5], single),
            ["Свободный второй ряд"] = Make([], [0, 4.5, 27, 31.5]),
            ["Слишком тесно"] = Make([0, 8, 16, 24, 31.5]),
            ["Частая смена машин"] = dynamicMap with
                { Road = dynamicMap.Road with { Traffic = new Settings(.7, .65, .5, 2) } }
        };
    }
}
