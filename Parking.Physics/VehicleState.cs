namespace Parking.Physics;

public enum MoveDirection { Stop, Forward, Reverse }

public sealed record VehicleState
{
    public double X { get; init; }
    public double Y { get; init; }
    public double Angle { get; init; }        // градусы, по часовой от +X
    public double Speed { get; init; }        // м/с
    public double Acceleration { get; init; } // м/с²
    public double Steering { get; init; }     // градусы (угол руля)
    public double Wheels { get; init; }       // градусы (угол колёс для отрисовки)
    public double Distance { get; init; }     // м
    public bool Brake { get; init; }
    public bool Reverse { get; init; }
    public int Signal { get; init; }          // -1 влево, 1 вправо, 2 аварийка, 0 нет
    public MoveDirection Direction { get; init; } = MoveDirection.Stop;
    public IReadOnlyList<(double X, double Y)> Trajectory { get; init; } = Array.Empty<(double, double)>();
}