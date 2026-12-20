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
public record TrafficFrame(Area Bounds, bool Complete);
