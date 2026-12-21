using Parking.Contracts;

namespace Parking.Logic.Analysis;

public sealed class RoadAnalyzer
{
    private readonly EnvironmentAnalyzer[] analyzers;
    private EnvironmentReport[]? previous;
    private readonly Area[] lanes;

    public RoadAnalyzer(params Area[] lanes)
    {
        if (lanes.Length is < 1 or > 2 ||
            (lanes.Length == 2 && lanes[0].Y + lanes[0].Height > lanes[1].Y))
            throw new ArgumentException("Ожидается один или два ряда от дороги к бордюру.");
        this.lanes = [.. lanes];
        analyzers = lanes.Select(l => new EnvironmentAnalyzer(l)).ToArray();
    }

    public RoadReport Observe(double x, VehicleSize size, params LaneScan[][] scans)
    {
        if (scans.Length != analyzers.Length) throw new ArgumentException("Нужен кадр для каждого ряда.");
        var rows = analyzers.Select((a,i) => a.Observe(x, size, scans[i])).ToArray();
        var result = new List<RowCandidate>();
        for (int i = 0; i < rows.Length; i++)
        foreach (var candidate in rows[i].Candidates)
        {
            var gap = candidate.Gap;
            var access = i == 0 ? new Entrance(AccessStatus.Open, gap.Width) : Measure(gap, rows[0]);
            bool changed = false;
            // Сравниваем один и тот же участок, исключая выход из поля зрения.
            if (i == 1 && previous != null && previous[1].Gaps.Any(g =>
                g.X <= gap.X && g.X + g.Width >= gap.X + gap.Width))
            {
                var old = Measure(gap, previous[0]);
                changed = old.Status != AccessStatus.Unknown && access.Status != AccessStatus.Unknown &&
                    (old.Status != access.Status || Math.Abs(old.LongestOpening - access.LongestOpening) > 1e-8);
            }
            result.Add(new(i + 1, candidate, access, changed));
        }
        previous = [.. rows];
        return new(rows, result.OrderByDescending(c => c.Candidate.Score).ToArray());
    }

    // Вызывается после Observe. Цель сохраняет исходные границы даже при
    // объединении промежутков или исчезновении кандидата из рейтинга.
    public SpotCheck CheckSpot(SpotTarget target)
    {
        if (previous == null) throw new InvalidOperationException("Сначала вызовите Observe.");
        if (target.Row < 1 || target.Row > lanes.Length)
            throw new ArgumentOutOfRangeException(nameof(target));
        var lane = lanes[target.Row - 1];
        var gap = target.Bounds;
        if (!(gap.Y == lane.Y && gap.Height == lane.Height && gap.Width > 1e-8 &&
              gap.X >= lane.X - 1e-8 && gap.X + gap.Width <= lane.X + lane.Width + 1e-8))
            throw new ArgumentException("Цель за пределами ряда.", nameof(target));

        var row = previous[target.Row - 1];
        double blocked = row.Blocked.Sum(a => Overlap(gap, a));
        double free = row.Gaps.Sum(a => Overlap(gap, a));
        var occupancy = blocked >= gap.Width - 1e-8 ? SpotOccupancy.Occupied :
            blocked > 1e-8 && free > 1e-8 ? SpotOccupancy.PartiallyOccupied :
            free >= gap.Width - 1e-8 ? SpotOccupancy.Free : SpotOccupancy.Unknown;
        // Перед первым рядом нет другого парковочного ряда.
        var access = target.Row == 1 ? new Entrance(AccessStatus.Open, gap.Width)
            : Measure(gap, previous[0]);
        return new(occupancy, access, free + blocked, blocked);
    }

    private static double Overlap(Area gap, Area a) =>
        Math.Max(0, Math.Min(a.X + a.Width, gap.X + gap.Width) - Math.Max(a.X, gap.X));

    // Длина крупнейшего непрерывного проёма, а не сумма раздельных участков.
    private static Entrance Measure(Area gap, EnvironmentReport front)
    {
        double longest = front.Gaps.Select(a => Overlap(gap, a)).DefaultIfEmpty().Max();
        double covered = front.Gaps.Sum(a => Overlap(gap, a)) + front.Blocked.Sum(a => Overlap(gap, a));
        var status = covered < gap.Width - 1e-8 ? AccessStatus.Unknown :
            longest < 1e-8 ? AccessStatus.Blocked :
            longest >= gap.Width - 1e-8 ? AccessStatus.Open : AccessStatus.Partial;
        return new(status, longest);
    }
}
