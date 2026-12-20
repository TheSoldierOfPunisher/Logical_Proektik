using Parking.Contracts;

namespace Parking.Logic.Analysis;

public sealed class EnvironmentAnalyzer(Area lane)
{
    private readonly KnownMap memory = new(lane);

    // Один вызов на измерение. Текущий обзор отделён от накопленной карты.
    public EnvironmentReport Observe(double carX, VehicleSize car, IEnumerable<LaneScan> scans)
    {
        if (!double.IsFinite(carX)) throw new ArgumentOutOfRangeException(nameof(carX));
        if (!(car.Length > 0 && car.Width > 0 && car.EndMargin >= 0 &&
              double.IsFinite(car.Length + car.Width + 2 * car.EndMargin)))
            throw new ArgumentOutOfRangeException(nameof(car));

        var frame = scans.ToArray();
        var current = new KnownMap(lane);
        current.Update(frame);
        memory.Update(frame);
        var gaps = GapDetector.Find(current).ToArray();
        var candidates = new List<ParkingCandidate>();
        foreach (var gap in gaps)
        {
            if (!GapDetector.Fits(gap, car.Length, car.Width, car.EndMargin)) continue;
            double extra = Math.Max(0, gap.Width - car.Length - 2 * car.EndMargin);
            double distance = Math.Abs(carX - (gap.X + gap.Width / 2));
            // До 55 баллов за дополнительную длину и 45 за близость.
            double score = 55 * Math.Min(1, extra / car.Length)
                + 45 / (1 + distance / car.Length);
            candidates.Add(new(gap, extra, distance, score));
        }
        var ranked = candidates.OrderByDescending(c => c.Score)
            .ThenBy(c => c.DistanceAlongLane).ThenBy(c => c.Gap.X).ToArray();
        return new(Array.AsReadOnly(gaps), Array.AsReadOnly(ranked),
            Array.AsReadOnly(current.Blocked.ToArray()), Array.AsReadOnly(GapDetector.Find(memory).ToArray()));
    }
}
