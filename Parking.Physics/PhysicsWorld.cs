namespace Parking.Physics;

public sealed class PhysicsWorld
{
    private const double FixedDt = 1.0 / 60.0;
    private double _accumulator;

    private readonly Dictionary<string, VehiclePhysics> _vehicles = new();
    private readonly Dictionary<string, ControlCommand> _commands = new();
    private readonly TrafficPhysics _traffic;

    public PhysicsWorld(TrafficPhysics? traffic = null) => _traffic = traffic ?? new TrafficPhysics();

    public TrafficPhysics Traffic => _traffic;

    public void AddVehicle(string id, VehiclePhysics v) => _vehicles[id] = v;
    public void SetCommand(string id, ControlCommand c) => _commands[id] = c;
    public VehicleState? GetState(string id) => _vehicles.TryGetValue(id, out var v) ? v.State : null;

    public void Update(double realDeltaSeconds)
    {
        _accumulator += realDeltaSeconds;
        while (_accumulator >= FixedDt)
        {
            foreach (var kvp in _vehicles)
            {
                if (_commands.TryGetValue(kvp.Key, out var cmd))
                    kvp.Value.ApplyCommand(cmd);
                kvp.Value.Step(FixedDt);
            }
            _accumulator -= FixedDt;
        }
    }
}