using Parking.Logic.Analysis;
using Parking.Logic.Expert;
using Parking.Logic.Expert.Control;
using Parking.Logic.Expert.Inference;
using Parking.Logic.Expert.Knowledge;
using Parking.Logic.Expert.Planning;

namespace Parking.WinForms;

// Адаптер экспертной системы к интерфейсу: получает наблюдения от тех же
// анализаторов среды, что и обычный просмотр, но управляет автомобилем
// через кинематический исполнитель и показывает решения, правила и траекторию.
internal sealed class ExpertSource : Preview
{
    private const double MaxSubstep = 0.05;
    private ExpertSystem expert = new();
    private VehicleKinematics kinematics;
    private VehiclePose pose;
    private ExpertOutcome? outcome;
    private RoadReport? report;
    private LaneScan[][] lastScans = [];
    private readonly List<Body> extraBodies = [];
    private readonly List<ExpertObstacle> extraObstacles = [];
    private readonly List<PointF> travelled = [];
    private int nextExtra = 1;
    private double totalDistance;
    private double accelerationValue;

    public ExpertSource(Scenario input, ISensorSystem? scans = null, ITrafficPhysics? traffic = null)
        : base(input, scans, traffic)
    {
        pose = InitialPose();
        kinematics = new VehicleKinematics(pose, Wheelbase());
    }

    public override string Status => "Экспертная система";

    private double Wheelbase() => new ManoeuvrePlanner(scene.Start.Size, scene.Start.MaxSpeed).Wheelbase;

    private VehiclePose InitialPose()
    {
        var start = scene.Start;
        double heading = start.Direction switch
        {
            Heading.East => 0,
            Heading.South => 90,
            Heading.West => 180,
            Heading.North => -90,
            _ => 0
        };
        return new VehiclePose(start.X, start.Y, heading, 0, 0);
    }

    private void ResetExpert()
    {
        expert = new ExpertSystem();
        outcome = null;
        report = null;
        lastScans = [];
        travelled.Clear();
        totalDistance = 0;
        accelerationValue = 0;
    }

    public override void UpdateVehicle(Scenario next)
    {
        base.UpdateVehicle(next);
        pose = InitialPose();
        kinematics = new VehicleKinematics(pose, Wheelbase());
        ResetExpert();
    }

    public override Frame Sample(TimeSpan elapsed)
    {
        // Ползунок позиции перемещает автомобиль и перезапускает вывод с новой точки.
        if (Position is double position && double.IsFinite(position))
        {
            Position = null;
            pose = pose with { X = position, Y = scene.Start.Y, HeadingDegrees = InitialHeading(), Speed = 0, SteeringDegrees = 0 };
            kinematics = new VehicleKinematics(pose, Wheelbase());
            ResetExpert();
        }

        if (elapsed <= TimeSpan.Zero)
        {
            Evaluate();
            return BuildFrame(outcome?.Event);
        }

        var events = new List<string>();
        double remaining = elapsed.TotalSeconds;
        while (remaining > 1e-9)
        {
            double dt = Math.Min(MaxSubstep, remaining);
            remaining -= dt;
            if (outcome != null)
            {
                double before = pose.Speed;
                bool moving = outcome.Command.Gear != GearMode.Park && outcome.Command.Speed > 0;
                if (moving && travelled.Count == 0)
                    travelled.Add(new PointF((float)pose.X, (float)pose.Y));
                kinematics.Apply(outcome.Command, TimeSpan.FromSeconds(dt));
                pose = kinematics.Pose;
                totalDistance += Math.Abs(pose.Speed) * dt;
                double accel = (pose.Speed - before) / dt;
                accelerationValue = accel;
                if (moving)
                {
                    var last = travelled.Count > 0 ? travelled[^1] : new PointF((float)pose.X, (float)pose.Y);
                    if (Math.Abs(pose.X - last.X) + Math.Abs(pose.Y - last.Y) > 0.015)
                        travelled.Add(new PointF((float)pose.X, (float)pose.Y));
                }
            }
            if (road != null) road.Advance(TimeSpan.FromSeconds(dt));
            Evaluate();
            if (!string.IsNullOrEmpty(outcome?.Event)) events.Add(outcome!.Event!);
        }
        return BuildFrame(events.Count == 0 ? null : string.Join(" · ", events));
    }

    private double InitialHeading()
    {
        var start = scene.Start;
        return start.Direction switch
        {
            Heading.East => 0,
            Heading.South => 90,
            Heading.West => 180,
            Heading.North => -90,
            _ => 0
        };
    }

