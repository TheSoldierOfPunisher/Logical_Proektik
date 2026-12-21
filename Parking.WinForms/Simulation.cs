using Parking.Logic.Analysis;

namespace Parking.WinForms;

internal record Body(string Id, int Model, int Tint, double X, double Y, double Length, double Width,
    double Angle = 0, bool Barrier = false, double Wheels = 0, bool Brake = false,
    bool Reverse = false, int Signal = 0)
{
    public PointF Center => new((float)X, (float)Y);
    // Only the axis-aligned editor exports Area. Live bodies use continuous angles.
    public Area Box
    {
        get
        {
            if (Angle % 90 != 0)
                return new TrafficPose(X, Y, Length, Width, Angle).Bounds;
            var sideways = Angle % 180 != 0;
            double w = sideways ? Width : Length, h = sideways ? Length : Width;
            return new(X - w / 2, Y - h / 2, w, h);
        }
    }
    public Body Blend(Body next, double t) => next with
    {
        X = X + (next.X - X) * t,
        Y = Y + (next.Y - Y) * t,
        Angle = Angle + Math.IEEERemainder(next.Angle - Angle, 360) * t,
        Wheels = Wheels + (next.Wheels - Wheels) * t
    };
}
internal enum Reading { Clear, Safe, Near, Danger }
internal record Sensor(string Id, PointF Origin, PointF Limit, PointF[] Field, PointF? Hit, double? Metres, Reading State);
internal record Route(PointF[] Points, bool Planned, bool Reverse, bool Unsafe, PointF[] Envelope);
internal record Decision(string Goal, Area? Target, string Reason, string[] Facts, string[] Rules,
    string Inference, string Manoeuvre, string Commands, string Stop, string Replan, string Change,
    string Result, Dictionary<string, double> Membership, string[]? Candidates = null);
internal record Frame(Body Driver, Body[] Others, RoadReport Report, Sensor[] Sensors, Route[] Paths,
    PointF[][] Hulls, Body? Finish = null, Decision? Expert = null, double? Speed = null,
    double? Steering = null, double? Acceleration = null, double? Distance = null, double? Closest = null,
    int? Moving = null, string? Phase = null, string? Direction = null, string? Event = null, Area[]? Observed = null,
    bool Completed = false, TimeSpan? AdvancedTime = null);
