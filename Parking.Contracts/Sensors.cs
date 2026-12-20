namespace Parking.Contracts;

public record SensorPose(double X, double Y, double Range);

// Участок обследован по всей ширине полосы. Вне него данных нет.
public record LaneScan(Area Observed, Area[] Blocked);

public interface ISensorSystem
{
    IEnumerable<LaneScan> Scan(SensorPose sensor, Map world);
}