    private void Evaluate()
    {
        var sensorPose = new SensorPose(pose.X, pose.Y, scene.Start.SensorRange);
        LaneScan[][] scans;
        if (road != null)
        {
            scans = road.Scan(this, sensorPose);
        }
        else
        {
            scans = maps.Select(m => Scan(sensorPose, m).ToArray()).ToArray();
        }
        scans = WithExtras(scans);
        lastScans = scans;
        report = analyzer.Observe(pose.X, scene.Start.Size, scans);

        var bodies = WorldBodies();
        var obstacles = new List<ExpertObstacle>();
        foreach (var body in bodies)
            obstacles.Add(new ExpertObstacle(body.Id, body.Box));
        obstacles.AddRange(extraObstacles);

        var input = new ExpertInput(
            report,
            obstacles,
            pose,
            scene.Start,
            scene.Road.Length,
            scene.Road.Width,
            scene.Road.LaneWidth,
            scene.Road.Rows,
            CheckSpot);
        outcome = expert.Process(input);
    }

    // Фактические препятствия (перехват места, внезапный барьер) добавляются
    // и в наблюдения сканеров, и в список объектов для экспертной системы.
    private LaneScan[][] WithExtras(LaneScan[][] scans)
    {
        if (extraBodies.Count == 0) return scans;
        var lanes = maps.Select(m => m.Lane).ToArray();
        var result = new LaneScan[scans.Length][];
        for (int row = 0; row < scans.Length; row++)
        {
            var list = scans[row].ToList();
            var lane = lanes[row];
            foreach (var body in extraBodies)
            {
                var box = body.Box;
                if (!lane.Overlaps(box)) continue;
                double x = Math.Max(lane.X, box.X);
                double end = Math.Min(lane.X + lane.Width, box.X + box.Width);
                if (end - x <= 0.01) continue;
                var slice = new Area(x, lane.Y, end - x, lane.Height);
                list.Add(new LaneScan(slice, [slice]));
            }
            result[row] = list.ToArray();
        }
        return result;
    }

    private Body[] WorldBodies()
    {
        Body[] bodies;
        if (road == null)
        {
            bodies = scene.Objects ?? [];
        }
        else
        {
            var dynamicBodies = new List<Body>();
            foreach (var car in snapshot.Cars)
            {
                var body = initialBodies.TryGetValue(car.Id, out var original) && original.Box == car.Bounds
                    ? original with { Id = car.Id }
                    : Fleet.FromMap(car);
                dynamicBodies.Add(body);
            }
            for (int i = 0; i < snapshot.Obstacles.Length; i++)
            {
                var area = snapshot.Obstacles[i];
                dynamicBodies.Add(new Body($"O{i}", 0, 0, area.X + area.Width / 2, area.Y + area.Height / 2,
                    area.Width, area.Height, Barrier: true));
            }
            bodies = dynamicBodies.ToArray();
        }
        if (extraBodies.Count == 0) return bodies;
        return [.. bodies, .. extraBodies];
    }

    private Frame BuildFrame(string? eventText)
    {
        var now = outcome ?? throw new InvalidOperationException("Экспертная система ещё не рассчитала решение.");
        var bodies = WorldBodies();
        var driver = new Body("Я", scene.Model, scene.Tint, pose.X, pose.Y,
            scene.Start.Size.Length, scene.Start.Size.Width,
            Angle: pose.HeadingDegrees,
            Wheels: now.Command.SteeringDegrees,
            Brake: now.Command.Gear == GearMode.Park,
            Reverse: now.Command.Gear == GearMode.Reverse);

        var paths = new List<Route>();
        if (travelled.Count >= 2)
            paths.Add(new Route(travelled.ToArray(), false, false, false, []));
        if (now.Trajectory is { } trajectory)
        {
            bool unsafePath = now.GoalCode == "стоп_препятствие" || now.ObstacleNote != null;
            foreach (var segment in trajectory.Segments)
            {
                var points = segment.Points
                    .Where(p => p.Distance > now.Progress + 0.02)
                    .Select(p => new PointF((float)p.X, (float)p.Y))
                    .ToArray();
                if (points.Length >= 2)
                    paths.Add(new Route(points, true, segment.Gear == GearMode.Reverse, unsafePath, []));
            }
        }

        Body? finish = null;
        if (now.Trajectory is { } plan)
        {
            finish = new Body("Цель", scene.Model, scene.Tint, plan.FinishPose.X, plan.FinishPose.Y,
                scene.Start.Size.Length, scene.Start.Size.Width, Angle: plan.FinishPose.HeadingDegrees);
        }

        string direction = now.Command.Gear switch
        {
            GearMode.Drive => "Вперёд",
            GearMode.Reverse => "Назад",
            _ => "Стоянка"
        };
        int moving = bodies.Count(b => !b.Barrier && Math.Abs(b.Wheels) > 0.01);
        var observed = lastScans.SelectMany(row => row).Select(s => s.Observed).ToArray();
        var frame = new Frame(driver, bodies, report!, [], paths.ToArray(), [],
            Finish: finish,
            Expert: BuildDecision(now),
            Speed: Math.Abs(pose.Speed),
            Steering: now.Command.SteeringDegrees,
            Acceleration: accelerationValue,
            Distance: totalDistance,
            Closest: null,
            Moving: moving,
            Phase: now.Phase,
            Direction: direction,
            Event: eventText,
            Observed: observed);
        return frame;
    }

