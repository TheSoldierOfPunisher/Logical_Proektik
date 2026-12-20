using Parking.Contracts;

namespace Parking.Physics;

// Фоновый автомобиль перемещается вдоль дороги и по двум касательным дугам.
// Выезд выполняется по той же геометрии в обратном направлении.
public sealed class TrafficPhysics : ITrafficPhysics
{
    private TrafficRequest? _active;
    private readonly double _speed;
    private readonly Queue<TrafficPose> _waypoints = new();
    private TrafficPose _position;
    public Func<Area?>? DriverBounds { get; set; }

    public TrafficPhysics(double speed = 2.5)
    {
        if (!double.IsFinite(speed) || speed <= 0) throw new ArgumentOutOfRangeException(nameof(speed));
        _speed = speed;
    }

    public bool TryStart(TrafficRequest request, Map[] rows)
    {
        if (_active != null || request.Row < 1 || request.Row > rows.Length) return false;
        var car = request.Car.Bounds;
        double roadWidth = rows[0].Lane.Y;
        double mapLength = rows.Max(r => r.Width);
        double mapHeight = rows.Max(r => r.Height);
        if (car.Height > roadWidth) return false;
        if (request.Row > 1)
        {
            var corridor = rows[0].Lane with { X = car.X, Width = car.Width };
            if (rows[0].Cars.Any(c => corridor.Overlaps(c.Bounds)) ||
                rows[0].Obstacles.Any(corridor.Overlaps)) return false;
        }
        var parked = new TrafficPose(car.X + car.Width / 2, car.Y + car.Height / 2, car.Width, car.Height);
        var obstacles = rows.SelectMany((row, i) => row.Cars
            .Where(c => !(i == request.Row - 1 && c.Id == request.Car.Id))
            .Select(c => c.Bounds).Concat(row.Obstacles)).ToArray();

        int[] directions = parked.X <= mapLength / 2 ? [1, -1] : [-1, 1];
        double approachY = parked.Y <= roadWidth
            ? roadWidth / 2 : roadWidth - car.Height / 2 - .3;
        foreach (int direction in directions)
        foreach (double radiusScale in new[] { 1.2, 1.5, 1.9 })
        {
            double radius = Math.Max(Math.Max(4.0, car.Width * radiusScale), Math.Abs(parked.Y - approachY) / 1.8);
            var arrival = BuildArrival(parked, approachY, radius, direction, mapLength);
            if (arrival.Any(p => !InsideMap(p, roadWidth, mapLength, mapHeight) ||
                                 obstacles.Any(o => Intersects(p, o)))) continue;
            if (DriverBounds?.Invoke() is Area driver && arrival.Any(p => Intersects(p, driver))) continue;

            var path = request.Arriving ? arrival : arrival.AsEnumerable().Reverse().Select(p =>
                p with { Reverse = !p.Reverse }).ToArray();
            _position = path[0];
            _waypoints.Clear();
            foreach (var point in path.Skip(1)) _waypoints.Enqueue(point);
            _active = request;
            return true;
        }
        return false;
    }

