using Parking.Contracts;
using Parking.Logic.Expert.Control;
using Parking.Logic.Expert.Planning;

namespace Parking.Logic.Expert;

// Поперечный старт. На каждой дуге руль неподвижен, меняем передачу
// и перекладываем руль только после остановки.
internal sealed class StartTurn
{
    private readonly Queue<(double Angle, int Gear)> legs = new();
    private readonly double radius, lockAngle;
    private readonly int turn;
    public bool West { get; }

    public StartTurn(ExpertInput input)
    {
        var size = input.Settings.Size;
        double wheelbase = Math.Max(.5, size.Length * .6);
        lockAngle = Parking.Physics.VehiclePhysics.SteeringLimit(wheelbase, input.Settings.TurningRadius);
        radius = wheelbase / Math.Tan(Geometry.Rad(lockAngle));
        int nose = input.Pose.HeadingDegrees > 0 ? 1 : -1;
        West = (input.Pose.X > input.RoadLength / 2) == (nose > 0);
        turn = West ? nose : -nose;

        double low = Math.Sqrt(size.Length * size.Length + size.Width * size.Width) / 2 + .06;
        double high = input.RoadWidth - low;
        if (high <= low + .1) throw new ArgumentException("Для разворота нужна более широкая дорога.");
        double y = West ? input.RoadWidth - input.Pose.Y : input.Pose.Y;
        if (West) nose = -nose;
        // На последней дуге внешний угол описывает окружность большего радиуса.
        double outer = Math.Sqrt(Math.Pow(radius + size.Width / 2, 2) + Math.Pow(size.Length / 2, 2));
        double end = Math.Clamp(TravelLanes.Center(input.RoadWidth, west: false),
            y - radius, Math.Min(y + radius, input.RoadWidth - (outer - radius + .12)));
        // За четверть окружности сумма модулей поперечных перемещений равна R.
        double up = (radius + y - end) / 2, down = radius - up;
        double travelled = 0;
        void Add(double dy)
        {
            if (Math.Abs(dy) < 1e-8) return;
            y += dy;
            travelled += Math.Abs(dy);
            double angle = Math.Acos(Math.Clamp(travelled / radius, 0, 1));
            legs.Enqueue((Geometry.Deg(angle), nose * Math.Sign(dy)));
        }
        while (up > 1e-8)
        {
            double step = Math.Min(up, Math.Max(0, y - low));
            Add(-step);
            up -= step;
            if (up <= 1e-8) break;
            double back = Math.Min(down, high - y);
            if (back <= 1e-8) throw new ArgumentException("Недостаточно места для поворота.");
            Add(back);
            down -= back;
        }
        Add(down);
    }

    public ControlCommand? Next(ExpertInput input)
    {
        var pose = input.Pose;
        double angle = Math.Abs(Geometry.NormalizeDegrees((West ? 180 : 0) - pose.HeadingDegrees));
        while (legs.TryPeek(out var leg))
        {
            double steer = turn * leg.Gear * lockAngle;
            double remaining = Geometry.Rad(angle - leg.Angle) * radius;
            if (remaining <= .002)
            {
                if (Math.Abs(pose.Speed) > .0001)
                    return new(GearMode.Park, 0, steer, 1, "Остановка перед сменой направления");
                legs.Dequeue();
                continue;
            }
            if (Math.Abs(pose.SteeringDegrees - steer) > .01)
                return new(GearMode.Park, 0, steer, 1, $"Поворот колёс до {steer:F1}°");
            double speed = Math.Min(Math.Min(.85, input.Settings.MaxSpeed * (leg.Gear < 0 ? .5 : 1)),
                Math.Min(Math.Sqrt(4 * remaining), Math.Max(.035, remaining * 4)));
            return new(leg.Gear > 0 ? GearMode.Drive : GearMode.Reverse, speed, steer, 0,
                $"{(leg.Gear > 0 ? "Вперёд" : "Назад")} · {speed:F2} м/с · руль {steer:F1}°");
        }
        return Math.Abs(pose.SteeringDegrees) > .01 ? ControlCommand.Park("Выпрямление колёс") : null;
    }
}