    private static Decision BuildDecision(ExpertOutcome now)
    {
        var facts = now.Facts.Select(f =>
            $"{(f.IsGiven ? "•" : "⇒")} {f.Display}  μ={f.Degree:F2}" + (f.RuleId == null ? "" : $"  [{f.RuleId}]")).ToArray();
        var rules = now.Applications
            .Where(a => a.Status == RuleApplicationStatus.Fired || a.Status == RuleApplicationStatus.RejectedByConflict)
            .Select(a => $"{a.RuleId} {a.RuleName} [{a.StatusText}]: {a.Instantiation}  μ={a.Degree:F2}")
            .ToArray();
        var membership = now.Membership.ToDictionary(m => m.Name, m => m.Degree);
        var candidates = now.Assessments.Select(a =>
            $"{a.Id}: {(a.Chosen ? "ВЫБРАНО" : a.PreviouslyChosen ? "прежняя цель" : "кандидат")} · " +
            $"свободно {a.Free:F2}, доступ {a.Access:F2}, габариты {a.Fit:F2}, запас {a.Room:F2}, " +
            $"пригодность {a.Suitability:F2}, предпочтительность {a.Preference:F2} — {a.Reason}").ToArray();
        return new Decision(
            now.Goal, now.Target?.Bounds, now.Reason, facts, rules, now.InferenceText,
            now.ManeuverText, now.CommandsText, now.Stop, now.Replan, now.Change, now.Result,
            membership, candidates);
    }

    // Внезапный барьер на планируемой траектории впереди автомобиля.
    public string? InjectObstacle()
    {
        if (outcome == null) Sample(TimeSpan.Zero);
        double distance = scene.Start.Size.Length / 2 + 1.0;
        double heading = pose.HeadingDegrees * Math.PI / 180.0;
        double x = pose.X + Math.Cos(heading) * distance;
        double y = pose.Y + Math.Sin(heading) * distance;
        double length = 0.9, width = 0.9;
        x = Math.Clamp(x, length / 2, scene.Road.Length - length / 2);
        y = Math.Clamp(y, width / 2, scene.Road.Width - width / 2);
        string id = "П" + nextExtra++;
        var body = new Body(id, 0, 0, x, y, length, width, Barrier: true);
        extraBodies.Add(body);
        extraObstacles.Add(new ExpertObstacle(id, new Area(x - length / 2, y - width / 2, length, width)));
        return $"Внезапное препятствие {id} перед автомобилем";
    }

    // Перехват выбранного места: другой автомобиль занимает цель эксперта.
    public string? InterceptSpot()
    {
        if (outcome == null || outcome.Target == null)
        {
            if (outcome == null) Sample(TimeSpan.Zero);
            if (outcome?.Target == null) return null;
        }
        var gap = outcome!.Target!.Bounds;
        double length = Math.Min(4.5, Math.Max(1.2, gap.Width - 0.35));
        double width = Math.Min(1.8, Math.Max(0.8, gap.Height - 0.35));
        double x = gap.X + gap.Width / 2, y = gap.Y + gap.Height / 2;
        string id = "З" + nextExtra++;
        var body = new Body(id, 3, 0x8597bc, x, y, length, width);
        extraBodies.Add(body);
        extraObstacles.Add(new ExpertObstacle(id, body.Box));
        return $"Место {outcome.TargetId} перехвачено автомобилем {id}";
    }

    public void ClearInjected()
    {
        extraBodies.Clear();
        extraObstacles.Clear();
    }

    public bool HasInjected => extraBodies.Count > 0;

    public ExpertOutcome? LastOutcome => outcome;

    public IReadOnlyList<SpotAssessment> Assessments => outcome?.Assessments ?? [];
}
