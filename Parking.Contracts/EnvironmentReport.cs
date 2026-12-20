namespace Parking.Contracts;

public record VehicleSize(double Length, double Width, double EndMargin);

public record ParkingCandidate(Area Gap, double ExtraLength, double DistanceAlongLane,
    double Score);

public record EnvironmentReport(IReadOnlyList<Area> Gaps,
    IReadOnlyList<ParkingCandidate> Candidates, IReadOnlyList<Area> Blocked,
    IReadOnlyList<Area> LastObservedFree);
