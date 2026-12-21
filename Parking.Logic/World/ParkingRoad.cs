using Parking.Contracts;
using Parking.Physics;

namespace Parking.Logic.World;

public sealed class ParkingRoad
{
    private readonly WorldMap[] rows;

    private TimeSpan interval;
    private Settings options = new();
    private readonly ITrafficPhysics? physics;
    private TimeSpan remainder;
    private TrafficRequest? active;
    private TrafficFrame? moving;
    private readonly OncomingTraffic? oncoming;
    private readonly double dividerY;
    public int MovingCount => (active != null ? 1 : 0) + (oncoming?.Current != null ? 1 : 0);
    public string Status { get; private set; } = "Ожидание заявки";
    public bool LastMoveCancelled { get; private set; }
    public bool TrafficMoving => active != null;

    public ParkingRoad(double length, int count, Settings settings, int seed, ITrafficPhysics? physics = null, double roadWidth = 6, double laneWidth = 2.5)
    {
        if (count is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(count));
        this.physics = physics;
        if (!double.IsFinite(roadWidth) || roadWidth <= 0 || !double.IsFinite(laneWidth) || laneWidth < 1.8)
            throw new ArgumentOutOfRangeException(nameof(roadWidth));
        ConfigureTraffic(settings);
        dividerY = roadWidth / 2;
        if (physics is TrafficPhysics && TravelLanes.TwoWay(roadWidth))
            oncoming = new OncomingTraffic(length, roadWidth, seed);
        rows = Enumerable.Range(0, count)
            .Select(i => WorldMap.Generate(length, settings, unchecked(seed + i * 7919), roadWidth + laneWidth*i, laneWidth)).ToArray();
    }