internal record Scenario(RoadOptions Road, VehicleSettings Start, int Model, int Tint, Body[]? Objects = null,
    bool DynamicObjects = false, bool Vertical = false, ScenarioEvent Script = ScenarioEvent.None)
{
    public static Scenario Default => new(new(36, 6, 2.5, 2, new()), new(new(4.6, 1.8, .5), 10, TravelLanes.Center(6, false), Heading.East, 14, 5, 10), 3, 0x1675ed);
    public static Scenario FromLogic(Parking.Logic.World.Scenario source)
    {
        source.CreateRoad();
        var start = source.Vertical ? source.Vehicle.Rotate(new(source.Road.Length, true)) : source.Vehicle;
        var objects = source.Cars.SelectMany((row, i) => row.Select(car => Fleet.FromMap(
            car with { Id = $"{i + 1}:{car.Id}" }))).ToArray();
        return new(source.Road with { Seed = source.Seed }, start, 3, 0x1675ed, objects,
            DynamicObjects: true, Vertical: source.Vertical);
    }
    public Body Driver => new("Я", Model, Tint, Start.X, Start.Y, Start.Size.Length, Start.Size.Width, 90 * ((int)Start.Direction - 1));
    public Area Lane(int index) => new(0, Road.Width + Road.LaneWidth * index, Road.Length, Road.LaneWidth);
    public double Across => Road.Width + Road.Rows * Road.LaneWidth;

    public Scenario Reshuffle() => InTravelLane() with
    {
        Road = Road with { Seed = Random.Shared.Next() },
        Objects = null, Script = ScenarioEvent.None
    };

    public Scenario InTravelLane(bool recenter = false)
    {
        if (Start.Direction is Heading.North or Heading.South) return this;
        bool west = Start.Direction == Heading.West;
        double middle = Road.Width / 2;
        double half = Start.Size.Width / 2;
        bool inside = TravelLanes.TwoWay(Road.Width) &&
            (west ? Start.Y + half <= middle : Start.Y - half >= middle);
        if (!recenter && (inside || Start.Y == TravelLanes.Center(Road.Width, west))) return this;
        return this with { Start = Start with { Y = TravelLanes.Center(Road.Width, west) } };
    }

    // Сохраняем размеры улицы, если кузов помещается. При поперечном
    // старте оставляем место для перекладки руля в несколько приёмов.
    public Scenario FitVehicle()
    {
        var size = Start.Size;
        bool across = Start.Direction is Heading.North or Heading.South;
        double diagonal = Math.Sqrt(size.Length * size.Length + size.Width * size.Width);
        double required = across ? diagonal + 1 : size.Width + .6;
        double width = Math.Max(Road.Width, Math.Ceiling(required * 10) / 10);
        // Во время выравнивания угол длинного кузова описывает более широкую дугу.
        double sweep = Math.Sqrt(Math.Pow(8 + size.Width / 2, 2) + Math.Pow(size.Length / 2, 2)) - 8 - size.Width / 2;
        double lane = Math.Max(Road.LaneWidth, Math.Ceiling((size.Width + sweep + .18) * 10) / 10);
        double dx = across ? diagonal / 2 + .1 : size.Length / 2;
        double dy = across ? diagonal / 2 + .08 : size.Width / 2 + .25;
        var start = Start with
        {
            X = Math.Clamp(Start.X, dx, Road.Length - dx),
            Y = Math.Clamp(Start.Y, dy, width - dy)
        };
        if (width == Road.Width && lane == Road.LaneWidth) return this with { Start = start };
        var objects = Objects?.Select(b => b.Y < Road.Width ? b : b with
        {
            Y = b.Y + width - Road.Width + (b.Y - Road.Width >= Road.LaneWidth ? 1.5 : .5) * (lane - Road.LaneWidth)
        }).ToArray();
        return this with { Start = start, Road = Road with { Width = width, LaneWidth = lane }, Objects = objects };
    }

    public Map[] Validate()
    {
        if (Road.Length is < 16 or > 200 || Road.Rows is < 1 or > 2 || Road.Width is < 3 or > 16 ||
            Road.LaneWidth is < 2 or > 5 || Road.Seed < 0 || Road.Traffic.IntervalSeconds is < 1 or > 300 ||
            Start.Size.Length is < 1 or > 15 || Start.Size.Width is < .5 or > 6 || Start.Size.EndMargin is < 0 or > 5 ||
            Start.SensorRange is < 1 or > 50 || Start.MaxSpeed is < .1 or > 100 || Start.TurningRadius is < .1 or > 100 ||
            !Enum.IsDefined(Start.Direction) || Model < 0 || Model >= Fleet.Names.Length ||
            Objects is { Length: > 1000 } || Objects?.Any(b => b.Model < 0 || b.Model >= Fleet.Names.Length ||
                b.Id == "Я" || b.Angle is not (0 or 90 or 180 or 270) || b.Length is < .1 or > 15 || b.Width is < .1 or > 6) == true)
            throw new InvalidDataException("Проверьте параметры сценария.");
        var cars = Objects?.Where(b => !b.Barrier).Select(b => new ParkedCar(b.Id, b.Box)).ToArray() ?? [];
        Area[] obstacles = Objects?.Where(b => b.Barrier).Select(b => b.Box).ToArray() ?? [];
        Map map = new(Road.Length, Across, new(0, Road.Width, Road.Length, Across - Road.Width), obstacles, cars);
        Map Check(Map m) => new WorldMap(m, Road.Traffic, Road.Seed).Snapshot();
        Check(new(Road.Length, Road.Width, new(0, 0, Road.Length, Road.Width), [], [new("Я", Driver.Box)]));
        Check(map with { Obstacles = [.. obstacles, Driver.Box] });
        return Enumerable.Range(0, Road.Rows).Select(i => map with { Lane = Lane(i) }).ToArray();
    }
}

