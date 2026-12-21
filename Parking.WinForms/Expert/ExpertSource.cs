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
    private readonly Dictionary<string, ExpertObstacle> lastVisible = new();
    private double lastObservationTime = -1;
    private LaneScan[][] lastScans = [];
    private readonly List<Body> extraBodies = [];
    private readonly List<PointF> travelled = [];
    private int nextExtra = 1;
    private double totalDistance;
    private double accelerationValue;
    private bool safetyStop;
    private bool searchExhausted;
    private double scenarioTime;
    private double nextScriptAttempt = 0.5;
    private bool scriptStarted, scriptFinished;
    private bool Finished => outcome?.Completed == true || searchExhausted;

    public ExpertSource(Scenario input, ISensorSystem? scans = null, ITrafficPhysics? traffic = null)
        : base(input, scans, traffic ?? new Parking.Physics.TrafficPhysics(
            input.Script == ScenarioEvent.Intercept ? 6.5 : 2.5))
    {
        pose = InitialPose();
        kinematics = new VehicleKinematics(pose, Wheelbase(), scene.Start);
        if (trafficPhysics is Parking.Physics.TrafficPhysics movingTraffic)
        {
            movingTraffic.EnteringSpace = ManoeuvreSpace;
            movingTraffic.DriverBounds = () => Geometry.Bounds(Geometry.Corners(pose.X, pose.Y,
                scene.Start.Size.Length, scene.Start.Size.Width, pose.HeadingDegrees));
        }
    }

    // Координаты результата уже отражены обратно для движения на запад.
    private Area? ManoeuvreSpace()
    {
        double half = scene.Start.Size.Length / 2;
        if (outcome?.GoalCode == "старт")
        {
            double reach = scene.Start.TurningRadius + half;
            return new Area(pose.X - reach, 0, reach * 2, scene.Road.Width);
        }
        if (outcome?.Trajectory is not { } path || outcome.Target is not { } target ||
            (!expert.Entering && Math.Abs(path.StartPose.X - pose.X) >= 2)) return null;
        var gap = target.Bounds;
        double left = Math.Min(gap.X, path.StartPose.X - half);
        double right = Math.Max(gap.X + gap.Width, path.StartPose.X + half);
        double top = path.StartPose.Y - scene.Start.Size.Width / 2;
        return new Area(left, top, right - left, gap.Y + gap.Height - top);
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
        lastVisible.Clear();
        lastObservationTime = -1;
        travelled.Clear();
        totalDistance = 0;
        accelerationValue = 0;
        safetyStop = false;
        searchExhausted = false;
    }

    public override void UpdateVehicle(Scenario next)
    {
        base.UpdateVehicle(next);
        pose = InitialPose();
        kinematics = new VehicleKinematics(pose, Wheelbase(), scene.Start);
        ResetExpert();
    }

    public override Frame Sample(TimeSpan elapsed)
    {
        // Ползунок позиции перемещает автомобиль и перезапускает вывод с новой точки.
        if (Position is double position && double.IsFinite(position))
        {
            Position = null;
            pose = pose with { X = position, Y = scene.Start.Y, HeadingDegrees = InitialHeading(), Speed = 0, SteeringDegrees = 0 };
            kinematics = new VehicleKinematics(pose, Wheelbase(), scene.Start);
            ResetExpert();
        }

        if (Finished)
            return BuildFrame(null, TimeSpan.Zero);
        if (elapsed <= TimeSpan.Zero)
        {
            Evaluate();
            return BuildFrame(outcome?.Event, TimeSpan.Zero);
        }

        var events = new List<string>();
        double remaining = elapsed.TotalSeconds;
        while (remaining > 1e-9 && !Finished)
        {
            double dt = Math.Min(MaxSubstep, remaining);
            remaining -= dt;
            scenarioTime += dt;
            var scriptEvent = UpdateScript();
            if (scriptEvent != null) events.Add(scriptEvent);
            if (outcome != null)
            {
                safetyStop = false;
                double before = pose.Speed;
                bool moving = before != 0 || outcome.Command.Speed > 0;
                if (moving && travelled.Count == 0)
                    travelled.Add(new PointF((float)pose.X, (float)pose.Y));
                var previousPose = pose;
                kinematics.Apply(outcome.Command, TimeSpan.FromSeconds(dt));
                pose = kinematics.Pose;
                if (!SafePosition(pose))
                {
                    pose = previousPose with { Speed = 0 };
                    kinematics.Reset(pose);
                    safetyStop = true;
                }
                totalDistance += Geometry.Distance(previousPose.X, previousPose.Y, pose.X, pose.Y);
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
        return BuildFrame(events.Count == 0 ? null : string.Join(" · ", events),
            TimeSpan.FromSeconds(elapsed.TotalSeconds - remaining));
    }

    private string? UpdateScript()
    {
        if (scene.Script == ScenarioEvent.None || road == null || scriptFinished) return null;
        if (scriptStarted)
        {
            if (road.TrafficMoving) return null;
            if (road.LastMoveCancelled)
            {
                scriptStarted = false;
                nextScriptAttempt = scenarioTime + 1;
                return "Другой автомобиль уступил дорогу и вернулся.";
            }
            scriptFinished = true;
            return scene.Script == ScenarioEvent.Intercept
                ? "Другой автомобиль занял место — эксперт проверяет новую цель."
                : "Другой автомобиль выехал — место освободилось.";
        }
        if (scenarioTime < nextScriptAttempt) return null;
        nextScriptAttempt = scenarioTime + .5;
        TrafficRequest? request = null;
        if (scene.Script == ScenarioEvent.Release)
        {
            var car = road.SnapshotCars()[0].FirstOrDefault(c => c.Id == "release");
            if (car != null) request = new TrafficRequest(1, car, false);
        }
        else
        {
            var car = new ParkedCar("intercept", new Area(23, 6.35, 4.5, 1.8));
            request = new TrafficRequest(1, car, true);
        }
        if (request == null || !road.TrySchedule(request)) return null;
        scriptStarted = true;
        return request.Arriving
            ? "Другой автомобиль подъезжает к выбранному месту."
            : "Припаркованный автомобиль начал выезд.";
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
        lastScans = scans;
        report = analyzer.Observe(pose.X, scene.Start.Size, scans);
        var bodies = WorldBodies();
        var obstacles = new List<ExpertObstacle>();
        var boxes = bodies.Select(b => b.Box).ToArray();
        foreach (var body in bodies)
        {
            var box = body.Box;
            // Знания эксперта ограничены показаниями датчиков; физический
            // ограничитель движения отдельно проверяет реальные тела.
            if (Parking.Physics.RaySensor.Visible(sensorPose, Math.Clamp(pose.X, box.X, box.X + box.Width),
                    Math.Clamp(pose.Y, box.Y, box.Y + box.Height), boxes, box) ||
                new[] { box.X, box.X + box.Width }.Any(x =>
                    new[] { box.Y, box.Y + box.Height }.Any(y =>
                        Parking.Physics.RaySensor.Visible(sensorPose, x, y, boxes, box))))
            {
                // Оптическое наблюдение: сравниваем только видимые объекты двух кадров.
                bool moving = lastVisible.TryGetValue(body.Id, out var old) &&
                    (scenarioTime == lastObservationTime ? old.Moving :
                     Math.Abs(old.Bounds.X - box.X) + Math.Abs(old.Bounds.Y - box.Y) > 1e-5);
                double vx = !moving ? 0 : scenarioTime == lastObservationTime ? old!.VelocityX :
                    (body.X - old!.Bounds.X - old.Bounds.Width / 2) / (scenarioTime - lastObservationTime);
                obstacles.Add(new ExpertObstacle(body.Id, box, moving, vx));
            }
        }

        if (scenarioTime > lastObservationTime)
        {
            lastObservationTime = scenarioTime;
            lastVisible.Clear();
            foreach (var obstacle in obstacles) lastVisible[obstacle.Id] = obstacle;
        }

        var input = new ExpertInput(
            report,
            obstacles,
            pose,
            scene.Start,
            scene.Road.Length,
            scene.Road.Width,
            scene.Road.LaneWidth,
            scene.Road.Rows,
            CheckSpot,
            ContinuousSearch: scene.Road.Traffic.Dynamic);
        outcome = expert.Process(input);
        searchExhausted = !scene.Road.Traffic.Dynamic && outcome.GoalCode == "поиск" &&
            outcome.Target == null && outcome.Command.Gear == GearMode.Park && pose.Speed == 0;
    }

    private bool SafePosition(VehiclePose next)
    {
        var size = scene.Start.Size;
        var corners = Geometry.Corners(next.X, next.Y, size.Length, size.Width, next.HeadingDegrees);
        if (corners.Any(p => p.X < -0.001 || p.X > scene.Road.Length + 0.001 ||
                             p.Y < -0.001 || p.Y > scene.Across + 0.001)) return false;
        return !WorldBodies().Any(body => Geometry.PolygonsIntersect(corners,
            Geometry.Corners(body.X, body.Y, body.Length, body.Width, body.Angle)));
    }

    public override IEnumerable<LaneScan> Scan(SensorPose pose, Map world)
    {
        // Снимок для отрисовки остаётся исходным, датчик видит добавленные препятствия.
        if (extraBodies.Count == 0) return base.Scan(pose, world);
        _ = base.Scan(pose, world);
        return sensor.Scan(pose, world with { Obstacles = [.. world.Obstacles, .. extraBodies.Select(b => b.Box)] });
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
                var body = Fleet.FromMap(car);
                if (initialBodies.TryGetValue(car.Id, out var original))
                    body = car.Pose == null && original.Box == car.Bounds
                        ? original with { Id = car.Id }
                        : body with { Model = original.Model, Tint = original.Tint };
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

    private Frame BuildFrame(string? eventText, TimeSpan advanced)
    {
        var now = outcome ?? throw new InvalidOperationException("Экспертная система ещё не рассчитала решение.");
        if (searchExhausted)
            now = now with
            {
                Goal = "Подходящих мест нет",
                Phase = "Поиск завершён: подходящих мест нет",
                Stop = "Нет подходящих мест. Заполнение этой карты фиксировано.",
                Result = "Парковка не состоялась: подходящее место не найдено.",
                Command = ControlCommand.Park("поиск завершён")
            };
        var bodies = WorldBodies();
        var driver = new Body("Я", scene.Model, scene.Tint, pose.X, pose.Y,
            scene.Start.Size.Length, scene.Start.Size.Width,
            Angle: pose.HeadingDegrees,
            Wheels: pose.SteeringDegrees,
            Brake: safetyStop || now.Command.Gear == GearMode.Park || pose.Speed * accelerationValue < 0,
            Reverse: pose.Speed < 0);

        var paths = new List<Route>();
        if (travelled.Count >= 2)
            paths.Add(new Route(travelled.ToArray(), false, false, false, []));
        if (!Finished && now.Trajectory is { } trajectory)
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
        if (!Finished && now.Trajectory is { } plan)
        {
            finish = new Body("Цель", scene.Model, scene.Tint, plan.FinishPose.X, plan.FinishPose.Y,
                scene.Start.Size.Length, scene.Start.Size.Width, Angle: plan.FinishPose.HeadingDegrees);
        }

        string direction = Math.Abs(pose.Speed) < 1e-4 ? "Стоянка" : pose.Speed > 0 ? "Вперёд" : "Назад";
        int moving = Finished ? 0 : road?.MovingCount ?? 0;
        var observed = lastScans.SelectMany(row => row).Select(s => s.Observed).ToArray();
        var sensors = ReadSensors(bodies);
        // Доступность прямого проёма и возможность выполнить манёвр — разные проверки.
        var view = report!;
        var blocked = now.Assessments.Where(a => a.BlockedApproach.HasValue)
            .Select(a => a.BlockedApproach!.Value).ToHashSet();
        if (blocked.Count > 0)
            view = view with { Candidates = view.Candidates.Select(c => blocked.Contains(c.Candidate.Gap)
                ? c with { TrajectoryBlocked = true } : c).ToArray() };
        var frame = new Frame(driver, bodies, view, sensors, paths.ToArray(), [],
            Finish: finish,
            Expert: BuildDecision(safetyStop ? now with
            {
                Command = ControlCommand.Park("защитная остановка"),
                Stop = "Движение заблокировано физической проверкой границ или препятствий."
            } : now),
            Speed: Math.Abs(pose.Speed),
            Steering: pose.SteeringDegrees,
            Acceleration: accelerationValue,
            Distance: totalDistance,
            Closest: sensors.Where(s => s.Metres.HasValue).Select(s => s.Metres).Min(),
            Moving: moving,
            Phase: safetyStop ? "Защитная остановка: граница или препятствие" : now.Phase,
            Direction: direction,
            Event: eventText,
            Observed: observed, Completed: Finished, AdvancedTime: advanced);
        return frame;
    }

    private Sensor[] ReadSensors(Body[] bodies)
    {
        var targets = bodies.Select(b => new TrafficPose(b.X, b.Y, b.Length, b.Width, b.Angle)).ToArray();
        string[] names = ["Передний", "Передний правый", "Правый", "Задний правый",
            "Задний", "Задний левый", "Левый", "Передний левый"];
        var size = scene.Start.Size;
        var result = new Sensor[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            double offset = i * 45;
            double angle = pose.HeadingDegrees + offset;
            double radians = Geometry.Rad(angle), local = Geometry.Rad(offset);
            double cos = Math.Cos(radians), sin = Math.Sin(radians);
            double edge = Math.Min(size.Length / 2 / Math.Max(1e-8, Math.Abs(Math.Cos(local))),
                size.Width / 2 / Math.Max(1e-8, Math.Abs(Math.Sin(local))));
            var origin = new SensorPose(pose.X + cos * edge, pose.Y + sin * edge, scene.Start.SensorRange);
            // Дальний луч и короткий сектор парктроника. Точки границы
            // сектора обрезаются по ближайшему отражению каждого луча.
            var distance = Parking.Physics.RaySensor.CastBodies(origin, angle, targets);
            double hitAngle = angle;
            var near = new SensorPose(origin.X, origin.Y, Math.Min(2.5, origin.Range));
            PointF Point(double d, double a) => new((float)(origin.X + Math.Cos(Geometry.Rad(a)) * d),
                (float)(origin.Y + Math.Sin(Geometry.Rad(a)) * d));
            var field = new PointF[10];
            field[0] = Point(0, angle);
            for (int k = -4; k <= 4; k++)
            {
                double a = angle + k * 4;
                var echo = Parking.Physics.RaySensor.CastBodies(near, a, targets);
                field[k + 5] = Point(echo ?? near.Range, a);
                if (echo.HasValue && (!distance.HasValue || echo < distance))
                {
                    distance = echo;
                    hitAngle = a;
                }
            }
            result[i] = new Sensor(names[i], field[0], Point(origin.Range, angle), field,
                distance.HasValue ? Point(distance.Value, hitAngle) : null, distance,
                distance is null ? Reading.Clear : distance < .5 ? Reading.Danger :
                distance < 1.5 ? Reading.Near : Reading.Safe);
        }
        return result;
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
        if (road == null || gap.Width < 4.5 || gap.Height < 1.8) return null;
        double x = outcome.Trajectory?.FinishPose.X ?? gap.X + gap.Width / 2;
        double left = Math.Clamp(x - 2.25, gap.X, gap.X + (gap.Width - 4.5));
        var car = new ParkedCar("З" + nextExtra++, new Area(left, gap.Y + (gap.Height - 1.8) / 2, 4.5, 1.8));
        return road.TrySchedule(new TrafficRequest(outcome.Target.Row, car, true))
            ? $"Автомобиль {car.Id} начал подъезд к месту {outcome.TargetId}" : null;
    }

    public void ClearInjected()
    {
        extraBodies.Clear();
    }

    public bool HasInjected => extraBodies.Count > 0;

    public ExpertOutcome? LastOutcome => outcome;

    public IReadOnlyList<SpotAssessment> Assessments => outcome?.Assessments ?? [];
}
