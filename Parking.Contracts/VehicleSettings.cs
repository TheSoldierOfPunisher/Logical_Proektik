namespace Parking.Contracts;

public enum Heading { North, East, South, West }

// Центр машины в координатах карты. X вправо, Y вниз.
public record VehicleSettings(VehicleSize Size, double X, double Y, Heading Direction,
    double SensorRange, double TurningRadius, double MaxSpeed)
{
    public Area LocalBounds(RoadLayout road)
    {
        bool along = (Direction is Heading.North or Heading.South) == road.Vertical;
        double length = along ? Size.Length : Size.Width;
        double width = along ? Size.Width : Size.Length;
        double position = road.Vertical ? road.Length - Y : X;
        double offset = road.Vertical ? X : Y;
        return new(position - length/2, offset - width/2, length, width);
    }

    public VehicleSettings Rotate(RoadLayout road) => road.Vertical
        ? this with { X = road.Length - Y, Y = X, Direction = (Heading)(((int)Direction + 1) % 4) }
        : this with { X = Y, Y = road.Length - X, Direction = (Heading)(((int)Direction + 3) % 4) };
}