    private static TrafficPose[] BuildArrival(TrafficPose parked, double roadY, double radius, int direction, double mapLength)
    {
        double dy = parked.Y - roadY;
        double turn = Math.Sign(dy);
        double alpha = Math.Acos(Math.Clamp(1 - Math.Abs(dy) / (2 * radius), -1, 1));
        double shift = 2 * radius * Math.Sin(alpha);
        double startX = parked.X - direction * shift;
        double border = direction > 0 ? Math.Min(-parked.Length / 2, startX) : Math.Max(mapLength + parked.Length / 2, startX);
        var path = new List<TrafficPose>();
        TrafficPose At(double x, double y, double heading) => parked with
        { X = x, Y = y, HeadingDegrees = heading * 180 / Math.PI, Reverse = direction < 0 };

        int straightSteps = Math.Max(1, (int)Math.Ceiling(Math.Abs(startX - border) / .08));
        for (int i = 0; i <= straightSteps; i++)
            path.Add(At(border + (startX - border) * i / straightSteps, roadY, 0));

        int arcSteps = Math.Max(1, (int)Math.Ceiling(radius * alpha / .05));
        for (int i = 1; i <= arcSteps; i++)
        {
            double a = alpha * i / arcSteps;
            path.Add(At(startX + direction * radius * Math.Sin(a),
                roadY + turn * radius * (1 - Math.Cos(a)), direction * turn * a));
        }
        for (int i = 1; i <= arcSteps; i++)
        {
            double a = alpha * (1 - (double)i / arcSteps);
            path.Add(At(parked.X - direction * radius * Math.Sin(a),
                parked.Y - turn * radius * (1 - Math.Cos(a)), direction * turn * a));
        }
        path[^1] = At(parked.X, parked.Y, 0);
        return path.ToArray();
    }

    private static bool InsideMap(TrafficPose pose, double roadWidth, double length, double height)
    {
        var box = pose.Bounds;
        if (box.Y < -.001 || box.Y + box.Height > height + .001) return false;
        return box.Y + box.Height <= roadWidth + .001 ||
               box.X >= -.001 && box.X + box.Width <= length + .001;
    }

    // SAT для повёрнутого кузова и прямоугольного препятствия.
    private static bool Intersects(TrafficPose car, Area obstacle)
    {
        if (!car.Bounds.Overlaps(obstacle)) return false;
        double a = car.HeadingDegrees * Math.PI / 180;
        double cos = Math.Cos(a), sin = Math.Sin(a);
        double dx = obstacle.X + obstacle.Width / 2 - car.X;
        double dy = obstacle.Y + obstacle.Height / 2 - car.Y;
        return Math.Abs(dx * cos + dy * sin) <
                car.Length / 2 + obstacle.Width / 2 * Math.Abs(cos) + obstacle.Height / 2 * Math.Abs(sin) &&
               Math.Abs(-dx * sin + dy * cos) <
                car.Width / 2 + obstacle.Width / 2 * Math.Abs(sin) + obstacle.Height / 2 * Math.Abs(cos);
    }

    public TrafficFrame Step(TimeSpan elapsed)
    {
        var active = _active ?? throw new InvalidOperationException("Нет активного манёвра.");
        double remaining = _speed * Math.Max(0, elapsed.TotalSeconds);
        while (_waypoints.Count > 0)
        {
            var target = _waypoints.Peek();
            double dx = target.X - _position.X, dy = target.Y - _position.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            double fraction = distance <= 1e-9 ? 1 : Math.Min(1, remaining / distance);
            var next = fraction >= 1 ? target : _position with
            { X = _position.X + dx * fraction, Y = _position.Y + dy * fraction,
                HeadingDegrees = _position.HeadingDegrees + (target.HeadingDegrees - _position.HeadingDegrees) * fraction,
                Reverse = target.Reverse };
            // Проверяем повёрнутый кузов тем же SAT, что и при допуске маршрута.
            // Габаритный AABB диагонального кузова может пересекать машину,
            // хотя сами кузова находятся на безопасном расстоянии.
            var middle = _position with
            {
                X = (_position.X + next.X) / 2,
                Y = (_position.Y + next.Y) / 2,
                HeadingDegrees = (_position.HeadingDegrees + next.HeadingDegrees) / 2
            };
            if (DriverBounds?.Invoke() is Area driver &&
                (Intersects(next, driver) || Intersects(middle, driver)))
                return new TrafficFrame(_position.Bounds, false, _position);
            _position = next;
            remaining -= distance * fraction;
            if (fraction < 1) return new TrafficFrame(_position.Bounds, false, _position);
            _waypoints.Dequeue();
        }
        _active = null;
        return new TrafficFrame(active.Arriving ? active.Car.Bounds : _position.Bounds, true, _position);
    }

}
