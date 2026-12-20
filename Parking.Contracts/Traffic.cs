namespace Parking.Contracts;

public record TrafficRequest(int Row, ParkedCar Car, bool Arriving);

// Координаты локальные. Физика проверяет весь путь, включая управляемую машину.
// При въезде старт на дороге, при выезде финиш за пределами карты.
public interface ITrafficPhysics
{
    bool TryStart(TrafficRequest request, Map[] rows);
    TrafficFrame Step(TimeSpan elapsed);
}

// Габаритная область движущейся машины для сенсоров.
// Complete означает завершение манёвра, включая выезд за границу карты.
public record TrafficFrame(Area Bounds, bool Complete, TrafficPose? Pose = null)
{
    public bool Cancelled { get; init; }
}

public readonly record struct TrafficPose(double X, double Y, double Length, double Width,
    double HeadingDegrees = 0, bool Reverse = false)
{
    public double Wheels { get; init; }
    public bool Brake { get; init; }
    public Area Bounds
    {
        get
        {
            double radians = HeadingDegrees * Math.PI / 180;
            double along = Length * Math.Abs(Math.Cos(radians)) + Width * Math.Abs(Math.Sin(radians));
            double across = Length * Math.Abs(Math.Sin(radians)) + Width * Math.Abs(Math.Cos(radians));
            return new(X - along / 2, Y - across / 2, along, across);
        }
    }
}
