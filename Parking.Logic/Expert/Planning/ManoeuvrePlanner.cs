using Parking.Contracts;
using Parking.Logic.Expert.Knowledge;

namespace Parking.Logic.Expert.Planning;

// Геометрический планировщик последовательности манёвров параллельной парковки.
// Строит траекторию из дуг заданного радиуса поворота и проверяет её достижимость.
public sealed class ManoeuvrePlanner
{
    public double Wheelbase { get; }
    public double CruiseSpeed { get; }
    public double SlowSpeed { get; }

    public ManoeuvrePlanner(VehicleSize size, double maxSpeed)
    {
        Wheelbase = Math.Max(0.5, size.Length * 0.6);
        CruiseSpeed = Math.Clamp(maxSpeed * 0.2, 0.3, 1.4);
        SlowSpeed = Math.Clamp(maxSpeed * 0.08, 0.15, 0.55);
    }

    public PlannedTrajectory Plan(VehiclePose pose, VehicleSettings settings, SpotTarget target,
        IReadOnlyList<ExpertObstacle>? obstacles = null)
    {
        var gap = target.Bounds;
        double targetY = gap.Y + gap.Height / 2;
        double approachY = settings.Y;
        if (approachY <= 0.05 || approachY >= gap.Y - 0.25)
            approachY = Math.Max(0.2, gap.Y - 1.5);
        double dY = targetY - approachY;
        double radius = Math.Max(0.8, settings.TurningRadius);
        if (dY > 0.05 && dY >= 3.95 * radius)
            radius = dY / 3.9;

        double centerX = gap.X + gap.Width / 2;
        if (obstacles == null || obstacles.Count == 0)
            return Build(pose, settings, target, centerX, approachY, radius);

        // Подбор безопасного положения в промежутке: при заезде кузов заметает
        // больше длины, чем занимает в финале, поэтому при тесных соседях
        // финальную точку смещаем от центра к корме (сначала назад, затем вперёд).
        double half = settings.Size.Length / 2;
        double minX = gap.X + half + 0.01, maxX = gap.X + gap.Width - half - 0.01;
        if (minX > maxX) minX = maxX = centerX;
        var candidates = new List<double> { Math.Clamp(centerX, minX, maxX) };
        for (int k = 1; k <= 16; k++)
        {
            double step = k * 0.05;
            if (centerX - step >= minX) candidates.Add(centerX - step);
            if (centerX + step <= maxX) candidates.Add(centerX + step);
        }
        PlannedTrajectory? best = null;
        int bestHits = int.MaxValue;
        foreach (double x in candidates)
        {
            var plan = Build(pose, settings, target, x, approachY, radius);
            int hits = CollisionCount(plan, settings.Size, obstacles);
            if (hits == 0) return plan;
            if (hits < bestHits)
            {
                bestHits = hits;
                best = plan;
            }
        }
        return best ?? Build(pose, settings, target, centerX, approachY, radius);
    }

    private static int CollisionCount(PlannedTrajectory plan, VehicleSize size,
        IReadOnlyList<ExpertObstacle> obstacles)
    {
        var rects = obstacles.Select(o => Geometry.RectCorners(o.Bounds)).ToArray();
        int hits = 0;
        foreach (var point in plan.Points)
        {
            var corners = Geometry.Corners(point.X, point.Y, size.Length, size.Width, point.HeadingDegrees);
            for (int i = 0; i < rects.Length; i++)
            {
                if (!Geometry.PolygonsIntersect(corners, rects[i])) continue;
                hits++;
                break;
            }
        }
        return hits;
    }

