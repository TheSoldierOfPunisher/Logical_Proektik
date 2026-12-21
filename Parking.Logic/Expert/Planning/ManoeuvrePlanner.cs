using Parking.Contracts;
using Parking.Logic.Expert.Knowledge;

namespace Parking.Logic.Expert.Planning;

// Геометрические границы карты: длина улицы, ширина проезжей части и общая
// глубина вместе с парковочными рядами. Планировщик не выпускает кузов за них.
public sealed record PlanBounds(double Length, double RoadWidth, double TotalHeight);

// Геометрический планировщик последовательности манёвров параллельной парковки.
// Строит траекторию из дуг заданного радиуса поворота и проверяет её достижимость.
public sealed class ManoeuvrePlanner
{
    private const double MaxSteerDegrees = 70.0;
    private const double RoadTolerance = 0.03;
    private const double WorldTolerance = .001;

    public double Wheelbase { get; }
    public double CruiseSpeed { get; }
    public double SlowSpeed { get; }

    public ManoeuvrePlanner(VehicleSize size, double maxSpeed)
    {
        Wheelbase = Math.Max(0.5, size.Length * 0.6);
        CruiseSpeed = Math.Min(maxSpeed, Math.Clamp(maxSpeed * 0.6, 0.3, 4.2));
        SlowSpeed = Math.Min(maxSpeed * 0.5, Math.Clamp(maxSpeed * 0.08, 0.15, 0.55));
    }

    private static double ParkingY(SpotTarget target, VehicleSize size)
    {
        var gap = target.Bounds;
        double offset = Math.Min(target.Row == 2 ? .23 : .15, Math.Max(0, (gap.Height - size.Width) / 3));
        double y = gap.Y + gap.Height / 2 - offset;
        return size.Width >= 2 ? Math.Min(y, gap.Y + size.Width / 2 + .11) : y;
    }

