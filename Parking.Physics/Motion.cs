namespace Parking.Physics;

// Метры, секунды, курс по часовой стрелке. Общая модель для водителя и трафика.
internal static class Motion
{
    internal const double Acceleration = 2.0;
    internal const double Braking = 4.0;

    internal static (double Speed, double Distance) AdvanceSpeed(double speed, double goal,
        double dt, double acceleration = Acceleration)
    {
        // Перед сменой направления останавливаемся. Остаток шага проходим
        // с постоянной скоростью, если успели достичь заданной скорости.
        if (goal * speed < 0) goal = 0;
        double rate = Math.Abs(goal) < Math.Abs(speed) ? Braking : Math.Min(acceleration, Acceleration);
        if (rate == 0 || goal == speed) return (speed, speed * dt);
        double time = Math.Min(dt, Math.Abs(goal - speed) / rate);
        double next = Math.Abs(goal - speed) <= rate * dt ? goal : speed + Math.Sign(goal - speed) * rate * time;
        return (next, (speed + next) * time / 2 + next * (dt - time));
    }

    // Точное интегрирование прямой или окружности при неизменном угле колёс.
    internal static (double X, double Y, double Heading) Arc(double x, double y, double heading,
        double distance, double curvature)
    {
        double turn = distance * curvature;
        double mid = heading * Math.PI / 180 + turn / 2;
        double chord = Math.Abs(curvature) < 1e-10 ? distance : 2 * Math.Sin(turn / 2) / curvature;
        return (x + chord * Math.Cos(mid), y + chord * Math.Sin(mid), heading + turn * 180 / Math.PI);
    }
}