internal interface ISource
{
    Frame Sample(TimeSpan elapsed);
    string Status { get; }
}

// ParkingRoad supplies actual world snapshots to ISensorSystem, even outside observed areas.
internal class Preview : ISource, ISensorSystem
{
    protected readonly ISensorSystem sensor;
    protected RoadAnalyzer analyzer;
    protected readonly ParkingRoad? road;
    protected readonly ITrafficPhysics? trafficPhysics;
    protected Scenario scene;
    protected readonly Map[] maps;
    protected readonly Dictionary<string, Body> initialBodies = [];
    protected Map snapshot = null!;
    public virtual string Status => road == null ? "Статичная карта" : "Пошаговое окружение";

    public Preview(Scenario input, ISensorSystem? scans = null, ITrafficPhysics? traffic = null)
    {
        scene = input;
        maps = input.Validate();
        sensor = scans ?? new Parking.Physics.RaySensor();
        trafficPhysics = traffic;
        var o = input.Road;
        if (input.Objects == null)
            road = new(o.Length, o.Rows, o.Traffic, o.Seed, traffic, o.Width, o.LaneWidth);
        else if (input.DynamicObjects)
        {
            if (input.Objects.Any(b => b.Barrier || !maps.Any(m => Contains(m.Lane, b.Box))))
                throw new InvalidDataException("Для динамической карты машины должны целиком находиться в одном ряду.");
            var cars = maps.Select((m, i) => input.Objects.Where(b => Contains(m.Lane, b.Box))
                .Select(b =>
                {
                    initialBodies.Add($"{i + 1}:{b.Id}", b);
                    // Без позы машина носом на запад разворачивалась бы перед выездом.
                    return new ParkedCar(b.Id, b.Box, b.Angle == 180
                        ? new TrafficPose(b.X, b.Y, b.Length, b.Width, 180) : null);
                }).ToArray()).ToArray();
            road = new(o, cars, o.Seed, traffic);
        }
        analyzer = new(maps.Select(m => m.Lane).ToArray());
    }
    static bool Contains(Area lane, Area box) => box.X >= lane.X - 1e-8 && box.Y >= lane.Y - 1e-8 &&
        box.X + box.Width <= lane.X + lane.Width + 1e-8 &&
        box.Y + box.Height <= lane.Y + lane.Height + 1e-8;
    public bool CanAdvance => road != null;
    public SpotCheck CheckSpot(SpotTarget target) => analyzer.CheckSpot(target);
    public void Configure(Settings settings)
    {
        road?.ConfigureTraffic(settings);
        scene = scene with { Road = scene.Road with { Traffic = settings } };
    }
    public virtual IEnumerable<LaneScan> Scan(SensorPose pose, Map world)
    {
        snapshot = world;
        return sensor.Scan(pose, world);
    }
    public virtual void UpdateVehicle(Scenario next)
    {
        next.Validate();
        scene = next;
        Position = null;
        analyzer = new(maps.Select(m => m.Lane).ToArray());
    }
    public double? Position;
    public virtual Frame Sample(TimeSpan elapsed)
    {
        road?.Advance(elapsed);
        var car = scene.Driver with { X = Position ?? scene.Start.X };
        var pose = new SensorPose(car.X, car.Y, scene.Start.SensorRange);
        var scans = road?.Scan(this, pose) ?? maps.Select(m => Scan(pose, m).ToArray()).ToArray();
        var report = analyzer.Observe(car.X, scene.Start.Size, scans);
        Body[] bodies = road == null ? scene.Objects! : [..snapshot.Cars.Select(c =>
            initialBodies.TryGetValue(c.Id, out var original) && original.Box == c.Bounds
                ? original with { Id = c.Id } : Fleet.FromMap(c)),
            ..snapshot.Obstacles.Select((a,i)=>new Body($"O{i}",0,0,a.X+a.Width/2,a.Y+a.Height/2,a.Width,a.Height,Barrier:true))];
        return new(car, bodies, report, [], [], [], Observed: scans.SelectMany(row => row).Select(s => s.Observed).ToArray());
    }
}
