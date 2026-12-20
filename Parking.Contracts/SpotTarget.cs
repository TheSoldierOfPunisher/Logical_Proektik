namespace Parking.Contracts;

// Фиксированный отрезок вдоль ряда. Нумерация рядов начинается с единицы.
public sealed record SpotTarget(int Row, Area Bounds)
{
    public static SpotTarget From(RowCandidate candidate) =>
        new(candidate.Row, candidate.Candidate.Gap);
}

public enum SpotOccupancy { Free, PartiallyOccupied, Occupied, Unknown }

public sealed record SpotCheck(SpotOccupancy Occupancy, Entrance Access,
    double ObservedLength, double BlockedLength);
