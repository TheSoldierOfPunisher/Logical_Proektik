using Parking.Contracts;

namespace Parking.Physics;

// Встречная полоса свободна от парковочных манёвров. На ней может идти
// сквозной транспорт одновременно с выездом или въездом у бордюра.
public sealed class OncomingTraffic(double length, double roadWidth, int seed)
{
    private readonly Random random = new(seed ^ 0x7f213);
    private VehiclePhysics? vehicle;
    private double cruise;
    private int number;
    public ParkedCar? Current { get; private set; }

    public void TryEnter(double probability, Area? driver, VehicleSize? filter = null)
    {
        if (vehicle != null || !TravelLanes.TwoWay(roadWidth) || length < 12 || probability <= 0 ||
            random.NextDouble() > 1 - Math.Pow(1 - probability, 5)) return;
        var size = filter ?? random.Next(4) switch
        {
            0 => new VehicleSize(2.2, .8, .3),
            1 => new VehicleSize(3.7, 1.7, .3),
            _ => new VehicleSize(4.6, 1.8, .3)
        };
        double y = TravelLanes.Center(roadWidth, west: true);
        if (driver is Area b && b.Y < y + size.Width / 2 + .3) return;
        cruise = 3.5 + 2 * random.NextDouble();
        double x = length + size.Length / 2 + .01;
        vehicle = new VehiclePhysics(new(size, x, y, Heading.West, 14, 5, cruise),
            new VehicleState { X = x, Y = y, Angle = 180, Speed = cruise });
        var pose = new TrafficPose(x, y, size.Length, size.Width, 180);
        Current = new ParkedCar($"Встречный-{++number}", pose.Bounds, pose);
    }

    public void Advance(TimeSpan elapsed, Area? driver)
    {
        if (vehicle == null || Current?.Pose is not TrafficPose pose) return;
        for (double t = elapsed.TotalSeconds; t > 1e-9; t -= .02)
        {
            double goal = cruise;
            if (driver is Area b && b.Y < pose.Y + pose.Width / 2 + .25 &&
                b.Y + b.Height > pose.Y - pose.Width / 2 - .25 && b.X < pose.X)
            {
                double free = pose.X - pose.Length / 2 - b.X - b.Width;
                goal = Math.Min(goal, Math.Sqrt(6 * Math.Max(0, free - .7)));
            }
            vehicle.ApplyCommand(new ControlCommand { TargetSpeed = goal });
            vehicle.Step(Math.Min(.02, t));
            var state = vehicle.State;
            var next = pose with { X = state.X, Brake = state.Acceleration < 0 || state.Speed == 0 };
            if (driver is Area obstacle && next.Bounds.Overlaps(obstacle))
            {
                vehicle = new VehiclePhysics(new(new(pose.Length, pose.Width, .3), pose.X, pose.Y,
                    Heading.West, 14, 5, cruise));
                pose = pose with { Brake = true };
                break;
            }
            pose = next;
            if (pose.X + pose.Length / 2 < 0)
            {
                vehicle = null;
                Current = null;
                return;
            }
        }
        Current = Current with { Bounds = pose.Bounds, Pose = pose };
    }
}
