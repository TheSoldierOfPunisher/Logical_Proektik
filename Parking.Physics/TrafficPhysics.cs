using Parking.Contracts;

namespace Parking.Physics;

// Фоновый автомобиль перемещается вдоль дороги и по двум касательным дугам.
// Выезд выполняется по той же геометрии в обратном направлении.
public sealed class TrafficPhysics : ITrafficPhysics
{
    private TrafficRequest? _active;
    private readonly double _speed;
    private PathGeometry _path = null!;
    private double _progress, _velocity, _waiting;
    private bool _returning;
    private TrafficPose _position;
    public bool UsesFarLane => _active != null && _usesFarLane;
    private bool _usesFarLane;
    public bool FarLaneBusy { get; set; }
    public Func<Area?>? EnteringSpace { get; set; }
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
        // Уступаем машине, которая уже начала заезд через этот проём.
        var entering = EnteringSpace?.Invoke();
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

        bool facingWest = request.Car.Pose?.HeadingDegrees == 180;
        int preferred = request.Arriving ? (parked.X <= mapLength / 2 ? 1 : -1) : (facingWest ? 1 : -1);
        var driver = DriverBounds?.Invoke();
        foreach (int direction in new[] { preferred, -preferred })
        foreach (double radiusScale in new[] { 1.2, 1.5, 1.9 })
        {
            bool west = request.Arriving ? direction < 0 : facingWest;
            double approachY = parked.Y <= roadWidth ? roadWidth / 2 : TravelLanes.Center(roadWidth, west);
            bool usesFarLane = false;
            double radius = Math.Max(Math.Max(4.0, car.Width * radiusScale), Math.Abs(parked.Y - approachY) / 1.8);
            double outerRoom = approachY - car.Height / 2 - .01;
            if (outerRoom > 0)
                radius = Math.Max(radius, (car.Width * car.Width / 4 - outerRoom * outerRoom)
                    / (2 * outerRoom) - car.Height / 2);
            // Если вперёд выехать нельзя, сдаём назад только на две дуги,
            // а по дороге уезжаем уже передним ходом.
            var path = new PathGeometry(parked, approachY, radius, direction, mapLength,
                request.Arriving, west,
                !request.Arriving && direction != preferred);
            bool clear = true;
            int samples = (int)Math.Ceiling(path.Length / .04);
            for (int i = 0; i <= samples; i++)
            {
                var p = path.At(path.Length * i / samples);
                if (TravelLanes.TwoWay(roadWidth) && p.Bounds.Y < roadWidth / 2)
                {
                    if (FarLaneBusy) { clear = false; break; }
                    usesFarLane = true;
                }
                if (InsideMap(p, roadWidth, mapLength, mapHeight) &&
                    !obstacles.Any(o => Intersects(p, o)) &&
                    !(entering is Area space && Intersects(p, space)) &&
                    !(driver is Area box && Intersects(p, box))) continue;
                clear = false;
                break;
            }
            if (!clear) continue;
            _usesFarLane = usesFarLane;
            _path = path;
            _position = path.At(0) with { Wheels = 0 };
            _progress = _waiting = 0;
            _returning = false;
            // Въезжающий уже двигался за границей карты. При выезде стартуем с места.
            _velocity = request.Arriving ? path.SpeedLimit(0, _speed) : 0;
            _active = request;
            return true;
        }
        return false;
    }

    // Две сопряжённые дуги и прямая. Параметр пути — пройденные метры.
    private sealed class PathGeometry
    {
        private readonly TrafficPose parked;
        private readonly double radius, arc, turn;
        private readonly int direction;
        private readonly bool arriving, west, backOut;
        public double Length { get; }
        public bool ClearedSpace(double progress) => !arriving && progress >= 2 * arc;

        public PathGeometry(TrafficPose target, double roadY, double radius, int direction,
            double mapLength, bool arriving, bool west, bool backOut)
        {
            this.backOut = backOut;
            this.radius = radius;
            this.direction = direction;
            this.arriving = arriving;
            this.west = west;
            parked = target with { HeadingDegrees = west ? 180 : 0,
                Reverse = !arriving && (direction > 0) != west };
            double dy = target.Y - roadY;
            turn = Math.Sign(dy) / radius;
            double alpha = Math.Acos(1 - Math.Abs(dy) / (2 * radius));
            arc = radius * alpha;
            double start = target.X - direction * 2 * radius * Math.Sin(alpha);
            double straight = direction > 0 != backOut ? start + target.Length / 2 : mapLength + target.Length / 2 - start;
            Length = 2 * arc + Math.Max(0, straight) + .001;
        }

        public double SpeedLimit(double progress, double max)
        {
            // Ограничение бокового ускорения в повороте и торможение до начала дуги.
            double untilTurn = arriving ? Math.Max(0, Length - progress - 2 * arc) : 0;
            double limit = !arriving && progress >= 2 * arc ? max :
                Math.Sqrt(1.5 * radius + 2 * 3 * untilTurn);
            if (arriving) limit = Math.Min(limit, Math.Sqrt(2 * 3 * Math.Max(0, Length - progress)));
            bool reversing = parked.Reverse && !(backOut && progress >= 2 * arc);
            // Перед сменой передачи почти полностью останавливаемся.
            if (backOut && progress < 2 * arc)
                limit = Math.Min(limit, Math.Max(.2, Math.Sqrt(6 * (2 * arc - progress))));
            return Math.Min(reversing ? Math.Min(max, 1.8) : max, limit);
        }

        public TrafficPose At(double progress)
        {
            // Считаем от парковочного положения, чтобы обе стороны пути совпадали.
            double s = Math.Clamp(arriving ? Length - progress : progress, 0, Length);
            double sign = west ? direction : -direction;
            double curvature = west ? turn : -turn;
            var (x, y, angle) = Motion.Arc(parked.X, parked.Y, parked.HeadingDegrees,
                sign * Math.Min(arc, s), curvature);
            if (s > arc)
            {
                curvature = -curvature;
                (x, y, angle) = Motion.Arc(x, y, angle, sign * Math.Min(arc, s - arc), curvature);
            }
            if (s >= 2 * arc)
            {
                curvature = 0;
                x += (backOut ? direction : -direction) * (s - 2 * arc);
                angle = parked.HeadingDegrees;
            }
            return parked with { X = x, Y = y, HeadingDegrees = angle,
                Reverse = parked.Reverse && !(backOut && s > 2 * arc),
                Wheels = Math.Atan(parked.Length * .6 * curvature) * 180 / Math.PI };
        }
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
        var driver = DriverBounds?.Invoke();
        var entering = EnteringSpace?.Invoke();
        bool yield = entering is Area area && !Intersects(_position, area);
        double remaining = Math.Max(0, elapsed.TotalSeconds);
        bool AtEnd() => _returning ? _progress <= 0 : _progress >= _path.Length;
        while (remaining > 1e-10 && !AtEnd())
        {
            double dt = Math.Min(.01, remaining);
            remaining -= dt;
            // Если после остановки проезд так и не освободился, уступаем:
            // возвращаемся по пройденным дугам с теми же проверками столкновений.
            int direction = _returning ? -1 : 1;
            double left = _returning ? _progress : _path.Length - _progress;
            double goal = _returning ? Math.Min(Math.Min(_speed, 1.6), Math.Sqrt(6 * left))
                : _path.SpeedLimit(_progress, _speed);
            if (driver is Area box)
            {
                double look = Math.Min(left, .6 + _velocity * _velocity / 6);
                for (double ahead = 0; ahead < look; ahead += .1)
                {
                    var predicted = _path.At(_progress + direction * Math.Min(look, ahead + .1));
                    if (!Intersects(predicted, box) &&
                        (_returning || !yield || !Intersects(predicted, entering!.Value))) continue;
                    goal = Math.Min(goal, Math.Sqrt(6 * Math.Max(0, ahead - .4)));
                    break;
                }
            }
            var (speed, distance) = Motion.AdvanceSpeed(_velocity, goal, dt);
            double progress = Math.Clamp(_progress + direction * distance, 0, _path.Length);
            var next = _path.At(progress);
            next = next with
            {
                Wheels = VehiclePhysics.TurnWheels(_position.Wheels, next.Wheels, dt),
                Brake = speed < _velocity || speed == 0,
                Reverse = next.Reverse != _returning
            };
            if (driver is Area obstacle && (Intersects(next, obstacle) ||
                Intersects(_path.At((_progress + progress) / 2), obstacle)))
            {
                speed = 0;
                progress = _progress;
                next = _position with { Brake = true };
            }
            _position = next;
            _progress = progress;
            _velocity = speed;
            _waiting = speed == 0 ? _waiting + dt : 0;
            // Если освободившееся место уже заняли для заезда, дожидаемся
            // проезда на полосе, не сдаём обратно в тот же проём.
            bool returningIntoSpace = _path.ClearedSpace(_progress) && entering is Area reserved && reserved.Overlaps(active.Car.Bounds);
            if (!_returning && !returningIntoSpace && _waiting >= 2)
            {
                _returning = true;
                _waiting = 0;
            }
        }
        if (!AtEnd()) return new TrafficFrame(_position.Bounds, false, _position);
        if (active.Arriving != _returning && _position.Wheels != 0)
        {
            _position = _position with
            {
                Wheels = VehiclePhysics.TurnWheels(_position.Wheels, 0, remaining),
                Brake = true, Reverse = false
            };
            if (_position.Wheels != 0) return new TrafficFrame(_position.Bounds, false, _position);
        }
        _active = null;
        if (_returning) return new TrafficFrame(_position.Bounds, true, _position) { Cancelled = true };
        return new TrafficFrame(active.Arriving ? active.Car.Bounds : _position.Bounds, true,
            _position with { Brake = false, Reverse = false, Wheels = 0 });
    }
}
