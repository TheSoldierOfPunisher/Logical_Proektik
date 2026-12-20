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

// Адаптер между командами экспертной системы и единым физическим движком.
public sealed class VehicleKinematics
{
    private Parking.Physics.VehiclePhysics vehicle;
    private readonly Parking.Contracts.VehicleSettings settings;
    public double Wheelbase { get; }
    public VehiclePose Pose => new(vehicle.State.X, vehicle.State.Y,
        Geometry.NormalizeDegrees(vehicle.State.Angle), vehicle.State.Speed, vehicle.State.Steering);

    public VehicleKinematics(VehiclePose initial, double wheelbase, Parking.Contracts.VehicleSettings? settings = null)
    {
        Wheelbase = Math.Max(0.5, wheelbase);
        this.settings = settings ?? new(new(Wheelbase / .6, 1.8, .5), initial.X, initial.Y,
            Parking.Contracts.Heading.East, 14, .01, 1000);
        vehicle = CreateVehicle(initial);
    }

    private Parking.Physics.VehiclePhysics CreateVehicle(VehiclePose pose) =>
        new(settings, new Parking.Physics.VehicleState
        {
            X = pose.X, Y = pose.Y, Angle = pose.HeadingDegrees,
            Speed = pose.Speed, Steering = pose.SteeringDegrees
        }, Wheelbase);

    public void Reset(VehiclePose pose) => vehicle = CreateVehicle(pose);

    public void Apply(ControlCommand command, TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero) return;
        vehicle.ApplyCommand(new Parking.Physics.ControlCommand
        {
            TargetSpeed = command.Gear == GearMode.Park ? 0 : command.Speed,
            Steering = command.SteeringDegrees,
            Reverse = command.Gear == GearMode.Reverse,
            Brake = command.Gear == GearMode.Park || command.Brake >= 1
        });
        double total = elapsed.TotalSeconds;
        int steps = Math.Max(1, (int)Math.Ceiling(total / .01));
        for (int i = 0; i < steps; i++) vehicle.Step(total / steps);
    }
}
