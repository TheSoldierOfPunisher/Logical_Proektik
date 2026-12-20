namespace Parking.Physics;

public sealed record ControlCommand
{
    public double Steering { get; init; }       // градусы, целевой угол руля
    public double Acceleration { get; init; }   // м/с²
    public double? TargetSpeed { get; init; }   // м/с, неотрицательная скорость по передаче
    public bool Brake { get; init; }
    public bool Reverse { get; init; }
    public int Signal { get; init; }
}