    public PlannedTrajectory Plan(VehiclePose pose, VehicleSettings settings, SpotTarget target,
        IReadOnlyList<ExpertObstacle>? obstacles = null, PlanBounds? bounds = null)
    {
        var gap = target.Bounds;
        double targetY = ParkingY(target, settings.Size);
        double approachY = settings.Y;
        if (approachY <= 0.05 || approachY >= gap.Y - 0.25)
            approachY = Math.Max(0.2, gap.Y - 1.5);
        double dY = targetY - approachY;

        // Дуги должны помещать кузов в ряд и не требовать руля больше допустимого.
        double minRadius = Wheelbase / Math.Tan(Geometry.Rad(68.0));
        double radius = Math.Max(0.8, settings.TurningRadius * (target.Row == 2 ? 1.4 : 1));
        if (dY > 0.05 && dY > 1.9 * radius) radius = dY / 1.9;
        radius = Math.Max(radius, minRadius);
        if (settings.Size.Width >= 2)
        {
            // На выходе из дуги дальний угол не должен заходить за бордюр.
            double clearance = gap.Y + gap.Height - targetY - settings.Size.Width / 2 - .055;
            if (clearance > 0)
                radius = Math.Max(radius, (Math.Pow(settings.Size.Length / 2, 2) - clearance * clearance)
                    / (2 * clearance) - settings.Size.Width / 2);
        }
        if (dY > 0.05 && dY > 1.9 * radius) radius = dY / 1.9;

        // При подъезде с дальней полосы внешний угол на первой дуге
        // должен оставаться в пределах дороги даже у длинного автомобиля.
        double outerRoom = approachY - settings.Size.Width / 2 - .025;
        if (outerRoom > 0 && bounds != null && approachY < bounds.RoadWidth / 2)
            radius = Math.Max(radius, (Math.Pow(settings.Size.Length / 2, 2) - outerRoom * outerRoom)
                / (2 * outerRoom) - settings.Size.Width / 2);
        double centerX = gap.X + gap.Width / 2;
        double half = settings.Size.Length / 2;
        double arcShift = dY > 0.05
            ? 2 * radius * Math.Sin(Math.Acos(Math.Clamp(1 - dY / (2 * radius), -1, 1)))
            : 0;
        double minX = gap.X + half + 0.01, maxX = gap.X + gap.Width - half - 0.01;
        if (minX > maxX) minX = maxX = centerX;

        // Точка старта тоже должна лежать в пределах улицы.
        double feasibleMinX = minX, feasibleMaxX = maxX;
        if (bounds != null)
        {
            feasibleMinX = Math.Max(minX, half - arcShift + 0.01);
            feasibleMaxX = Math.Min(maxX, bounds.Length - half - arcShift - 0.01);
            if (feasibleMinX > feasibleMaxX)
                feasibleMinX = feasibleMaxX = Math.Clamp(centerX, minX, maxX);
        }

        var obstacleList = obstacles ?? Array.Empty<ExpertObstacle>();
        var seen = new HashSet<long>();
        PlannedTrajectory? clean = null, bestFeasible = null, bestInfeasible = null;
        int bestHits = int.MaxValue, bestHard = int.MaxValue;

        void Try(double x)
        {
            double cx = Math.Clamp(x, feasibleMinX, feasibleMaxX);
            long key = (long)Math.Round(cx * 1000);
            if (!seen.Add(key)) return;
            var plan = Build(pose, settings, target, cx, approachY, radius, bounds);
            int hard = HardViolationCount(plan, settings.Size, bounds);
            int hits = CollisionCount(plan, settings.Size, obstacleList);
            if (hard == 0)
            {
                if (hits < bestHits)
                {
                    bestHits = hits;
                    bestFeasible = plan with { Feasible = true, CollisionFree = hits == 0 };
                }
                if (hits == 0) clean = plan with { Feasible = true };
                return;
            }
            if (hard < bestHard)
            {
                bestHard = hard;
                bestInfeasible = plan with { Feasible = false, CollisionFree = hits == 0 };
            }
        }

        // Сначала ищем безопасное положение около центра промежутка, затем — по всему промежутку.
        Try(centerX);
        if (clean == null)
        {
            for (int k = 1; k <= 16; k++)
            {
                double step = k * 0.05;
                Try(centerX - step); if (clean != null) break;
                Try(centerX + step); if (clean != null) break;
            }
        }
        if (clean == null)
        {
            double span = feasibleMaxX - feasibleMinX;
            int count = Math.Max(1, (int)Math.Ceiling(span / 0.25));
            for (int k = 1; k <= count; k++)
            {
                Try(feasibleMinX + span * k / count);
                if (clean != null) break;
            }
        }
        // В тесном проёме передний угол задевает соседнюю машину на второй дуге.
        // Заканчиваем задний ход под углом и доворачиваем передним ходом.
        if (clean == null && target.Row == 1 && dY > 0.05 && gap.Height >= settings.Size.Width + 0.065)
        {
            double run = Math.Min(radius * 0.20, gap.Width - settings.Size.Length - settings.Size.EndMargin - 0.20);
            for (; run > 0.1 && run + 0.18 >= settings.Size.EndMargin; run -= .05)
            {
                double finish = gap.X + half + 0.18 + run;
                var compact = Build(pose, settings, target, finish, approachY, radius, bounds, run);
                if (HardViolationCount(compact, settings.Size, bounds) == 0 &&
                    CollisionCount(compact, settings.Size, obstacleList) == 0)
                    return compact with { Feasible = true, CollisionFree = true };
            }
        }
        // У конца улицы может не хватить длины для старта задним ходом.
        // В этом случае проверяем зеркальный манёвр передним ходом.
        if (clean == null && bounds != null && dY > .05 &&
            maxX + arcShift + half > bounds.Length)
        {
            double from = minX;
            double to = maxX - (target.Row == 2 ? .14 : Math.Max(.35, settings.Size.EndMargin + .25));
            for (double finish = to; finish >= from; finish -= .15)
            {
                var drive = Build(pose, settings, target, finish, approachY, settings.Size.Width >= 2 || approachY < bounds.RoadWidth / 2 ? radius : settings.TurningRadius, bounds, driveIn: true);
                if (HardViolationCount(drive, settings.Size, bounds) == 0 &&
                    CollisionCount(drive, settings.Size, obstacleList) == 0) return drive;
            }
        }
        if (clean != null) return clean;
        if (bestFeasible != null) return bestFeasible;
        if (bestInfeasible != null) return bestInfeasible;
        var fallback = Build(pose, settings, target,
            Math.Clamp(centerX, feasibleMinX, feasibleMaxX), approachY, radius, bounds);
        return fallback with { Feasible = false, CollisionFree = false };
    }

