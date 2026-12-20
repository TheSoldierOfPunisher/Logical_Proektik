using Parking.Logic.Expert.Planning;

namespace Parking.Logic.Expert.Control;

// Команда, передаваемая физическому модулю (приводу руля, тяги и тормоза).
public sealed record ControlCommand(
    GearMode Gear,
    double Speed,
    double SteeringDegrees,
    double Brake,
    string Text)
{
    public static ControlCommand Park(string reason) => new(GearMode.Park, 0, 0, 1, $"СТОП · тормоз 100% · {reason}");
}

// Учебная кинематическая модель физического модуля (велосипедная модель).
// Используется как исполнитель команд в демонстрационном режиме и в тестах.
public sealed class VehicleKinematics
{
    public VehiclePose Pose { get; private set; }
    public double Wheelbase { get; }

    public VehicleKinematics(VehiclePose initial, double wheelbase)
    {
        Wheelbase = Math.Max(0.5, wheelbase);
        Pose = initial;
    }

    public void Reset(VehiclePose pose) => Pose = pose;

    public void Apply(ControlCommand command, TimeSpan elapsed)
    {
        double total = elapsed.TotalSeconds;
        if (total <= 0) return;
        if (command.Gear == GearMode.Park || command.Speed <= 0.0001)
        {
            Pose = Pose with { Speed = 0, SteeringDegrees = command.SteeringDegrees };
            return;
        }
        double signedSpeed = command.Gear == GearMode.Reverse ? -Math.Abs(command.Speed) : Math.Abs(command.Speed);
        double steerRad = Geometry.Rad(Math.Clamp(command.SteeringDegrees, -70, 70));
        double omega = signedSpeed * Math.Tan(steerRad) / Wheelbase;
        double x = Pose.X, y = Pose.Y, heading = Geometry.Rad(Pose.HeadingDegrees);
        // Разбиваем шаг для устойчивости интегрирования.
        int steps = Math.Max(1, (int)Math.Ceiling(total / 0.01));
        double dt = total / steps;
        for (int i = 0; i < steps; i++)
        {
            double mid = heading + omega * dt / 2;
            x += signedSpeed * Math.Cos(mid) * dt;
            y += signedSpeed * Math.Sin(mid) * dt;
            heading += omega * dt;
        }
        Pose = new VehiclePose(x, y, Geometry.NormalizeDegrees(Geometry.Deg(heading)), signedSpeed, command.SteeringDegrees);
    }
}
