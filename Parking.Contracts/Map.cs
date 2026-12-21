namespace Parking.Contracts;

// Метры, начало в левом верхнем углу, X вправо, Y вниз.
public readonly record struct Area(double X, double Y, double Width, double Height)
{
    public bool Overlaps(Area b) =>
        X < b.X + b.Width && b.X < X + Width &&
        Y < b.Y + b.Height && b.Y < Y + Height;
}

// Y растёт вниз. Вдоль парковки движемся вправо, по дальней полосе — влево.
public static class TravelLanes
{
    public static bool TwoWay(double width) => width >= 6;
    public static double Center(double width, bool west) =>
        width * (TwoWay(width) ? (west ? .25 : .75) : .5);
}

public record ParkedCar(string Id, Area Bounds, TrafficPose? Pose = null);
public record Map(double Width, double Height, Area Lane, Area[] Obstacles, ParkedCar[] Cars);
public record Change(long Tick, string Id, bool Occupied);