    private static int HardViolationCount(PlannedTrajectory plan, VehicleSize size, PlanBounds? bounds)
    {
        int violations = 0;
        foreach (var point in plan.Points)
        {
            if (Math.Abs(point.SteeringDegrees) > MaxSteerDegrees + 0.6) violations += 2;
            if (bounds == null) continue;
            var corners = Geometry.Corners(point.X, point.Y, size.Length, size.Width, point.HeadingDegrees);
            bool insideWorld = corners.All(c =>
                c.X >= 0 && c.X <= bounds.Length &&
                c.Y >= -WorldTolerance && c.Y <= bounds.TotalHeight + WorldTolerance);
            if (!insideWorld) violations += 4;
            if (point.Stage is "подъезд_вперёд" or "подъезд_назад")
            {
                bool insideRoad = corners.All(c =>
                    c.X >= -RoadTolerance && c.X <= bounds.Length + RoadTolerance &&
                    c.Y >= -RoadTolerance && c.Y <= bounds.RoadWidth + RoadTolerance);
                if (!insideRoad) violations += 4;
            }
        }
        return violations;
    }

    internal static int CollisionCount(PlannedTrajectory plan, VehicleSize size,
        IReadOnlyList<ExpertObstacle> obstacles, double from = 0)
    {
        if (obstacles.Count == 0) return 0;
        var rects = obstacles.Select(o => Geometry.RectCorners(o.Bounds)).ToArray();
        int hits = 0;
        double padding = size.Width >= 2 || Math.Abs(plan.FinishPose.Y - plan.StartPose.Y) > 8 ? .05 : 0;
        foreach (var point in plan.Points)
        {
            if (point.Distance < from) continue;
            // Запас на отклонение углов широкого кузова между отсчётами дуги.
            var corners = Geometry.Corners(point.X, point.Y, size.Length + 2 * padding,
                size.Width + 2 * padding, point.HeadingDegrees);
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
        double targetX, double approachY, double radius, PlanBounds? bounds, double forwardRun = 0, bool driveIn = false)
    {
        var gap = target.Bounds;
        double targetY = ParkingY(target, settings.Size);
        if (driveIn && target.Row == 2) targetY = gap.Y + settings.Size.Width / 2 + .08;
        if (forwardRun > 0)
            targetY = gap.Y + settings.Size.Width / 2 + 0.065;
        double beta = Math.Asin(forwardRun / radius);
        // Последняя дуга проходит в обратном направлении с противоположным рулём.
        double dY = targetY - approachY + 2 * radius * (1 - Math.Cos(beta));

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
                adjusted.Add(p with
                {
                    Distance = cursor, Stage = code, Gear = gear,
                    SteeringDegrees = steering ?? p.SteeringDegrees, Speed = speed
                });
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

        double heading = Geometry.NormalizeDegrees(pose.HeadingDegrees);
        bool aligned = Math.Abs(heading) < 2.5 && Math.Abs(pose.Y - approachY) < 0.05;
        double arcShift = dY > 0.05
            ? 2 * radius * Math.Sin(Math.Acos(Math.Clamp(1 - dY / (2 * radius), -1, 1)))
            : 0;
        double sign = driveIn ? -1 : 1;
        double startX = targetX + sign * arcShift - 2 * forwardRun;
        double startY = approachY;

        // 1. Подъезд к точке начала заезда.
        double approachDist = Geometry.Distance(pose.X, pose.Y, startX, startY);
        bool atStartAligned = approachDist <= 0.06 && Math.Abs(heading) <= 6.0;
        if (!atStartAligned && (approachDist > 0.04 || Math.Abs(heading) > 1.0))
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
                // Восстановление из произвольного положения: подбираем допустимую
                // кривую Безье, которая не выходит кузовом за проезжую часть.
                var (raw, gear) = BuildRecoveryApproach(pose, startX, startY, settings.Size,
                    deltaMax, bounds);
                double speed = gear == GearMode.Drive ? CruiseSpeed : Math.Min(CruiseSpeed, Math.Max(0.2, SlowSpeed * 1.5));
                AddSegment(gear == GearMode.Drive ? "подъезд_вперёд" : "подъезд_назад", gear, null, speed, raw);
            }
        }

        double entryStartDistance = cursor;
        double firstArcEndDistance = entryStartDistance;
        double alpha = dY > 0.05 ? Math.Acos(Math.Clamp(1 - dY / (2 * radius), -1, 1)) : 0;