    private PlannedTrajectory Build(VehiclePose pose, VehicleSettings settings, SpotTarget target,
        double targetX, double approachY, double radius)
    {
        var gap = target.Bounds;
        double targetY = gap.Y + gap.Height / 2;
        double dY = targetY - approachY;

        var points = new List<PathPoint>();
        var segments = new List<ManoeuvreSegment>();
        double cursor = 0;

        void AddSegment(string code, GearMode gear, double? steering, double speed, List<PathPoint> raw)
        {
            if (raw.Count == 0) return;
            var startDist = cursor;
            var adjusted = new List<PathPoint>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                var p = raw[i];
                adjusted.Add(p with { Distance = cursor, Stage = code, Gear = gear,
                    SteeringDegrees = steering ?? p.SteeringDegrees, Speed = speed });
            }
            if (adjusted.Count > 0)
            {
                var first = adjusted[0];
                adjusted[0] = first with { Distance = startDist };
                double running = startDist;
                for (int i = 1; i < adjusted.Count; i++)
                {
                    running += Geometry.Distance(adjusted[i - 1].X, adjusted[i - 1].Y, adjusted[i].X, adjusted[i].Y);
                    adjusted[i] = adjusted[i] with { Distance = running };
                }
                cursor = running;
            }
            points.AddRange(adjusted);
            segments.Add(new ManoeuvreSegment(code, ManoeuvreText.Title(code), gear,
                steering ?? adjusted.Average(p => p.SteeringDegrees), speed, startDist, cursor, adjusted));
        }

        double SteeringForRadius() => Geometry.Deg(Math.Atan(Wheelbase / radius));
        double deltaMax = SteeringForRadius();

        bool aligned = Math.Abs(Geometry.NormalizeDegrees(pose.HeadingDegrees)) < 2.5 &&
                       Math.Abs(pose.Y - approachY) < 0.12;
        double arcShift = dY > 0.05 ? 2 * radius * Math.Sin(Math.Acos(Math.Clamp(1 - dY / (2 * radius), -1, 1))) : 0;
        double startX = targetX + arcShift;
        double startY = approachY;

