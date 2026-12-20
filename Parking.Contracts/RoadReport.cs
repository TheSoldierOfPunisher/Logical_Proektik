namespace Parking.Contracts;

// Локальные координаты: X вдоль дороги, Y от дороги к бордюру.
public enum AccessStatus { Open, Partial, Blocked, Unknown }
public record Entrance(AccessStatus Status, double LongestOpening);
public record RowCandidate(int Row, ParkingCandidate Candidate, Entrance Access, bool AccessChanged)
{
    public bool TrajectoryBlocked { get; init; }
}
public record RoadReport(EnvironmentReport[] Rows, RowCandidate[] Candidates);

public record RoadLayout(double Length, bool Vertical)
{
    public Area ToWorld(Area local) => Vertical
        ? new(local.Y, Length - local.X - local.Width, local.Height, local.Width)
        : local;
}