        if (alpha > 1e-4)
        {
            var entryGear = driveIn ? GearMode.Drive : GearMode.Reverse;
            double arcStep = forwardRun > 0 || driveIn ? 0.035 : 0.12;
            int arc1Steps = Math.Max(6, (int)Math.Ceiling(radius * alpha / arcStep));
            var arc1 = new List<PathPoint>();
            for (int i = 0; i <= arc1Steps; i++)
            {
                double theta = -alpha * i / arc1Steps;
                double x = startX + sign * radius * Math.Sin(theta);
                double y = startY + radius * (1 - Math.Cos(theta));
                arc1.Add(new PathPoint(x, y, sign * Geometry.Deg(theta), deltaMax, entryGear, "", 0, SlowSpeed));
            }
            AddSegment(driveIn ? "вперёд_вправо" : "заезд_вправо", entryGear, deltaMax, SlowSpeed, arc1);
            firstArcEndDistance = cursor;

            // На второй дуге возвращаем курс к направлению ряда.
            double xSwitch = startX - sign * radius * Math.Sin(alpha);
            double ySwitch = startY + radius * (1 - Math.Cos(alpha));
            int arc2Steps = Math.Max(6, (int)Math.Ceiling(radius * alpha / arcStep));
            var arc2 = new List<PathPoint>();
            for (int i = 0; i <= arc2Steps; i++)
            {
                double phi = -alpha + (alpha - beta) * i / arc2Steps;
                double x = xSwitch - sign * radius * (Math.Sin(phi) + Math.Sin(alpha));
                double y = ySwitch + radius * (Math.Cos(phi) - Math.Cos(alpha));
                arc2.Add(new PathPoint(x, y, sign * Geometry.Deg(phi), -deltaMax, entryGear, "", 0, SlowSpeed));
            }
            AddSegment(driveIn ? "вперёд_влево" : "выравнивание_влево", entryGear, -deltaMax, SlowSpeed, arc2);
            if (forwardRun > 0)
            {
                int steps = (int)Math.Ceiling(radius * beta / 0.04);
                var forward = new List<PathPoint>();
                for (int i = 0; i <= steps; i++)
                {
                    double phi = beta * ((double)i / steps - 1);
                    forward.Add(new PathPoint(targetX + radius * Math.Sin(phi),
                        targetY + radius * (1 - Math.Cos(phi)), Geometry.Deg(phi),
                        deltaMax, GearMode.Drive, "", 0, SlowSpeed));
                }
                AddSegment("коррекция_в_месте", GearMode.Drive, deltaMax, SlowSpeed, forward);
            }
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
        string title = driveIn ? "Подъезд → заезд передним ходом → выравнивание → остановка" : alpha > 1e-4
            ? "Подъезд к точке старта → задний ход с рулём вправо → выравнивание рулём влево" +
              (forwardRun > 0 ? " → доводка вперёд" : "") + " → остановка"
            : "Доводка до места → остановка";
        return new PlannedTrajectory(code, title, points, segments, entryStartDistance,
            firstArcEndDistance, new PointD(startX, startY), finish);
    }

    private (List<PathPoint> Points, GearMode Gear) BuildRecoveryApproach(VehiclePose pose,
        double startX, double startY, VehicleSize size, double deltaMax, PlanBounds? bounds)
    {
        var p0 = new PointD(pose.X, pose.Y);
        var p3 = new PointD(startX, startY);
        double headingRad = Geometry.Rad(pose.HeadingDegrees);
        var headingVec = new PointD(Math.Cos(headingRad), Math.Sin(headingRad));
        double dir = (p3.X - p0.X) * headingVec.X + (p3.Y - p0.Y) * headingVec.Y;
        GearMode[] gears = dir >= -0.2
            ? [GearMode.Drive, GearMode.Reverse]
            : [GearMode.Reverse, GearMode.Drive];
        double approachDist = Geometry.Distance(pose.X, pose.Y, startX, startY);
        double[] controls =
        [
            Math.Max(0.35, approachDist * 0.25),
            Math.Max(0.60, approachDist * 0.45),
            Math.Max(1.00, approachDist * 0.70),
            Math.Max(1.50, approachDist * 1.00)
        ];

        List<PathPoint>? best = null;
        GearMode bestGear = gears[0];
        double bestCurvature = double.PositiveInfinity;
        double steerLimit = Math.Min(MaxSteerDegrees, deltaMax * 1.05 + 0.5);

        foreach (var gear in gears)
        {
            foreach (double c1 in controls)
            {
                foreach (double c2 in controls)
                {
                    var curve = SampleBezier(pose, startX, startY, gear, c1, c2, size,
                        bounds, out double maxSteer, out bool inside);
                    if (curve == null || !inside || maxSteer > steerLimit) continue;
                    if (maxSteer < bestCurvature)
                    {
                        bestCurvature = maxSteer;
                        best = curve;
                        bestGear = gear;
                    }
                }
            }
        }
        if (best != null) return (best, bestGear);

        // Если идеальной кривой нет, возвращаем ближайший вариант; планировщик
        // пометит такой план как недопустимый и автомобиль останется на тормозе.
        double fallbackControl = Math.Max(1.5, approachDist * 0.35);
        var fallback = SampleBezier(pose, startX, startY, gears[0], fallbackControl, fallbackControl,
            size, bounds, out _, out _);
        fallback ??= [new PathPoint(pose.X, pose.Y, pose.HeadingDegrees, 0, gears[0], "", 0, SlowSpeed)];
        return (fallback, gears[0]);
    }

