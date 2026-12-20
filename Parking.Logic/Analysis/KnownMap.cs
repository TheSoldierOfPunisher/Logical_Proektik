using Parking.Contracts;

namespace Parking.Logic.Analysis;

public sealed class KnownMap(Area lane)
{
    private readonly List<Area> observed = [];
    private readonly List<Area> blocked = [];
    public IEnumerable<Area> Observed => observed.AsReadOnly();
    public IEnumerable<Area> Blocked => blocked.AsReadOnly();

    public void Update(IEnumerable<LaneScan> scans)
    {
        foreach (var scan in scans)
        {
            var window = scan.Observed;
            double end = window.X + window.Width;
            if (!(window.Y == lane.Y && window.Height == lane.Height && window.Width > 0 &&
                  window.X >= lane.X && end <= lane.X + lane.Width + 1e-9))
                throw new ArgumentException("Скан выходит за границы полосы.");

            // Переизмеряем только видимый участок, сохраняя оба края старого наблюдения.
            foreach (var old in blocked.Where(window.Overlaps).ToArray())
            {
                blocked.Remove(old);
                if (old.X < window.X)
                    blocked.Add(old with { Width = window.X - old.X });
                if (old.X + old.Width > end)
                    blocked.Add(old with { X = end, Width = old.X + old.Width - end });
            }
            foreach (var a in scan.Blocked.Where(window.Overlaps))
            {
                double x = Math.Max(a.X, window.X);
                blocked.Add(window with { X = x, Width = Math.Min(end, a.X + a.Width) - x });
            }
            observed.Add(window);
            Merge(observed);
            Merge(blocked);
        }
    }

    private static void Merge(List<Area> spans)
    {
        spans.Sort((a, b) => a.X.CompareTo(b.X));
        if (spans.Count < 2) return;
        int last = 0;
        for (int i = 1; i < spans.Count; i++)
        {
            var a = spans[last];
            var b = spans[i];
            if (a.X + a.Width < b.X)
                spans[++last] = b;
            else
                spans[last] = a with { Width = Math.Max(a.Width, b.X + b.Width - a.X) };
        }
        spans.RemoveRange(last + 1, spans.Count - last - 1);
    }
}
