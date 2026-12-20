using Parking.Contracts;

namespace Parking.Physics;

public sealed class TrafficPhysics : ITrafficPhysics
{
    private TrafficRequest? _active;
    private Map[] _maps = Array.Empty<Map>();
    private double _progress;
    private readonly double _speed;
    private Area _start;
    private Area _target;
    private bool _complete;

    public TrafficPhysics(double speed = 2.5) => _speed = speed;

    public bool TryStart(TrafficRequest request, Map[] rows)
    {
        if (_active != null) return false;
        if (request.Row < 1 || request.Row > rows.Length) return false;

        _maps = rows;
        _active = request;
        _progress = 0;
        _complete = false;

        var car = request.Car.Bounds;
        var map = rows[request.Row - 1];

        if (request.Arriving)
        {
            double laneY = map.Lane.Y + map.Lane.Height / 2.0;
            _start = new Area(car.X, laneY - car.Height / 2.0, car.Width, car.Height);
            _target = car;
        }
        else
        {
            _start = car;
            double exitY = map.Height + car.Height;
            _target = new Area(car.X, exitY, car.Width, car.Height);
        }

        // Проверка старта на пересечения с препятствиями
        if (request.Arriving)
        {
            foreach (var o in map.Obstacles)
                if (_start.Overlaps(o)) return false;
            foreach (var c in map.Cars)
                if (c.Id != request.Car.Id && _start.Overlaps(c.Bounds)) return false;
        }

        return true;
    }

    public TrafficFrame Step(TimeSpan elapsed)
    {
        if (_active == null) throw new InvalidOperationException("Нет активного манёвра.");

        double dt = elapsed.TotalSeconds;
        var map = _maps[_active.Row - 1];

        if (_complete) return new TrafficFrame(_target, true);

        double sx = _start.X + _start.Width / 2.0;
        double sy = _start.Y + _start.Height / 2.0;
        double tx = _target.X + _target.Width / 2.0;
        double ty = _target.Y + _target.Height / 2.0;

        double total = Math.Sqrt((tx - sx) * (tx - sx) + (ty - sy) * (ty - sy));
        if (total < 1e-6)
        {
            _complete = true;
            _active = null;
            return new TrafficFrame(_target, true);
        }

        _progress = Math.Min(1.0, _progress + _speed * dt / total);
        double cx = sx + (tx - sx) * _progress;
        double cy = sy + (ty - sy) * _progress;
        var bounds = new Area(cx - _start.Width / 2.0, cy - _start.Height / 2.0,
                              _start.Width, _start.Height);

        if (_progress < 1.0)
        {
            foreach (var o in map.Obstacles)
                if (bounds.Overlaps(o)) { _progress = 0; break; }
        }

        if (_progress >= 1.0)
        {
            _complete = true;
            _active = null;
            return new TrafficFrame(_target, true);
        }

        return new TrafficFrame(bounds, false);
    }
}