    private List<PathPoint>? SampleBezier(VehiclePose pose, double startX, double startY,
        GearMode gear, double c1, double c2, VehicleSize size, PlanBounds? bounds,
        out double maxSteer, out bool insideRoad)
    {
        maxSteer = double.PositiveInfinity;
        insideRoad = true;
        var p0 = new PointD(pose.X, pose.Y);
        var p3 = new PointD(startX, startY);
        double headingRad = Geometry.Rad(pose.HeadingDegrees);
        var headingVec = new PointD(Math.Cos(headingRad), Math.Sin(headingRad));
        var startTangent = gear == GearMode.Drive ? headingVec : headingVec * -1;
        var endTangent = gear == GearMode.Drive ? new PointD(1, 0) : new PointD(-1, 0);
        var p1 = p0 + startTangent * c1;
        var p2 = p3 - endTangent * c2;
        double distance = Geometry.Distance(pose.X, pose.Y, startX, startY);
        int steps = Math.Max(10, (int)Math.Ceiling(distance / 0.12));
        var raw = new List<PathPoint>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            double u = 1 - t;
            var pt = p0 * (u * u * u) + p1 * (3 * u * u * t) + p2 * (3 * u * t * t) + p3 * (t * t * t);
            var tan = (p1 - p0) * (3 * u * u) + (p2 - p1) * (6 * u * t) + (p3 - p2) * (3 * t * t);
            if (tan.X * tan.X + tan.Y * tan.Y < 1e-12) return null;
            double tangentAngle = Geometry.Deg(Math.Atan2(tan.Y, tan.X));
            double pointHeading = gear == GearMode.Drive
                ? tangentAngle
                : Geometry.NormalizeDegrees(tangentAngle + 180);
            raw.Add(new PathPoint(pt.X, pt.Y, pointHeading, 0, gear, "", 0, SlowSpeed));
        }

        double max = 0;
        for (int i = 0; i < raw.Count; i++)
        {
            var prev = raw[Math.Max(0, i - 1)];
            var next = raw[Math.Min(raw.Count - 1, i + 1)];
            double ds = Geometry.Distance(prev.X, prev.Y, next.X, next.Y);
            double dh = Geometry.Rad(Geometry.NormalizeDegrees(next.HeadingDegrees - prev.HeadingDegrees));
            double curvature = ds > 1e-6 ? dh / ds : 0;
            double steer = Geometry.Deg(Math.Atan(Wheelbase * curvature));
            if (gear == GearMode.Reverse) steer = -steer;
            max = Math.Max(max, Math.Abs(steer));
            raw[i] = raw[i] with { SteeringDegrees = Math.Clamp(steer, -MaxSteerDegrees, MaxSteerDegrees) };
            if (bounds != null)
            {
                var corners = Geometry.Corners(raw[i].X, raw[i].Y, size.Length, size.Width,
                    raw[i].HeadingDegrees);
                insideRoad &= corners.All(c =>
                    c.X >= -RoadTolerance && c.X <= bounds.Length + RoadTolerance &&
                    c.Y >= -RoadTolerance && c.Y <= bounds.RoadWidth + RoadTolerance);
            }
        }
        maxSteer = max;
        return raw;
    }

    public static PointD[] Footprint(VehiclePose pose, VehicleSize size) =>
        Geometry.Corners(pose.X, pose.Y, size.Length, size.Width, pose.HeadingDegrees);
}