        // 1. Подъезд к точке начала заезда.
        double approachDist = Geometry.Distance(pose.X, pose.Y, startX, startY);
        if (approachDist > 0.04 || Math.Abs(Geometry.NormalizeDegrees(pose.HeadingDegrees)) > 1.0)
        {
            if (aligned && Math.Abs(pose.X - startX) > 0.015)
            {
                var gear = startX >= pose.X ? GearMode.Drive : GearMode.Reverse;
                double speed = gear == GearMode.Drive ? CruiseSpeed : SlowSpeed;
                int steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(startX - pose.X) / 0.15));
                var raw = new List<PathPoint>();
                for (int i = 0; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    raw.Add(new PathPoint(pose.X + (startX - pose.X) * t, approachY, 0, 0,
                        gear, "", 0, speed));
                }
                AddSegment(gear == GearMode.Drive ? "подъезд_вперёд" : "подъезд_назад", gear, null, speed, raw);
            }
            else
            {
                // Восстановление из произвольного положения: кубическая кривая Безье.
                var p0 = new PointD(pose.X, pose.Y);
                var p3 = new PointD(startX, startY);
                var headingVec = new PointD(Math.Cos(Geometry.Rad(pose.HeadingDegrees)), Math.Sin(Geometry.Rad(pose.HeadingDegrees)));
                double dir = (p3.X - p0.X) * headingVec.X + (p3.Y - p0.Y) * headingVec.Y;
                var gear = dir >= -0.2 ? GearMode.Drive : GearMode.Reverse;
                var startTangent = gear == GearMode.Drive ? headingVec : headingVec * -1;
                var endTangent = gear == GearMode.Drive ? new PointD(1, 0) : new PointD(-1, 0);
                double control = Math.Max(1.5, approachDist * 0.35);
                var p1 = p0 + startTangent * control;
                var p2 = p3 - endTangent * control;
                int steps = Math.Max(10, (int)Math.Ceiling(approachDist / 0.12));
                var raw = new List<PathPoint>();
                double speed = Math.Min(CruiseSpeed, Math.Max(0.2, SlowSpeed * 1.5));
                for (int i = 0; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    double u = 1 - t;
                    var pt = p0 * (u * u * u) + p1 * (3 * u * u * t) + p2 * (3 * u * t * t) + p3 * (t * t * t);
                    var tan = (p1 - p0) * (3 * u * u) + (p2 - p1) * (6 * u * t) + (p3 - p2) * (3 * t * t);
                    double tangentAngle = Geometry.Deg(Math.Atan2(tan.Y, tan.X));
                    double heading = gear == GearMode.Drive ? tangentAngle : Geometry.NormalizeDegrees(tangentAngle + 180);
                    raw.Add(new PathPoint(pt.X, pt.Y, heading, 0, gear, "", 0, speed));
                }
                // steering by curvature
                for (int i = 0; i < raw.Count; i++)
                {
                    var prev = raw[Math.Max(0, i - 1)];
                    var next = raw[Math.Min(raw.Count - 1, i + 1)];
                    double ds = Geometry.Distance(prev.X, prev.Y, next.X, next.Y);
                    double dh = Geometry.Rad(Geometry.NormalizeDegrees(next.HeadingDegrees - prev.HeadingDegrees));
                    double curvature = ds > 1e-6 ? dh / ds : 0;
                    double steer = Geometry.Deg(Math.Atan(Wheelbase * curvature));
                    raw[i] = raw[i] with { SteeringDegrees = Math.Clamp(steer, -deltaMax * 1.1, deltaMax * 1.1) };
                }
                AddSegment(gear == GearMode.Drive ? "подъезд_вперёд" : "подъезд_назад", gear, null, speed, raw);
            }
        }

        double entryStartDistance = cursor;
        double firstArcEndDistance = entryStartDistance;
        double alpha = dY > 0.05 ? Math.Acos(Math.Clamp(1 - dY / (2 * radius), -1, 1)) : 0;

        if (alpha > 1e-4)
        {
            // 2. Первая дуга заднего хода: руль вправо, курс 0 → −α.
            int arc1Steps = Math.Max(6, (int)Math.Ceiling(radius * alpha / 0.12));
            var arc1 = new List<PathPoint>();
            for (int i = 0; i <= arc1Steps; i++)
            {
                double theta = -alpha * i / arc1Steps;
                double x = startX + radius * Math.Sin(theta);
                double y = startY + radius * (1 - Math.Cos(theta));
                arc1.Add(new PathPoint(x, y, Geometry.Deg(theta), deltaMax, GearMode.Reverse, "", 0, SlowSpeed));
            }
            AddSegment("заезд_вправо", GearMode.Reverse, deltaMax, SlowSpeed, arc1);
            firstArcEndDistance = cursor;

            // 3. Вторая дуга заднего хода: руль влево, курс −α → 0.
            double xSwitch = startX - radius * Math.Sin(alpha);
            double ySwitch = startY + radius * (1 - Math.Cos(alpha));
            int arc2Steps = Math.Max(6, (int)Math.Ceiling(radius * alpha / 0.12));
            var arc2 = new List<PathPoint>();
            for (int i = 0; i <= arc2Steps; i++)
            {
                double phi = -alpha + alpha * i / arc2Steps;
                double x = xSwitch - radius * (Math.Sin(phi) + Math.Sin(alpha));
                double y = ySwitch + radius * (Math.Cos(phi) - Math.Cos(alpha));
                arc2.Add(new PathPoint(x, y, Geometry.Deg(phi), -deltaMax, GearMode.Reverse, "", 0, SlowSpeed));
            }
            AddSegment("выравнивание_влево", GearMode.Reverse, -deltaMax, SlowSpeed, arc2);
        }
        else
        {
            // Место уже на уровне автомобиля — короткая доводка по прямой.
            var gear = targetX >= pose.X ? GearMode.Drive : GearMode.Reverse;
            var raw = new List<PathPoint>
            {
                new(pose.X, approachY, 0, 0, gear, "", 0, SlowSpeed),
                new(targetX, targetY, 0, 0, gear, "", 0, SlowSpeed)
            };
            AddSegment(gear == GearMode.Drive ? "подъезд_вперёд" : "подъезд_назад", gear, null, SlowSpeed, raw);
            firstArcEndDistance = cursor;
        }

        if (points.Count == 0)
        {
            points.Add(new PathPoint(pose.X, pose.Y, pose.HeadingDegrees, 0, GearMode.Park, "остановка", 0, 0));
        }

        var finish = new VehiclePose(targetX, targetY, 0);
        string code = "параллельная_парковка";
        string title = alpha > 1e-4
            ? "Подъезд к точке старта → задний ход с рулём вправо → выравнивание рулём влево → остановка"
            : "Доводка до места → остановка";
        return new PlannedTrajectory(code, title, points, segments, entryStartDistance,
            firstArcEndDistance, new PointD(startX, startY), finish);
    }

    public static PointD[] Footprint(VehiclePose pose, VehicleSize size) =>
        Geometry.Corners(pose.X, pose.Y, size.Length, size.Width, pose.HeadingDegrees);
}
