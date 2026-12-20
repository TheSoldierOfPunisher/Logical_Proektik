using Parking.Contracts;

namespace Parking.Physics;

public sealed class VehiclePhysics
{
    private readonly VehicleSettings _settings;
    private readonly List<(double X, double Y)> _trajectory = new();
    private const int MaxTrajectory = 600;

    public VehicleState State { get; private set; }

    public VehiclePhysics(VehicleSettings settings)
    {
        _settings = settings;
        double angle = 90.0 * ((int)settings.Direction - 1);
        State = new VehicleState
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
        _trajectory.Add((settings.X, settings.Y));
    }

    public void ApplyCommand(ControlCommand cmd)
    {
        double maxSteer = 45.0;
        double steer = Math.Clamp(cmd.Steering, -maxSteer, maxSteer);
        double accel = cmd.Brake ? -_settings.MaxSpeed * 2.0 : cmd.Acceleration;
        if (cmd.Reverse && !cmd.Brake) accel = -Math.Abs(accel);

        State = State with
        {
            Steering = steer,
            Acceleration = accel,
            Brake = cmd.Brake,
            Reverse = cmd.Reverse,
            Signal = cmd.Signal
        };
    }

    public void Step(double dt)
    {
        if (dt <= 0) return;

        double v = State.Speed + State.Acceleration * dt;
        double max = _settings.MaxSpeed;
        v = Math.Clamp(v, -max * 0.5, max);
        if (Math.Abs(v) < 1e-4) v = 0;

        // TurningRadius ограничивает угол поворота
        double L = _settings.Size.Length * 0.6;
        double maxSteerByRadius = Math.Atan(L / _settings.TurningRadius) * 180.0 / Math.PI;
        double steer = Math.Clamp(State.Steering, -maxSteerByRadius, maxSteerByRadius);
        double steerRad = steer * Math.PI / 180.0;

        double thetaRad = State.Angle * Math.PI / 180.0;
        double dx = v * Math.Cos(thetaRad) * dt;
        double dy = v * Math.Sin(thetaRad) * dt;
        // По часовой стрелке: положительный руль -> увеличение угла
        double dAngle = (v / L) * Math.Tan(steerRad) * dt * 180.0 / Math.PI;

        double newX = State.X + dx;
        double newY = State.Y + dy;
        double newAngle = NormalizeAngle(State.Angle + dAngle);

        var dir = Math.Abs(v) < 1e-4 ? MoveDirection.Stop : (v > 0 ? MoveDirection.Forward : MoveDirection.Reverse);

        _trajectory.Add((newX, newY));
        if (_trajectory.Count > MaxTrajectory) _trajectory.RemoveAt(0);

        State = State with
        {
            X = newX,
            Y = newY,
            Angle = newAngle,
            Speed = v,
            Steering = steer,
            Wheels = steer,
            Distance = State.Distance + Math.Abs(v) * dt,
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