using Parking.Contracts;

namespace Parking.Physics;

public sealed class VehiclePhysics
{
    private readonly VehicleSettings _settings;
    private readonly List<(double X, double Y)> _trajectory = new();
    private const int MaxTrajectory = 600;
    private readonly double _wheelbase;
    private double? _targetSpeed;
    private double _acceleration, _requestedSteer;

    public static double SteeringLimit(double wheelbase, double turningRadius) =>
        Math.Min(70, Math.Atan(wheelbase / turningRadius) * 180 / Math.PI);

    internal static double TurnWheels(double current, double target, double seconds) =>
        current + Math.Clamp(target - current, -40 * seconds, 40 * seconds);

    public VehicleState State { get; private set; }

    public VehiclePhysics(VehicleSettings settings)
        : this(settings, null, null)
    {
    }

    public VehiclePhysics(VehicleSettings settings, VehicleState? initial, double? wheelbase = null)
    {
        _settings = settings;
        _wheelbase = wheelbase ?? Math.Max(0.5, settings.Size.Length * 0.6);
        double angle = 90.0 * ((int)settings.Direction - 1);
        State = initial ?? new VehicleState
        {
            X = settings.X,
            Y = settings.Y,
            Angle = angle,
            Speed = 0,
            Acceleration = 0,
            Steering = 0,
            Wheels = 0,
            Distance = 0,
            Brake = false,
            Reverse = false,
            Signal = 0,
            Direction = MoveDirection.Stop
        };
        _requestedSteer = State.Steering;
        _trajectory.Add((State.X, State.Y));
    }

    public void ApplyCommand(ControlCommand cmd)
    {
        double limit = SteeringLimit(_wheelbase, _settings.TurningRadius);
        _requestedSteer = Math.Clamp(cmd.Steering, -limit, limit);
        _acceleration = cmd.Reverse ? -Math.Abs(cmd.Acceleration) : cmd.Acceleration;
        _targetSpeed = cmd.Brake ? 0 : cmd.TargetSpeed is double speed
            ? (cmd.Reverse ? -1 : 1) * Math.Clamp(speed, 0, _settings.MaxSpeed)
            : null;

        State = State with
        {
            Brake = cmd.Brake,
            Reverse = cmd.Reverse,
            Signal = cmd.Signal
        };
    }

    public void Step(double dt)
    {
        if (dt <= 0) return;

        double max = _settings.MaxSpeed;
        double goal = Math.Clamp(_targetSpeed ?? (State.Speed + _acceleration * dt), -max * .5, max);
        double rate = _targetSpeed.HasValue ? Motion.Acceleration : Math.Abs(_acceleration);
        var (v, distance) = Motion.AdvanceSpeed(State.Speed, goal, dt, rate);
        // При перекладке руля кривизна меняется внутри шага. Интегрируем
        // короткими отрезками, сохраняя исходный профиль скорости.
        double steer = State.Steering;
        double newX = State.X, newY = State.Y, newAngle = State.Angle;
        int steps = steer == _requestedSteer ? 1 : (int)Math.Ceiling(dt / .01);
        double previous = 0;
        for (int i = 1; i <= steps; i++)
        {
            double next = TurnWheels(steer, _requestedSteer, dt / steps);
            double curvature = Math.Tan((steer + next) * Math.PI / 360) / _wheelbase;
            double travelled = i == steps ? distance :
                Motion.AdvanceSpeed(State.Speed, goal, dt * i / steps, rate).Distance;
            (newX, newY, newAngle) = Motion.Arc(newX, newY, newAngle, travelled - previous, curvature);
            previous = travelled;
            steer = next;
        }
        newAngle = NormalizeAngle(newAngle);

        var dir = Math.Abs(v) < 1e-4 ? MoveDirection.Stop : (v > 0 ? MoveDirection.Forward : MoveDirection.Reverse);

        _trajectory.Add((newX, newY));
        if (_trajectory.Count > MaxTrajectory) _trajectory.RemoveAt(0);

        State = State with
        {
            X = newX,
            Y = newY,
            Angle = newAngle,
            Speed = v,
            Acceleration = (v - State.Speed) / dt,
            Steering = steer,
            Wheels = steer,
            Distance = State.Distance + Math.Abs(distance),
            Direction = dir,
            Trajectory = _trajectory.AsReadOnly()
        };
    }

    private static double NormalizeAngle(double a)
    {
        a %= 360.0;
        if (a < 0) a += 360.0;
        return a;
    }
}
