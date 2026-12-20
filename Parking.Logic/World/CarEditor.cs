using Parking.Contracts;

namespace Parking.Logic.World;

public sealed class CarEditor(Scenario source)
{
    public Scenario Draft { get; private set; } = source;
    public void Clear() => Draft = Draft with { Cars = Draft.Cars.Select(_ => Array.Empty<ParkedCar>()).ToArray() };

    public ParkedCar? At(int row, double x) =>
        Draft.Cars[row].FirstOrDefault(c => x >= c.Bounds.X && x < c.Bounds.X + c.Bounds.Width);

    public void Remove(ParkedCar car) => Draft = Draft with
        { Cars = Draft.Cars.Select(row => row.Where(c => c != car).ToArray()).ToArray() };

    public bool Place(int row, double center, double length, ParkedCar? original = null)
    {
        var road = Draft.Road;
        if (row < 0 || row >= road.Rows || !double.IsFinite(center) || !(length > 0 && length <= road.Length))
            return false;
        if (original != null && !Draft.Cars.Any(r => r.Contains(original))) return false;
        double width = original?.Bounds.Height ?? 1.8;
        var bounds = new Area(Math.Clamp(Math.Round(center - length/2, 2), 0, road.Length - length),
            road.Width + row * road.LaneWidth + (road.LaneWidth - width)/2, length, width);
        if (Draft.Cars[row].Any(c => c != original && c.Bounds.Overlaps(bounds))) return false;
        var id = original?.Id ?? Guid.NewGuid().ToString("N");
        if (Draft.Cars[row].Any(c => c != original && c.Id == id)) id = Guid.NewGuid().ToString("N");
        if (original != null) Remove(original);
        var cars = Draft.Cars.ToArray();
        cars[row] = [.. cars[row], new ParkedCar(id, bounds)];
        Draft = Draft with { Cars = cars };
        return true;
    }
}