    public void ConfigureTraffic(Settings settings)
    {
        if (settings.IntervalSeconds <= 0 || !(settings.Arrival is >= 0 and <= 1) ||
            !(settings.Departure is >= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(settings));
        options = settings;
        interval = TimeSpan.FromSeconds(settings.IntervalSeconds);
        remainder = TimeSpan.Zero;
    }

    public ParkingRoad(RoadOptions config, ParkedCar[][] cars, int seed, ITrafficPhysics? physics = null)
    {
        if (cars.Length != config.Rows || config.Rows is < 1 or > 2)
            throw new ArgumentException("Количество рядов не соответствует карте.", nameof(cars));
        this.physics = physics;
        ConfigureTraffic(config.Traffic);
        rows = cars.Select((row, i) =>
        {
            var lane = new Area(0, config.Width + config.LaneWidth*i, config.Length, config.LaneWidth);
            return new WorldMap(new Map(config.Length, lane.Y + lane.Height, lane, [], row),
                config.Traffic, unchecked(seed + i * 7919));
        }).ToArray();
    }

    public ParkedCar[][] SnapshotCars() => rows.Select(r => r.Snapshot().Cars).ToArray();

    public Area[] Lanes => rows.Select(r => r.Snapshot().Lane).ToArray();

    // Заданное событие использует тот же физический исполнитель, что и случайный трафик.
    public bool TrySchedule(TrafficRequest request)
    {
        if (active != null || physics == null || request.Row < 1 || request.Row > rows.Length) return false;
        var maps = rows.Select(r => r.Snapshot()).ToArray();
        var row = maps[request.Row - 1];
        var car = request.Car;
        if (request.Arriving)
        {
            var b = car.Bounds;
            if (b.Width <= 0 || b.Height <= 0 || b.X < row.Lane.X || b.Y < row.Lane.Y ||
                b.X + b.Width > row.Lane.X + row.Lane.Width || b.Y + b.Height > row.Lane.Y + row.Lane.Height ||
                row.Cars.Any(c => c.Id == car.Id || c.Bounds.Overlaps(b)) || row.Obstacles.Any(b.Overlaps)) return false;
        }
        else if (!row.Cars.Contains(car)) return false;
        if (options.CheckAccess && request.Row == 2 && !DirectAccess(maps[0], car.Bounds)) return false;
        if (physics is TrafficPhysics traffic) traffic.FarLaneBusy = oncoming?.Current != null;
        if (!physics.TryStart(request, maps)) return false;
        active = request;
        Status = request.Arriving ? "Заданный въезд · в движении" : "Заданный выезд · в движении";
        return true;
    }

    internal static bool DirectAccess(Map front, Area target)
    {
        var corridor = front.Lane with { X = target.X, Width = target.Width };
        return !front.Cars.Select(c => c.Bounds).Concat(front.Obstacles).Any(corridor.Overlaps);
    }

    public void Advance(TimeSpan elapsed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(elapsed.Ticks);
        while (elapsed > TimeSpan.Zero)
        {
            var step = elapsed < interval - remainder ? elapsed : interval - remainder;
            if (active != null) Move(step);
            var driver = (physics as TrafficPhysics)?.DriverBounds?.Invoke();
            oncoming?.Advance(step, driver);
            elapsed -= step;
            remainder += step;
            if (remainder < interval) continue;
            remainder = TimeSpan.Zero;
            if (!options.Dynamic) continue;
            if (active == null) RequestMove();
            // Не запускаем поток навстречу поперечному старту или через уже
            // занятый коридор манёвра на дальней полосе.
            if (oncoming != null && physics is TrafficPhysics { UsesFarLane: false } carPhysics &&
                !(carPhysics.EnteringSpace?.Invoke() is Area corridor && corridor.Y < dividerY))
                oncoming.TryEnter(options.Arrival, driver, options.FilterSize());
        }
    }

    private void RequestMove()
    {
        // Для одновременных событий проверяем выезд по состоянию на начало шага.
        var front = rows[0].Snapshot();
        Status = "Нет новых заявок";
        foreach (var request in rows.SelectMany((row, i) => row.Requests(i + 1, options)).ToArray())
        {
            var action = request.Arriving ? "Въезд" : "Выезд";
            string label = $"{action} · ряд {request.Row}";
            // При въезде учитываем и машины, занявшие первый ряд на этом шаге.
            if (options.CheckAccess && request.Row == 2 && (!DirectAccess(front, request.Car.Bounds) ||
                (request.Arriving && !DirectAccess(rows[0].Snapshot(), request.Car.Bounds))))
            {
                Status = $"{label} · проём перекрыт";
                continue;
            }
            if (physics == null)
            {
                rows[request.Row - 1].Commit(request.Car, request.Arriving);
                Status = label;
                continue;
            }
            if (physics is TrafficPhysics traffic) traffic.FarLaneBusy = oncoming?.Current != null;
            if (!physics.TryStart(request, rows.Select(r => r.Snapshot()).ToArray()))
            {
                Status = $"{label} · манёвр отклонён";
                continue;
            }
            active = request;
            Status = $"{label} · в движении";
            break;
        }
    }

    private void Move(TimeSpan elapsed)
    {
        var request = active!;
        var frame = physics!.Step(elapsed);
        if (!frame.Complete)
        {
            moving = frame;
            return;
        }
        LastMoveCancelled = frame.Cancelled;
        if (frame.Cancelled)
        {
            // До успешного финиша исходная карта не менялась.
            moving = null;
            active = null;
            Status = "Проезд занят · автомобиль вернулся";
            return;
        }
        var map = rows[^1].Snapshot();
        if (request.Arriving ? frame.Bounds != request.Car.Bounds :
            new Area(0, 0, map.Width, map.Height).Overlaps(frame.Bounds))
            throw new InvalidOperationException("Конечная позиция не соответствует манёвру.");
        // Машина, приехавшая справа, сохраняет курс после остановки.
        var parked = request.Arriving && frame.Pose is { HeadingDegrees: 180 } west
            ? request.Car with { Pose = west } : request.Car;
        rows[request.Row - 1].Commit(parked, request.Arriving);
        moving = null;
        active = null;
        Status = "Манёвр завершён";
    }

    public LaneScan[][] Scan(ISensorSystem sensor, SensorPose pose)
    {
        var maps = rows.Select(r => r.Snapshot()).ToArray();
        // Каждому сенсору доступна геометрия обеих полос для будущего расчёта теней.
        var cars = maps.SelectMany((m, i) => m.Cars
            .Where(c => moving == null || active!.Row != i + 1 || active.Car != c)
            .Select(c => c with { Id = $"{i+1}:{c.Id}" })).ToArray();
        if (oncoming?.Current is ParkedCar passing) cars = [.. cars, passing];
        if (moving is TrafficFrame frame)
            cars = [.. cars, new ParkedCar($"{active!.Row}:{active.Car.Id}", frame.Bounds, frame.Pose)];
        return maps.Select(m => sensor.Scan(pose, m with { Height = maps[^1].Height, Cars = cars }).ToArray()).ToArray();
    }
}
