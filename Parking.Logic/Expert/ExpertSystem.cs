using Parking.Contracts;
using System.Globalization;
using Parking.Logic.Analysis;
using Parking.Logic.Expert.Control;
using Parking.Logic.Expert.Inference;
using Parking.Logic.Expert.Knowledge;
using Parking.Logic.Expert.Planning;

namespace Parking.Logic.Expert;

// Интеллектуальное ядро экспертной системы параллельной парковки.
// Цикл работы: наблюдения → нечёткая фактизация → прямой вывод → выбор места →
// план манёвров → реакция на препятствия/занятие места → управляющая команда → объяснение.
public sealed class ExpertSystem
{
    private readonly KnowledgeBase knowledgeBase = ParkingKnowledgeBase.Create();
    private readonly InferenceEngine engine;
    private readonly ManoeuvrePlanner planner;

    private readonly Dictionary<string, string> spotKeyToId = new();
    private readonly Dictionary<string, string> idToKey = new();
    private int nextSpotNumber = 1;

    private SpotTarget? previousTarget;
    private string? previousTargetId;

    private PlannedTrajectory? plan;
    private string? planTargetId;
    private string planSignature = "";
    private double progress;
    private int nearestHint;
    private bool entryLatched;
    private bool firstArcLatched;

    private bool completed;
    private bool searchReverse;
    private ExpertOutcome? parkedOutcome;
    private string? completionResult;
    private string replanText = "—";
    private string changeText = "—";
    private string? lastGoalCode;
    private string? lastManoeuvreCode;
    private string? obstacleEventKey;
    private bool obstacleActive;

    public KnowledgeBase Knowledge => knowledgeBase;
    public IReadOnlyList<Rule> Rules => knowledgeBase.Rules;
    public SpotTarget? SelectedTarget => previousTarget;
    public PlannedTrajectory? ActivePlan => plan;
    public double Progress => progress;
    public bool Entering => entryLatched;
    public bool Completed => completed;

    public ExpertSystem()
    {
        engine = new InferenceEngine(knowledgeBase);
        planner = new ManoeuvrePlanner(new VehicleSize(0, 0, 0), 1);
    }

    // Сброс исполнительной части (например, при ручном перемещении автомобиля ползунком).
    public void ResetExecution()
    {
        startTurn = null;
        alignedY = null;
        mirrored = null;
        correctionGear = null;
        previousTarget = null;
        previousTargetId = null;
        plan = null;
        planTargetId = null;
        planSignature = "";
        progress = 0;
        nearestHint = 0;
        entryLatched = false;
        firstArcLatched = false;
        completed = false;
        searchReverse = false;
        parkedOutcome = null;
        completionResult = null;
        replanText = "—";
        changeText = "—";
        lastGoalCode = null;
        lastManoeuvreCode = null;
        obstacleEventKey = null;
        obstacleActive = false;
    }

    private sealed record GivenFact(string Predicate, IReadOnlyList<string> Terms, double Degree, string? Why = null);

    private sealed class SpotData
    {
        public string Id = "";
        public int Row;
        public Area Gap;
        public SpotTarget Target = null!;
        public RowCandidate? Candidate;
        public bool WasPrevious;
        public double Free, Access, Fit, Room, Score, Near, Suitability, Preference;
        public double Extra;
        public string AccessStatus = "";
        public string Reason = "";
        public bool BlockedByObject;
        public string? BlockingObject;
        public bool FitsBySize;
    }

    private bool? mirrored;
    private GearMode? correctionGear;
    private StartTurn? startTurn;
    private double? alignedY;

    // Планировщик рассчитан на курс вдоль +X. Для машины, смотрящей на запад,
    // отражаем обстановку по X и возвращаем результат в исходные координаты.
    public ExpertOutcome Process(ExpertInput input)
    {
        if (mirrored == null && input.Settings.Direction is Heading.North or Heading.South &&
            Math.Abs(Math.Abs(input.Pose.HeadingDegrees) - 90) < .01)
        {
            startTurn = new StartTurn(input);
            mirrored = startTurn.West;
        }
        if (startTurn != null)
        {
            if (startTurn.Next(input) is { } move)
            {
                const string reason = "Автомобиль стоит поперёк улицы. Выравниваем курс перед поиском места.";
                return new(input.Pose, "старт", "Выезд вдоль улицы", "поворот", "Разворот вдоль улицы",
                    "поворот", null, null, null, reason, [], [], [], [], reason, [], move.Text,
                    move, null, 0, [], "", "", "", "", false, null, null);
            }
            alignedY = input.Pose.Y;
            startTurn = null;
        }
        if (alignedY is double y)
            input = input with { Settings = input.Settings with { Y = y, Direction = mirrored == true ? Heading.West : Heading.East } };
        mirrored ??= Math.Cos(Geometry.Rad(input.Pose.HeadingDegrees)) < -0.5;
        return mirrored.Value
            ? Mirror.Back(ProcessForward(Mirror.Input(input)), input)
            : ProcessForward(input);
    }

    private ExpertOutcome ProcessForward(ExpertInput input)
    {
        if (parkedOutcome != null) return parkedOutcome with { Pose = input.Pose, Event = null };
        // Планировщик зависит от габаритов и максимальной скорости автомобиля.
        var carSize = input.Settings.Size;
        var activePlanner = new ManoeuvrePlanner(carSize, input.Settings.MaxSpeed);
        var planBounds = new PlanBounds(input.RoadLength, input.RoadWidth,
            input.RoadWidth + input.Rows * input.LaneWidth);
        double length = carSize.Length, width = carSize.Width, margin = carSize.EndMargin;

        // У точки старта датчики могут увидеть соседа, скрытого при первом расчёте.
        if (!entryLatched && plan != null && Math.Abs(plan.StartPose.X - input.Pose.X) < .6 &&
            ManoeuvrePlanner.CollisionCount(plan, carSize, input.Obstacles.Where(o => !o.Moving).ToArray(),
                plan.EntryStartDistance) != 0)
            plan = null;

        var given = new List<GivenFact>();
        AddSearchFacts(input, given);
        var spots = new List<SpotData>();
        var spotById = new Dictionary<string, SpotData>();
        var evaluatedPlans = new Dictionary<string, PlannedTrajectory>();
        bool matchedPrevious = false;
        Area? previousGap = previousTarget?.Bounds;

        // ── 1. Анализ среды и сенсоров: оценка кандидатов ──────────────────────
        string spotId;
        foreach (var candidate in input.Report.Candidates)
        {
            var gap = candidate.Candidate.Gap;
            bool wasPrevious = false;
            if (previousTarget != null && previousTargetId != null && candidate.Row == previousTarget.Row &&
                ContainsGap(gap, previousTarget.Bounds))
            {
                spotId = previousTargetId;
                wasPrevious = true;
                matchedPrevious = true;
            }
            else
            {
                spotId = ResolveSpotId(candidate.Row, gap);
            }

            // Сохраняем выбранный участок при изменении границы обзора.
            var target = wasPrevious ? previousTarget! : SpotTarget.From(candidate);
            if (!wasPrevious && candidate.Row == 2 && candidate.Access.Status != AccessStatus.Open)
            {
                var opening = input.Report.Rows[0].Gaps.Select(front =>
                {
                    double start = Math.Max(front.X, gap.X);
                    return gap with { X = start, Width = Math.Min(front.X + front.Width, gap.X + gap.Width) - start };
                }).Where(section => section.Width >= length + 2 * margin)
                  .OrderByDescending(section => section.Width)
                  .FirstOrDefault();
                if (opening.Width > 0) target = new SpotTarget(candidate.Row, opening);
            }
            double targetLength = Math.Max(12, length + 2 * margin + 4);
            if (!wasPrevious && target.Bounds.Width > targetLength)
            {
                var section = target.Bounds;
                double center = Math.Clamp(input.Pose.X, section.X + targetLength / 2,
                    section.X + targetLength / 2 + (section.Width - targetLength));
                target = new SpotTarget(candidate.Row, section with { X = center - targetLength / 2, Width = targetLength });
            }
            var data = new SpotData
            {
                Id = spotId, Row = candidate.Row, Gap = target.Bounds, Target = target,
                Candidate = candidate, WasPrevious = wasPrevious
            };
            spots.Add(data);
            spotById[spotId] = data;
        }

        if (previousTarget != null && previousTargetId != null && !matchedPrevious)
        {
            var old = previousTarget;
            string oldId = previousTargetId;
            var check = input.CheckSpot?.Invoke(old);
            var data = new SpotData
            {
                Id = oldId, Row = old.Row, Gap = old.Bounds, Target = old,
                Candidate = null, WasPrevious = true
            };
            double extra = Math.Max(0, data.Gap.Width - length - 2 * margin);
            data.FitsBySize = GapDetector.Fits(data.Gap, length, width, margin);
            data.Extra = extra;
            data.Room = data.FitsBySize ? 0.6 + 0.4 * Math.Clamp(extra / Math.Max(0.5, 0.75 * length), 0, 1) : 0;
            data.Fit = data.FitsBySize ? 1 : 0;
            if (check != null)
            {
                data.Access = AccessMembership(check.Access.Status, check.Access.LongestOpening, data.Gap.Width);
                data.AccessStatus = check.Access.Status.ToString();
                data.Free = check.Occupancy == SpotOccupancy.Free ? 1 : 0;
                // На подъезде дальний край первого ряда скрывается за соседней машиной.
                // Сохраняем уже проверенную цель, пока видна её часть и нет новой помехи.
                if ((entryLatched || old.Row == 2 && plan is { DriveIn: true, CollisionFree: true }) && check is { Occupancy: SpotOccupancy.Unknown, BlockedLength: 0 })
                    data.Free = 1;
                else if (old.Row == 1 && check is { Occupancy: SpotOccupancy.Unknown, BlockedLength: 0, ObservedLength: > 0 } &&
                    input.Report.Rows[0].LastObservedFree.Any(area => ContainsGap(area, old.Bounds)))
                    data.Free = 1;
                // Цель на подъезде может частично выйти из обзора. Пока в ней не видно
                // помех, помним прежнее решение, иначе выбор мечется между местами.
                else if (check is { Occupancy: SpotOccupancy.Unknown, BlockedLength: 0 } &&
                         plan is { Feasible: true, CollisionFree: true } && planTargetId == oldId)
                {
                    data.Free = 1;
                    if (check.Access.Status == AccessStatus.Unknown) data.Access = 1;
                }
                else if (check.Occupancy == SpotOccupancy.Unknown)
                    given.Add(new(Predicates.NoView, [oldId], 1, "Цель вышла из зоны обзора датчиков"));
            }
            else
            {
                given.Add(new(Predicates.NoView, [oldId], 1, "Нет данных проверки прежней цели"));
            }
            data.Score = data.Free > 0 ? 0.7 : 0;
            data.Near = NearMembership(Math.Abs(input.Pose.X - (data.Gap.X + data.Gap.Width / 2)), length);
            spots.Add(data);
            spotById[oldId] = data;
        }

        // Проверка перекрытия мест реальными объектами (в т.ч. внезапно появившимися).
        foreach (var data in spots)
        {
            // После начала дуги проверяем оставшийся путь кузова, а не весь
            // исходный проём. Временная помеха требует торможения с сохранением плана.
            if (entryLatched && data.WasPrevious && plan is { Feasible: true, CollisionFree: true })
            {
                data.Free = 1;
                data.Score = .7;
                continue;
            }
            var (blocked, blocker) = FindBlockingObject(data.Gap, input.Obstacles);
            if (blocked)
            {
                data.BlockedByObject = true;
                data.BlockingObject = blocker;
                data.Free = 0;
            }
        }

        // Фактизация: формируем наблюдаемые факты для рабочей памяти.
        foreach (var data in spots)
        {
            string id = data.Id;
            if (data.Candidate != null)
            {
                var c = data.Candidate;
                data.Extra = Math.Max(0, data.Gap.Width - length - 2 * margin);
                data.FitsBySize = GapDetector.Fits(data.Gap, length, width, margin);
                data.Fit = data.FitsBySize ? 1 : 0;
                data.Room = data.FitsBySize ? 0.6 + 0.4 * Math.Clamp(data.Extra / Math.Max(0.5, 0.75 * length), 0, 1) : 0;
                var access = data.Row == 2 ? input.CheckSpot?.Invoke(data.Target).Access ?? c.Access : c.Access;
                data.Access = AccessMembership(access.Status, access.LongestOpening, data.Gap.Width);
                data.AccessStatus = access.Status.ToString();
                if (data.Free <= 0 && !data.BlockedByObject)
                    data.Free = 1; // кандидат построен по наблюдению свободных промежутков
                if (data.BlockedByObject)
                {
                    data.Free = 0;
                    data.Access = 0;
                }
                data.Score = data.Free > 0 ? Math.Clamp(c.Candidate.Score / 100.0, 0.05, 1.0) : 0;
                data.Near = NearMembership(c.Candidate.DistanceAlongLane, length);
            }

            if (data.WasPrevious && data.Free >= .5 && !data.BlockedByObject &&
                (entryLatched || data.Row == 2 && plan is { DriveIn: true, CollisionFree: true } &&
                 ManoeuvrePlanner.CollisionCount(plan, carSize, input.Obstacles, plan.EntryStartDistance) == 0))
                data.Access = 1;

            if (data.Free >= 0.5 && data.Fit >= 0.5 && data.Access >= 0.5)
            {
                if (data.WasPrevious && plan is { Feasible: true } && planTargetId == id)
                {
                    if (data.Row == 2)
                        given.Add(new(Predicates.SecondRow, [id], 1, "Продолжается манёвр во второй ряд"));
                }
                else if ((!entryLatched && previousTarget?.Row == 1 && data.Row == 2 &&
                         Math.Min(data.Gap.X + data.Gap.Width, previousTarget.Bounds.X + previousTarget.Bounds.Width) -
                         Math.Max(data.Gap.X, previousTarget.Bounds.X) >= length + 2 * margin) ||
                         previousTarget == null || plan is not { Feasible: true } ||
                         !spots.Any(s => s.WasPrevious && !s.BlockedByObject))
                {
                    var trial = activePlanner.Plan(input.Pose, input.Settings, data.Target, input.Obstacles, planBounds);
                    if (trial.Feasible && trial.CollisionFree)
                    {
                        evaluatedPlans[id] = trial;
                        if (data.Row == 2)
                        {
                            given.Add(new(Predicates.SecondRow, [id], 1, "Траектория во второй ряд свободна"));
                            if (previousTarget?.Row == 1 && !entryLatched)
                                given.Add(new(Predicates.Curbside, [id], 1, "Открыт проезд к бордюру"));
                        }
                    }
                    else if (!NearParkingFinish(input.Pose, input.Settings.Size, data.Target.Bounds))
                    {
                        data.Access = 0;
                        data.AccessStatus = "TrajectoryBlocked";
                    }
                }
            }

            data.Suitability = data.Free >= 0.5 && data.Fit >= 0.5 && data.Access >= 0.5 && data.Room >= 0.5
                ? Math.Min(Math.Min(data.Free, data.Fit), Math.Min(data.Access, data.Room))
                : 0;
            data.Preference = data.Suitability >= 0.5 && data.Score >= 0.05
                ? Math.Min(data.Suitability, data.Score)
                : 0;

            if (data.BlockedByObject)
            {
                given.Add(new(Predicates.Occupied, [id], 1,
                    $"Место перекрыто объектом {data.BlockingObject ?? "?"}"));
            }
            else if (data.Candidate != null)
            {
                given.Add(new(Predicates.Free, [id], 1, "Свободный промежуток по данным датчиков"));
            }
            else if (data.Free >= 0.5)
            {
                given.Add(new(Predicates.Free, [id], 1, "Прежняя цель остаётся свободной по CheckSpot"));
            }
            else if (data.Candidate == null)
            {
                var check = input.CheckSpot?.Invoke(data.Target);
                if (check != null && check.Occupancy is SpotOccupancy.Occupied or SpotOccupancy.PartiallyOccupied)
                    given.Add(new(Predicates.Occupied, [id], 1,
                        check.Occupancy == SpotOccupancy.Occupied ? "Место полностью занято" : "Место частично занято"));
            }

            given.Add(new(Predicates.Fits, [id], data.Fit, data.FitsBySize
                ? $"Габариты {length:F2}×{width:F2} м помещаются в промежуток {data.Gap.Width:F2} м"
                : "Габариты не помещаются"));
            given.Add(new(Predicates.Room, [id], data.Room, $"Запас длины {data.Extra:F2} м"));
            given.Add(new(Predicates.AccessOpen, [id], data.Access,
                $"Доступ: {data.AccessStatus}; длина проёма"));
            given.Add(new(Predicates.Score, [id], data.Score,
                data.Candidate == null ? "Оценка ранее выбранного места" : $"Оценка среды {data.Candidate.Candidate.Score:F1}"));
            given.Add(new(Predicates.Near, [id], data.Near, "Близость к автомобилю"));
            if (data.WasPrevious)
                given.Add(new(Predicates.SelectedBefore, [id], 1, "Место было выбрано на предыдущем шаге"));
        }

        // ── 2. Предварительный вывод: выбор лучшего места ──────────────────────
        var preliminaryMemory = new WorkingMemory();
        AssertGiven(preliminaryMemory, given);
        var preliminary = engine.Run(preliminaryMemory);
        var chosenIdPrelim = preliminary.Facts.LastOrDefault(f => f.Predicate == Predicates.Chosen)?.Terms[0];
        SpotData? chosen = chosenIdPrelim != null && spotById.TryGetValue(chosenIdPrelim, out var found) ? found : null;

        // Факты немонотонного изменения цели (занятие прежнего выбора).
        string? occupiedOldId = preliminary.Facts
            .FirstOrDefault(f => f.Predicate == Predicates.OccupiedAfterChoice)?.Terms[0];

        // ── 3. Планирование траектории и факты положения автомобиля ───────────
        string? obstacleNote = null;
        bool obstacleOnPath = false;
        ControlCommand? finalCorrection = null;
        if (chosen == null || chosen.Id != planTargetId) correctionGear = null;
        if (chosen != null)
        {
            string signature = SpotSignature(chosen.Target);
            bool targetChanged = plan == null || planTargetId != chosen.Id || !plan.Feasible;
            if (targetChanged || plan == null)
            {
                plan = evaluatedPlans.TryGetValue(chosen.Id, out var evaluated) ? evaluated :
                    activePlanner.Plan(input.Pose, input.Settings, chosen.Target, input.Obstacles, planBounds);
                planTargetId = chosen.Id;
                planSignature = signature;
                progress = 0;
                nearestHint = 0;
                entryLatched = false;
                firstArcLatched = false;
            }
            else
            {
                var (index, dist) = plan.Nearest(input.Pose.X, input.Pose.Y, nearestHint, approachOnly: !entryLatched);
                double offPath = Geometry.Distance(input.Pose.X, input.Pose.Y, plan.Points[index].X, plan.Points[index].Y);
                double headingOff = Math.Abs(Geometry.NormalizeDegrees(input.Pose.HeadingDegrees - plan.Points[index].HeadingDegrees));
                bool finished = completed && progress >= plan.TotalLength - 0.5;
                if (!finished && (offPath > 0.85 || headingOff > 35 || signature != planSignature))
                {
                    plan = activePlanner.Plan(input.Pose, input.Settings, chosen.Target, input.Obstacles, planBounds);
                    planSignature = signature;
                    planTargetId = chosen.Id;
                    progress = 0;
                    nearestHint = 0;
                    entryLatched = false;
                    firstArcLatched = false;
                }
                else
                {
                    nearestHint = index;
                    progress = Math.Max(progress, dist);
                    progress = Math.Min(progress, plan.TotalLength);
                }
            }
            plan ??= activePlanner.Plan(input.Pose, input.Settings, chosen.Target, input.Obstacles, planBounds);

            var gap = chosen.Target.Bounds;
            var corners = Geometry.Corners(input.Pose.X, input.Pose.Y, length, width, input.Pose.HeadingDegrees);
            bool nearFinish = NearParkingFinish(input.Pose, carSize, gap);
            double rearClearance = corners.Min(p => p.X) - gap.X;
            double frontClearance = gap.X + gap.Width - corners.Max(p => p.X);
            bool inPlace = nearFinish && rearClearance >= margin - 0.025 && frontClearance >= margin - 0.025;
            bool aligned = Math.Abs(Geometry.NormalizeDegrees(input.Pose.HeadingDegrees)) <= 1.0;
            if (nearFinish && (!inPlace || !aligned))
                finalCorrection = TryParkingCorrection(input, gap, rearClearance, frontClearance, activePlanner.Wheelbase);
            else correctionGear = null;
            if (firstArcLatched && plan.Segments.LastOrDefault() is { Code: "коррекция_в_месте" } forward &&
                Geometry.NormalizeDegrees(input.Pose.HeadingDegrees) < -1 && (input.Pose.X <= forward.Points[0].X + 0.02 || input.Pose.Speed > 0))
            {
                progress = Math.Max(progress, forward.StartDistance);
                if (!DetectObstacle(plan, progress, input.Pose, carSize, input.Obstacles, out _))
                    finalCorrection = MakeMoveCommand(GearMode.Drive, Math.Min(0.24, forward.Speed), forward.SteeringDegrees, 0);
            }
            bool stopped = Math.Abs(input.Pose.Speed) <= 0.001 && Math.Abs(input.Pose.SteeringDegrees) < 1e-6;
            double distToStart = Geometry.Distance(input.Pose.X, input.Pose.Y, plan!.StartPose.X, plan.StartPose.Y);
            bool hasEntry = plan.HasReverseStage || plan.DriveIn;
            if (plan.DriveIn) given.Add(new(Predicates.DriveIn, [], 1, "Свободный въезд передним ходом у границы улицы"));
            double headingNorm = Math.Abs(Geometry.NormalizeDegrees(input.Pose.HeadingDegrees));
            bool canStartEntry = hasEntry &&
                ((distToStart <= 0.025 && Math.Abs(input.Pose.Speed) <= 0.6 && headingNorm <= 10) ||
                 progress > plan.EntryStartDistance + 0.06);
            if (canStartEntry) entryLatched = true;
            bool entryStarted = hasEntry && entryLatched;
            bool atStart = distToStart <= 0.16;
            bool hasFirstArc = plan.FirstArcEndDistance > plan.EntryStartDistance + 1e-4;
            if (hasFirstArc && progress >= plan.FirstArcEndDistance - 0.03) firstArcLatched = true;
            bool firstArcDone = hasFirstArc && firstArcLatched;
            obstacleOnPath = finalCorrection == null && !inPlace &&
                DetectObstacle(plan, progress, input.Pose, carSize, input.Obstacles, out obstacleNote);

            string sid = chosen.Id;
            if (atStart) given.Add(new(Predicates.AtStart, [], 1, $"До точки старта {distToStart:F2} м"));
            if (entryStarted) given.Add(new(Predicates.EntryStarted, [], 1, "Точка старта достигнута — начат заезд"));
            if (firstArcDone) given.Add(new(Predicates.FirstArcDone, [], 1, "Первая дуга заезда пройдена"));
            if (inPlace) given.Add(new(Predicates.InPlace, [sid], 1, "Кузов в границах выбранного места"));
            if (finalCorrection != null)
                given.Add(new(Predicates.ParkingCorrection, [sid], 1,
                    $"Запас сзади {rearClearance:F2} м, спереди {frontClearance:F2} м"));
            if (aligned) given.Add(new(Predicates.Aligned, [], 1, $"Курс {input.Pose.HeadingDegrees:F1}°"));
            if (stopped) given.Add(new(Predicates.Stopped, [], 1, $"Скорость {input.Pose.Speed:F2} м/с"));
            if (plan.StartPose.X >= input.Pose.X) given.Add(new(Predicates.StartAhead, [], 1, "Точка старта впереди"));
            else given.Add(new(Predicates.StartBehind, [], 1, "Точка старта позади"));
            if (obstacleOnPath)
                given.Add(new(Predicates.ObstacleOnPath, [], 1, obstacleNote ?? "Препятствие на траектории"));
        }

        // ── 4. Основной логический вывод ────────────────────────────────────────
        var memory = new WorkingMemory();
        AssertGiven(memory, given);
        var inference = engine.Run(memory);
        var facts = inference.Facts;

        var chosenFact = facts.LastOrDefault(f => f.Predicate == Predicates.Chosen);
        string? chosenId = chosenFact?.Terms.Count > 0 ? chosenFact.Terms[0] : null;
        if (chosenId == null || !spotById.TryGetValue(chosenId, out var finalChosen))
        {
            chosenId = null;
            finalChosen = null;
        }
        else
        {
            chosen = finalChosen;
        }

        if (chosen == null)
        {
            // Прежняя цель могла стать недействительной, а замены нет.
            if (previousTarget != null && previousTargetId != null)
            {
                string oldLabel = SpotLabel(previousTargetId, previousTarget);
                if (occupiedOldId != null || obstacleActive)
                {
                    replanText = $"Перепланирование: место {oldLabel} занято или недоступно → пригодных мест нет, ожидание";
                    changeText = $"Смена цели: {oldLabel} → поиск свободного места";
                    pendingEventCandidate = replanText;
                }
            }
            plan = null;
            planTargetId = null;
            progress = 0;
            nearestHint = 0;
            entryLatched = false;
            firstArcLatched = false;
            if (!completed) completionResult = null;
            previousTarget = null;
            previousTargetId = null;
        }
        else
        {
            string newLabel = SpotLabel(chosen.Id, chosen.Target);
            if (previousTarget != null && previousTargetId != null && previousTargetId != chosen.Id)
            {
                string oldLabel = SpotLabel(previousTargetId, previousTarget);
                if (occupiedOldId != null || obstacleActive)
                {
                    replanText = $"Перепланирование: место {oldLabel} занято → новая цель {newLabel}";
                    changeText = $"Смена цели: {oldLabel} → {newLabel}";
                    pendingEventCandidate = replanText;
                }
                else
                {
                    changeText = $"Смена цели: {oldLabel} → {newLabel}";
                }
                completed = false;
                completionResult = null;
            }
            else if (previousTarget == null && previousTargetId == null)
            {
                changeText = $"Выбрана цель: {newLabel}";
            }
            previousTarget = chosen.Target;
            // Привязываем удерживаемую цель к фактической конечной позе, чтобы
            // небольшие изменения видимой границы промежутка не перестраивали весь заезд.
            if (plan is { Feasible: true })
            {
                var span = chosen.Target.Bounds;
                double reserveLength = Math.Min(span.Width, length + 2 * margin + 1.0);
                double left = Math.Clamp(plan.FinishPose.X - reserveLength / 2, span.X,
                    span.X + (span.Width - reserveLength));
                previousTarget = new SpotTarget(chosen.Row, span with { X = left, Width = reserveLength });
                planSignature = SpotSignature(previousTarget);
            }
            previousTargetId = chosen.Id;
        }

        // ── 5. Извлечение результатов вывода ───────────────────────────────────
        var goalFact = facts.LastOrDefault(f => f.Predicate == Predicates.Goal);
        string goalCode = goalFact?.Terms.Count > 0 ? goalFact.Terms[0] : "поиск";
        var maneuverFact = facts.LastOrDefault(f => f.Predicate == Predicates.Manoeuvre);
        string maneuverCode = maneuverFact?.Terms.Count > 1 ? maneuverFact.Terms[1] : "ожидание";
        var modeFact = facts.LastOrDefault(f => f.Predicate == Predicates.ControlMode);
        string modeCode = modeFact?.Terms.Count > 0 ? modeFact.Terms[0] : "ожидание";

        // Если препятствие исчезло — сбрасываем ключ события.
        if (!obstacleOnPath)
        {
            obstacleActive = false;
            obstacleEventKey = null;
        }
        else
        {
            obstacleActive = true;
            if (obstacleEventKey != obstacleNote)
            {
                obstacleEventKey = obstacleNote;
                pendingEventCandidate ??= $"Препятствие на траектории: {obstacleNote ?? "обнаружено"}";
            }
        }

        // ── 6. Управляющая команда для физического модуля ──────────────────────
        var command = BuildCommand(modeCode, input, plan, progress, activePlanner, goalCode, obstacleNote, out string phaseText);
        bool correcting = modeCode == "коррекция_в_месте" && finalCorrection != null;
        if (correcting) command = finalCorrection!;
        if (!correcting && plan != null && !plan.Feasible && command.Gear != GearMode.Park)
            command = ControlCommand.Park("нет допустимой траектории в границах дороги");
        if (!correcting && plan != null && command.Gear != GearMode.Park &&
            !NextStepInsideBounds(input.Pose, command, activePlanner.Wheelbase, carSize, planBounds, modeCode))
            command = ControlCommand.Park("защита границы дороги");

        // При большой перекладке между дугами не срезаем траекторию.
        if (entryLatched && command.Gear != GearMode.Park && Math.Abs(input.Pose.Speed) <= 0.65)
        {
            double limit = Parking.Physics.VehiclePhysics.SteeringLimit(activePlanner.Wheelbase, input.Settings.TurningRadius);
            double target = Math.Clamp(command.SteeringDegrees, -limit, limit);
            if (Math.Abs(target - input.Pose.SteeringDegrees) > 2.0)
                command = new ControlCommand(GearMode.Park, 0, target, 1, $"Поворот колёс до {target:F1}° на тормозе");
        }

        double maxSpeed = input.Settings.MaxSpeed * (command.Gear == GearMode.Reverse ? .5 : 1);
        if (command.Speed > maxSpeed)
            command = MakeMoveCommand(command.Gear, maxSpeed, command.SteeringDegrees, command.Brake);

        // Завершение парковки.
        if (goalCode == "завершено" && !completed)
        {
            completed = true;
            completionResult = "Парковка завершена успешно: автомобиль в границах выбранного места, курс выровнен, скорость 0.";
            pendingEventCandidate = completionResult;
        }
        else if (goalCode != "завершено" && chosen != null && !completed)
        {
            completionResult = null;
        }

        // ── 7. Объяснения, факты, степени принадлежности ───────────────────────
        var activeFacts = facts.Where(f => f.Degree >= 0.005).ToArray();
        string? chosenKey = chosenFact?.Key;
        string inferenceText = BuildInferenceText(inference, chosenKey, chosen?.Id, goalCode, maneuverCode, modeCode);
        var membership = BuildMembership(facts, chosen, obstacleOnPath);
        var assessments = BuildAssessments(spots, facts, chosenId, previousTargetId);

        // Объяснение выбора.
        string reason;
        if (chosen == null)
        {
            reason = occupiedOldId != null
                ? "Прежнее место занято, а других пригодных мест в зоне обзора нет — система ожидает появления свободного места."
                : "Нет мест, одновременно свободных, подходящих по габаритам, с открытым проездом и приемлемым запасом.";
        }
        else
        {
            var app = inference.Applications.FirstOrDefault(a =>
                a.ConclusionKey == chosenFact!.Key && a.Status == RuleApplicationStatus.Fired);
            string who = app != null ? $"{app.RuleId} «{app.RuleName}»" : "правило выбора";
            reason = $"Место {SpotLabel(chosen.Id, chosen.Target)} выбрано правилом {who} " +
                     $"(пригодность μ={chosen.Suitability:F2}, предпочтительность μ={chosen.Preference:F2}). " +
                     $"Проезд: {AccessText(chosen.AccessStatus)}, запас {chosen.Extra:F2} м, оценка среды {chosen.Score:F2}.";
        }

        // Последовательность манёвров.
        var sequence = new List<string>();
        if (plan != null)
        {
            foreach (var segment in plan.Segments)
                if (sequence.Count == 0 || sequence[^1] != segment.Title) sequence.Add(segment.Title);
            if (!sequence.Contains("Остановка и фиксация")) sequence.Add("Остановка и фиксация");
        }
        string maneuverText = plan != null
            ? string.Join(" → ", sequence.Select((t, i) => $"{i + 1}. {t}"))
            : ManoeuvreText.Title(maneuverCode);
        string phase = BuildPhaseText(maneuverCode, chosen, plan, progress);

        string stop;
        if (maneuverCode == "уступить")
        {
            reason = "На пути поиска движется другой автомобиль. После его проезда продолжим в том же направлении.";
            stop = "Уступаем дорогу";
        }
        else if (obstacleOnPath && chosen != null)
            stop = $"Препятствие на траектории: {obstacleNote ?? "объект впереди"} — движение остановлено до устранения.";
        else if (chosen == null)
            stop = previousTarget == null && occupiedOldId == null
                ? (command.Gear == GearMode.Park ? "Пригодных мест нет — ожидание." :
                    "Пригодных мест пока нет — обследование улицы.")
                : "Выбранное место занято, других пригодных мест нет — ожидание.";
        else if (completed)
            stop = "Парковка завершена — автомобиль удерживается стояночным тормозом.";
        else
            stop = "—";

        string result = completed
            ? completionResult!
            : chosen == null
                ? "Место не выбрано — система в режиме поиска."
                : $"В процессе: {phase}.";

        if (goalCode != lastGoalCode && lastGoalCode != null && chosen != null)
            pendingEventCandidate ??= $"Цель изменена: {ManoeuvreText.Goal(goalCode)}";
        lastGoalCode = goalCode;
        lastManoeuvreCode = maneuverCode;

        string? eventText = pendingEventCandidate;
        pendingEventCandidate = null;

        var output = new ExpertOutcome(
            input.Pose,
            goalCode,
            ManoeuvreText.Goal(goalCode),
            maneuverCode,
            phase,
            maneuverCode,
            chosen?.Target,
            chosen?.Id,
            chosen != null ? SpotLabel(chosen.Id, chosen.Target) : null,
            reason,
            activeFacts,
            inference.Applications,
            inference.Conflicts,
            membership,
            inferenceText,
            sequence,
            maneuverText,
            command,
            plan,
            progress,
            assessments,
            stop,
            replanText,
            changeText,
            result,
            completed,
            obstacleNote,
            eventText);
        if (output.Completed) parkedOutcome = output;
        return output;
    }

    private string? pendingEventCandidate;

    // ── Вспомогательные методы ────────────────────────────────────────────────

    private static void AssertGiven(WorkingMemory memory, IEnumerable<GivenFact> facts)
    {
        foreach (var fact in facts)
            memory.AssertGiven(fact.Predicate, fact.Terms, fact.Degree, fact.Why);
    }

    private static bool ContainsGap(Area outer, Area inner) =>
        outer.X <= inner.X + 0.12 && outer.X + outer.Width >= inner.X + inner.Width - 0.12 &&
        outer.Y <= inner.Y + 0.12 && outer.Y + outer.Height >= inner.Y + inner.Height - 0.12;

    private static string SpotSignature(SpotTarget target) =>
        FormattableString.Invariant($"{target.Row}|{target.Bounds.X:F2}|{target.Bounds.Y:F2}|{target.Bounds.Width:F2}|{target.Bounds.Height:F2}");

    private string ResolveSpotId(int row, Area gap)
    {
        string key = FormattableString.Invariant($"{row}|{gap.X:F1}|{gap.Y:F1}|{gap.Width:F1}|{gap.Height:F1}");
        if (spotKeyToId.TryGetValue(key, out var existing)) return existing;
        string id = "M" + nextSpotNumber++;
        spotKeyToId[key] = id;
        idToKey[id] = key;
        return id;
    }

    private static (bool Blocked, string? ObjectId) FindBlockingObject(Area gap, IReadOnlyList<ExpertObstacle> obstacles)
    {
        foreach (var obstacle in obstacles)
        {
            var b = obstacle.Bounds;
            double overlapX = Math.Min(gap.X + gap.Width, b.X + b.Width) - Math.Max(gap.X, b.X);
            double overlapY = Math.Min(gap.Y + gap.Height, b.Y + b.Height) - Math.Max(gap.Y, b.Y);
            if (overlapX > 0.06 && overlapY > 0.06)
                return (true, obstacle.Id);
        }
        return (false, null);
    }

    private static double AccessMembership(AccessStatus status, double longestOpening, double gapWidth) => status switch
    {
        AccessStatus.Open => 1.0,
        AccessStatus.Partial => 0.45 * Math.Clamp(longestOpening / Math.Max(gapWidth, 1e-6), 0, 1),
        _ => 0.0
    };

    private static double NearMembership(double distance, double length) =>
        1.0 / (1.0 + Math.Pow(distance / Math.Max(1.0, 0.75 * length), 2));

    private static string AccessText(string status) => status switch
    {
        nameof(AccessStatus.Open) => "открыт",
        nameof(AccessStatus.Partial) => "частично перекрыт",
        nameof(AccessStatus.Blocked) => "перекрыт",
        "TrajectoryBlocked" => "нет свободной траектории",
        _ => "неизвестен"
    };

    private static string SpotLabel(string id, SpotTarget target) =>
        $"{id} (ряд {target.Row}, X {target.Bounds.X:F1}, ширина {target.Bounds.Width:F1} м)";

    private static bool DetectObstacle(PlannedTrajectory plan, double progress, VehiclePose pose,
        VehicleSize size, IReadOnlyList<ExpertObstacle> obstacles, out string? note)
    {
        note = null;
        if (obstacles.Count == 0) return false;
        double speed = Math.Abs(pose.Speed);
        double lookahead = Math.Clamp(0.85 + speed * 0.8 + speed * speed / (2 * 0.9), 0.85, 4.0);
        var current = Geometry.Corners(pose.X, pose.Y, size.Length, size.Width, pose.HeadingDegrees);
        double minAhead = double.PositiveInfinity;
        string? minId = null;
        foreach (var obstacle in obstacles)
        {
            var rect = Geometry.RectCorners(obstacle.Bounds);
            if (Geometry.PolygonsIntersect(current, rect)) continue;
            foreach (var point in plan.Points)
            {
                if (point.Distance <= progress + 0.02) continue;
                if (point.Distance > progress + lookahead) break;
                // Быстрый отсев по габаритам, затем точная проверка ОВВ.
                if (Math.Abs(point.X - (obstacle.Bounds.X + obstacle.Bounds.Width / 2)) >
                    obstacle.Bounds.Width / 2 + size.Length ||
                    Math.Abs(point.Y - (obstacle.Bounds.Y + obstacle.Bounds.Height / 2)) >
                    obstacle.Bounds.Height / 2 + size.Length) continue;
                var corners = Geometry.Corners(point.X, point.Y, size.Length, size.Width, point.HeadingDegrees);
                if (!Geometry.PolygonsIntersect(corners, rect)) continue;
                double ahead = point.Distance - progress;
                if (ahead < minAhead)
                {
                    minAhead = ahead;
                    minId = obstacle.Id;
                }
                break;
            }
        }
        if (minId == null) return false;
        note = $"объект {minId} на расстоянии {minAhead:F2} м впереди по траектории";
        return true;
    }

    private ControlCommand BuildCommand(string modeCode, ExpertInput input, PlannedTrajectory? plan,
        double progress, ManoeuvrePlanner planner, string goalCode, string? obstacleNote, out string phase)
    {
        var pose = input.Pose;
        switch (modeCode)
        {
            case "вперёд_к_старту":
            case "назад_к_старту":
            {
                bool reverse = modeCode == "назад_к_старту";
                if (plan == null)
                {
                    phase = "Подъезд к точке старта";
                    return ControlCommand.Park("точка старта недоступна");
                }
                double dist = Geometry.Distance(pose.X, pose.Y, plan.StartPose.X, plan.StartPose.Y);
                phase = reverse ? "Подъезд задним ходом к точке старта" : "Подъезд вперёд к точке старта";
                if (dist <= 0.015)
                    return ControlCommand.Park("точка старта достигнута");
                double cruise = reverse ? Math.Min(1.6, input.Settings.MaxSpeed * .5) : planner.CruiseSpeed;
                double speed = StraightSpeed(input, reverse, cruise, dist);
                if (Math.Abs(pose.Y - input.Settings.Y) > .05 || Math.Abs(pose.HeadingDegrees) > 2)
                    speed = Math.Min(speed, reverse ? .65 : 1.4);
                double steer = FollowSteering(plan, modeCode, progress, pose, reverse);
                var gear = reverse ? GearMode.Reverse : GearMode.Drive;
                double brake = 0;
                return MakeMoveCommand(gear, speed, steer, brake);
            }
            case "вперёд_вправо":
            case "вперёд_влево":
            case "назад_вправо":
            case "назад_влево":
            {
                if (plan == null)
                {
                    phase = ManoeuvreText.Title(modeCode);
                    return ControlCommand.Park("нет плана");
                }
                phase = modeCode == "назад_вправо" ? "Заезд задним ходом: руль вправо" : "Выравнивание задним ходом: руль влево";
                double speed = planner.SlowSpeed;
                if (!firstArcLatched)
                    speed = Math.Min(speed, Math.Max(.14, (plan.FirstArcEndDistance - progress) * 2.5));
                if (progress >= plan.TotalLength - 0.12) speed = Math.Min(speed, 0.18);
                if (plan.DriveIn) phase = ManoeuvreText.Title(modeCode);
                double steer = FollowSteering(plan, modeCode, progress, pose, !plan.DriveIn);
                return MakeMoveCommand(plan.DriveIn ? GearMode.Drive : GearMode.Reverse, speed, steer, 0);
            }
            case "выравнивание":
            {
                phase = "Выравнивание кузова";
                if (plan != null && progress < plan.TotalLength - 0.03)
                {
                    // Доводим кузов по оставшейся части последней дуги плана.
                    var ahead = plan.AtDistance(Math.Min(plan.TotalLength, progress + 0.06));
                    bool reverse = ahead?.Gear == GearMode.Reverse;
                    double rem = plan.TotalLength - progress;
                    double speed = Math.Min(planner.SlowSpeed, Math.Max(0.12, rem * 0.9));
                    double steer = FollowSteering(plan, "выравнивание", progress, pose, reverse);
                    return MakeMoveCommand(reverse ? GearMode.Reverse : GearMode.Drive, speed, steer, 0);
                }
                double heading = Geometry.NormalizeDegrees(pose.HeadingDegrees);
                if (Math.Abs(heading) <= 1.0) return ControlCommand.Park("курс выровнен");
                // Короткая доводка: вперёд с рулём в сторону выравнивания, если есть запас спереди,
                // иначе задним ходом с противоположным рулём.
                double finishX = plan?.FinishPose.X ?? pose.X;
                bool drive = pose.X <= finishX;
                double fallbackSteer = Math.Clamp((drive ? -2.0 : 2.5) * heading, -30, 30);
                return MakeMoveCommand(drive ? GearMode.Drive : GearMode.Reverse, 0.16, fallbackSteer, 0);
            }
            case "тормоз":
                phase = "Остановка и фиксация";
                return ControlCommand.Park("остановка в выбранном месте");
            case "парковка":
                phase = "Парковка завершена";
                return ControlCommand.Park("стоянка");
            case "аварийный_стоп":
                phase = "Стоп: препятствие на траектории";
                return ControlCommand.Park(obstacleNote ?? "препятствие на траектории");
            case "поиск_вперёд":
                phase = "Обследование улицы вперёд";
                return pose.Speed < -0.01 ? ControlCommand.Park("смена направления поиска") :
                    MakeMoveCommand(GearMode.Drive, StraightSpeed(input, false, 2.8), SearchSteering(input, false), 0);
            case "поиск_назад":
                phase = "Повторное обследование улицы задним ходом";
                return pose.Speed > 0.01 ? ControlCommand.Park("смена направления поиска") :
                    MakeMoveCommand(GearMode.Reverse, StraightSpeed(input, true, 1.4), SearchSteering(input, true), 0);
            case "ожидание":
            default:
                phase = goalCode == "поиск" ? "Поиск свободного места" : "Ожидание";
                return ControlCommand.Park(goalCode == "поиск" ? "поиск свободного места" : "ожидание");
        }
    }

    // Ограничиваем скорость по видимому пути, оставляя дистанцию на реакцию
    // и торможение с замедлением 2 м/с² до цели или края свободного коридора.
    private static double StraightSpeed(ExpertInput input, bool reverse, double cruise, double distance = double.PositiveInfinity)
    {
        var pose = input.Pose;
        var size = input.Settings.Size;
        bool right = (Math.Cos(Geometry.Rad(pose.HeadingDegrees)) > 0) != reverse;
        // У проверенной точки старта возле края улицы оставляем запас
        // до границы по плану. Полметра до других машин сохраняем всегда.
        double edge = right ? input.RoadLength - pose.X : pose.X;
        double clear = Math.Min(input.Settings.SensorRange + size.Length / 2,
            edge + (double.IsFinite(distance) ? .49 : 0));
        foreach (var obstacle in input.Obstacles)
        {
            var b = obstacle.Bounds;
            if (b.Y > pose.Y + size.Width / 2 + .2 || b.Y + b.Height < pose.Y - size.Width / 2 - .2) continue;
            double ahead = right ? b.X - pose.X : pose.X - b.X - b.Width;
            if (ahead < 0) continue;
            // Запас на сближение со встречной машиной в том же коридоре.
            double closing = Math.Max(0, right ? -obstacle.VelocityX : obstacle.VelocityX);
            clear = Math.Min(clear, ahead - closing * 1.5);
            if (closing > .3)
            {
                // На конфликтном участке оставляем время на встречный манёвр.
                double timeToMeet = Math.Max(0, ahead - size.Length) / closing;
                cruise = Math.Min(cruise, Math.Max(.7, timeToMeet * .4));
            }
        }
        double free = Math.Max(0, clear - size.Length / 2 - .5);
        double safe = Math.Sqrt(.25 + 4 * free) - .5;
        double approach = Math.Min(Math.Sqrt(4 * distance), Math.Max(.08, distance * 1.4));
        return Math.Min(Math.Min(input.Settings.MaxSpeed * (reverse ? .5 : 1), cruise), Math.Min(safe, approach));
    }

    private void AddSearchFacts(ExpertInput input, List<GivenFact> given)
    {
        if (!input.ContinuousSearch)
        {
            if (CanSearch(input, false, true))
                given.Add(new(Predicates.SearchClear, [], 1, "Впереди неизученное пространство и безопасный прямой проезд"));
            return;
        }

        // На динамической карте уже обследованный участок может снова освободиться.
        // Сохраняем направление до границы либо препятствия, чтобы не метаться.
        if (!CanSearch(input, searchReverse, false))
        {
            if (input.Obstacles.Any(o => o.Moving) &&
                CanSearch(input with { Obstacles = input.Obstacles.Where(o => !o.Moving).ToArray() }, searchReverse, false))
            {
                given.Add(new(Predicates.CrossingTraffic, [], 1, "Движущийся автомобиль перекрывает проезд"));
                return;
            }
            if (!CanSearch(input, !searchReverse, false)) return;
            searchReverse = !searchReverse;
        }
        if (searchReverse)
            given.Add(new(Predicates.SearchReverse, [], 1, "Безопасное возвращение вдоль улицы для повторного поиска"));
        else given.Add(new(Predicates.SearchClear, [], 1, "Безопасный проезд вперёд для повторного поиска"));
    }

    // После смены цели плавно возвращаемся на ось поиска.
    private static double SearchSteering(ExpertInput input, bool reverse)
    {
        double heading = Geometry.NormalizeDegrees(input.Pose.HeadingDegrees);
        bool west = Math.Abs(heading) > 90;
        double error = Geometry.NormalizeDegrees(heading - (west ? 180 : 0));
        double lateral = (input.Pose.Y - input.Settings.Y) * (west ? -1 : 1);
        return Math.Clamp(-18 * lateral - (reverse ? -2.5 : 2.5) * error, -25, 25);
    }

    private static bool CanSearch(ExpertInput input, bool reverse, bool requireUnknown)
    {
        var pose = input.Pose;
        double angle = Geometry.NormalizeDegrees(pose.HeadingDegrees);
        bool east = Math.Abs(angle) <= 12;
        if (!east && Math.Abs(Math.Abs(angle) - 180) > 12) return false;
        double direction = (east ? 1 : -1) * (reverse ? -1 : 1);
        // Если впереди уже обследована вся улица, ждём изменения обстановки.
        bool unknownAhead = input.Report.Rows.Any(row =>
        {
            double edge = direction > 0 ? input.RoadLength : 0;
            var areas = row.Gaps.Concat(row.Blocked).ToArray();
            return areas.Length == 0 || !areas.Any(a =>
                direction > 0 ? a.X + a.Width >= edge - 0.05 : a.X <= edge + 0.05);
        });
        if (requireUnknown && !unknownAhead) return false;
        double look = Math.Min(1.0, input.Settings.SensorRange / 3);
        double steer = Geometry.Rad(SearchSteering(input, reverse));
        double curvature = Math.Clamp(Math.Tan(steer) / Math.Max(.5, input.Settings.Size.Length * .6),
            -1 / input.Settings.TurningRadius, 1 / input.Settings.TurningRadius);
        double distance = reverse ? -look : look;
        double mid = Geometry.Rad(angle) + distance * curvature / 2;
        var corners = Geometry.Corners(pose.X + distance * Math.Cos(mid), pose.Y + distance * Math.Sin(mid),
            input.Settings.Size.Length + 0.2, input.Settings.Size.Width + 0.2, angle + Geometry.Deg(distance * curvature));
        var current = Geometry.Corners(pose.X, pose.Y,
            input.Settings.Size.Length, input.Settings.Size.Width, pose.HeadingDegrees);
        if (corners.Any(p => p.X < 0 || p.X > input.RoadLength || p.Y < 0 || p.Y > input.RoadWidth))
            return false;
        var swept = Geometry.ConvexHull(current.Concat(corners));
        return !input.Obstacles.Any(o => Geometry.PolygonsIntersect(swept, Geometry.RectCorners(o.Bounds)));
    }

    private static ControlCommand MakeMoveCommand(GearMode gear, double speed, double steeringDegrees, double brake)
    {
        string gearText = gear == GearMode.Drive ? "ВПЕРЁД" : gear == GearMode.Reverse ? "ЗАДНИЙ ХОД" : "СТОП";
        string steerDir = steeringDegrees > 0.6 ? "вправо" : steeringDegrees < -0.6 ? "влево" : "прямо";
        string text = gear == GearMode.Park
            ? $"СТОП · тормоз 100%"
            : $"{gearText} · v={speed:F2} м/с · руль {steeringDegrees:+0.0;-0.0;0.0}° ({steerDir}) · тормоз {brake * 100:F0}%";
        return new ControlCommand(gear, Math.Max(0, speed), steeringDegrees, brake, text);
    }

    private static bool NearParkingFinish(VehiclePose pose, VehicleSize size, Area gap) =>
        Math.Abs(Geometry.NormalizeDegrees(pose.HeadingDegrees)) <= 12 &&
        Geometry.RectContains(gap, Geometry.Corners(pose.X, pose.Y, size.Length, size.Width, pose.HeadingDegrees), 0.035);

    private ControlCommand? TryParkingCorrection(ExpertInput input, Area gap,
        double rearClearance, double frontClearance, double wheelbase)
    {
        double margin = input.Settings.Size.EndMargin;
        double heading = Geometry.NormalizeDegrees(input.Pose.HeadingDegrees);
        // Сколько пути нужно для выравнивания при полном вывороте.
        // Учитываем ещё и выбег при торможении, чтобы не перескочить нужный зазор.
        double maxSteer = Parking.Physics.VehiclePhysics.SteeringLimit(wheelbase, input.Settings.TurningRadius);
        double turn = Geometry.Rad(Math.Max(0, Math.Abs(heading) - .65));
        double minTravel = turn * wheelbase / Math.Tan(Geometry.Rad(maxSteer));
        double braking = input.Pose.Speed * input.Pose.Speed / 8;
        double required = minTravel + braking + .025;
        bool forwardFirst = correctionGear.HasValue ? correctionGear == GearMode.Drive :
            Math.Abs(input.Pose.Speed) > .01 ? input.Pose.Speed > 0 : frontClearance >= rearClearance;
        double space = forwardFirst ? frontClearance : rearClearance;
        double opposite = forwardFirst ? rearClearance : frontClearance;
        // Конечный запас нужен после выравнивания. В тесном месте проходим
        // дугу до безопасного предела и только затем центрируем кузов.
        double turningMargin = Math.Min(.15, margin);
        bool aligned = Math.Abs(heading) <= 1;
        if (aligned)
            forwardFirst = rearClearance < margin - .025;
        else if (opposite > space + .05 &&
                 (correctionGear == null ? space - margin < required : space <= turningMargin + braking + .025))
            forwardFirst = !forwardFirst;

        foreach (bool forward in new[] { forwardFirst, !forwardFirst })
        {
            double direction = forward ? 1 : -1;
            double room = (forward ? frontClearance : rearClearance) - (aligned ? margin : turningMargin);
            double deficit = margin - (forward ? rearClearance : frontClearance);
            // Угол подбираем по оставшемуся пути, сохраняя передачу до конца дуги.
            double distance = Math.Max(.04, Math.Min(room - .015, Math.Max(deficit, minTravel)));
            double steer = -Math.Sign(heading) * direction *
                Math.Min(maxSteer, Geometry.Deg(Math.Atan(wheelbase * turn / distance)));
            double speed = Math.Min(.24, Math.Max(.065, Math.Max(deficit, minTravel) * 1.8));
            var command = MakeMoveCommand(forward ? GearMode.Drive : GearMode.Reverse,
                Math.Min(speed, input.Settings.MaxSpeed * .5), steer, 0);
            var probe = new VehicleKinematics(input.Pose, wheelbase, input.Settings);
            var size = input.Settings.Size;
            bool safe = true;
            for (int step = 0; step < 6; step++)
            {
                probe.Apply(command, TimeSpan.FromSeconds(0.1));
                var corners = Geometry.Corners(probe.Pose.X, probe.Pose.Y, size.Length, size.Width, probe.Pose.HeadingDegrees);
                if (!Geometry.RectContains(gap, corners, 0.035) || corners.Any(p =>
                        p.X < 0 || p.X > input.RoadLength || p.Y < 0 ||
                        p.Y > input.RoadWidth + input.Rows * input.LaneWidth) ||
                    input.Obstacles.Any(o => Geometry.PolygonsIntersect(corners, Geometry.RectCorners(o.Bounds))))
                {
                    safe = false;
                    break;
                }
            }
            if (!safe) continue;
            correctionGear = command.Gear;
            if (input.Pose.Speed * direction < -.001)
                return ControlCommand.Park("Остановка перед сменой передачи");
            return command;
        }
        return null;
    }

    private static bool NextStepInsideBounds(VehiclePose pose, ControlCommand command, double wheelbase,
        VehicleSize size, PlanBounds bounds, string modeCode)
    {
        var probe = new VehicleKinematics(pose, wheelbase);
        probe.Apply(command, TimeSpan.FromSeconds(0.08));
        var corners = Geometry.Corners(probe.Pose.X, probe.Pose.Y, size.Length, size.Width,
            probe.Pose.HeadingDegrees);
        bool insideWorld = corners.All(c =>
            c.X >= -0.03 && c.X <= bounds.Length + 0.03 &&
            c.Y >= -0.03 && c.Y <= bounds.TotalHeight + 0.12);
        if (!insideWorld) return false;
        if (modeCode is "вперёд_к_старту" or "назад_к_старту")
        {
            bool insideRoad = corners.All(c =>
                c.X >= -0.03 && c.X <= bounds.Length + 0.03 &&
                c.Y >= -0.03 && c.Y <= bounds.RoadWidth + 0.08);
            if (!insideRoad) return false;
        }
        return true;
    }

    private static ManoeuvreSegment? FindModeSegment(PlannedTrajectory plan, string modeCode, double progress)
    {
        string? code = modeCode switch
        {
            "вперёд_к_старту" => "подъезд_вперёд",
            "назад_к_старту" => "подъезд_назад",
            "вперёд_вправо" or "вперёд_влево" => modeCode,
            "назад_вправо" => "заезд_вправо",
            "назад_влево" => "выравнивание_влево",
            _ => null
        };
        if (code != null)
        {
            var exact = plan.Segments.FirstOrDefault(s => s.Code == code);
            if (exact != null) return exact;
            if (modeCode is "вперёд_к_старту" or "назад_к_старту")
                return plan.Segments.FirstOrDefault(s => s.Code is "подъезд_вперёд" or "подъезд_назад");
            var gear = modeCode == "вперёд_к_старту" ? GearMode.Drive : GearMode.Reverse;
            return plan.Segments.LastOrDefault(s => s.Gear == gear);
        }
        return plan.Segments.FirstOrDefault(s =>
                   progress >= s.StartDistance - 0.03 && progress <= s.EndDistance + 0.03)
               ?? plan.Segments.LastOrDefault();
    }

    private static PathPoint SegmentPoint(ManoeuvreSegment segment, double distance)
    {
        var points = segment.Points;
        if (distance <= points[0].Distance) return points[0];
        for (int i = 1; i < points.Count; i++)
        {
            if (points[i].Distance < distance) continue;
            var a = points[i - 1];
            var b = points[i];
            double span = b.Distance - a.Distance;
            double t = span < 1e-9 ? 1 : Math.Clamp((distance - a.Distance) / span, 0, 1);
            return b with
            {
                X = a.X + (b.X - a.X) * t,
                Y = a.Y + (b.Y - a.Y) * t,
                HeadingDegrees = a.HeadingDegrees +
                    Geometry.NormalizeDegrees(b.HeadingDegrees - a.HeadingDegrees) * t,
                Distance = distance
            };
        }
        return points[^1];
    }

    private static double FollowSteering(PlannedTrajectory plan, string modeCode,
        double progress, VehiclePose pose, bool reverse)
    {
        var segment = FindModeSegment(plan, modeCode, progress);
        if (segment == null || segment.Points.Count == 0) return 0;
        double pathDistance = Math.Clamp(progress, segment.StartDistance, segment.EndDistance);
        var pathPoint = SegmentPoint(segment, pathDistance);
        double theta = Geometry.Rad(pathPoint.HeadingDegrees);
        double dx = pose.X - pathPoint.X, dy = pose.Y - pathPoint.Y;
        double lateral = -dx * Math.Sin(theta) + dy * Math.Cos(theta);
        double headingError = Geometry.NormalizeDegrees(pose.HeadingDegrees - pathPoint.HeadingDegrees);
        double feedbackSign = reverse ? -1 : 1;
        double steer = pathPoint.SteeringDegrees - 45.0 * lateral - feedbackSign * 2.0 * headingError;
        return Math.Clamp(steer, -70, 70);
    }

    private static string BuildPhaseText(string maneuverCode, SpotData? chosen, PlannedTrajectory? plan, double progress)
    {
        string spot = chosen != null ? $" · {chosen.Id}" : "";
        return maneuverCode switch
        {
            "подъезд_вперёд" => "Подъезд вперёд к точке старта" + spot,
            "подъезд_назад" => "Подъезд задним ходом к точке старта" + spot,
            "заезд_вправо" => "Заезд задним ходом: руль вправо" + spot,
            "выравнивание_влево" => "Выравнивание задним ходом: руль влево" + spot,
            "выравнивание" => "Выравнивание кузова" + spot,
            "коррекция_в_месте" => "Финальная коррекция положения и курса" + spot,
            "остановка" => "Остановка в выбранном месте" + spot,
            "завершено" => "Парковка завершена" + spot,
            "стоп_препятствие" => "Стоп: препятствие на траектории" + spot,
            "ожидание" => "Поиск свободного места",
            "поиск_вперёд" => "Обследование улицы вперёд",
            "поиск_назад" => "Повторное обследование улицы задним ходом",
            _ => ManoeuvreText.Title(maneuverCode)
        };
    }

    private static IReadOnlyList<MembershipValue> BuildMembership(IReadOnlyList<FactInfo> facts, SpotData? chosen, bool obstacle)
    {
        double Get(string predicate)
        {
            if (chosen == null) return 0;
            return facts.LastOrDefault(f => f.Predicate == predicate && f.Terms.Count > 0 && f.Terms[0] == chosen.Id)?.Degree ?? 0;
        }
        if (chosen == null)
        {
            return
            [
                new("Пригодность места", 0, "нет выбранного места"),
                new("Риск препятствия", obstacle ? 1 : 0, "препятствие на траектории")
            ];
        }
        return
        [
            new("Свободность места", Get(Predicates.Free), "место свободно"),
            new("Открытость проезда", Get(Predicates.AccessOpen), "проезд открыт"),
            new("Помещается по габаритам", Get(Predicates.Fits), "габариты помещаются"),
            new("Запас длины", Get(Predicates.Room), "запас больше — степень выше"),
            new("Оценка среды", Get(Predicates.Score), "запас + близость по данным анализатора"),
            new("Близость к авто", Get(Predicates.Near), "чем ближе, тем выше"),
            new("Пригодность", Get(Predicates.Suitable), "нечёткий вывод R01"),
            new("Предпочтительность", Get(Predicates.Preferred), "нечёткий вывод R02"),
            new("Риск препятствия", obstacle ? 1 : 0, "препятствие на траектории")
        ];
    }

    private static IReadOnlyList<SpotAssessment> BuildAssessments(List<SpotData> spots, IReadOnlyList<FactInfo> facts,
        string? chosenId, string? previousIdAfter)
    {
        double Degree(string predicate, string id) =>
            facts.LastOrDefault(f => f.Predicate == predicate && f.Terms.Count > 0 && f.Terms[0] == id)?.Degree ?? 0;
        var list = new List<SpotAssessment>();
        foreach (var s in spots)
        {
            double suitable = Degree(Predicates.Suitable, s.Id);
            double preferred = Degree(Predicates.Preferred, s.Id);
            double free = Degree(Predicates.Free, s.Id);
            double access = Degree(Predicates.AccessOpen, s.Id);
            double fit = Degree(Predicates.Fits, s.Id);
            double room = Degree(Predicates.Room, s.Id);
            string reason;
            if (s.BlockedByObject)
                reason = $"перекрыто объектом {s.BlockingObject}";
            else if (free < 0.5)
                reason = s.Candidate == null ? "занято / нет обзора" : "место занято";
            else if (fit < 0.5) reason = "не помещается по габаритам";
            else if (access < 0.5) reason = $"проезд: {AccessText(s.AccessStatus).ToLowerInvariant()} (μ={access:F2})";
            else if (room < 0.5) reason = "недостаточный запас длины";
            else if (preferred < 0.05) reason = "низкая оценка среды";
            else reason = $"пригодно μ={suitable:F2}, предпочтительно μ={preferred:F2}, запас {s.Extra:F2} м";
            if (s.Id == chosenId) reason = "ВЫБРАНО: " + reason;
            else if (s.WasPrevious) reason = "прежняя цель: " + reason;
            list.Add(new SpotAssessment(s.Id, s.Row, s.Gap, free, access, fit, room, suitable, preferred,
                s.Id == chosenId, s.WasPrevious, reason,
                s.AccessStatus == "TrajectoryBlocked" ? s.Candidate?.Candidate.Gap : null));
        }
        return list;
    }

    private static string BuildInferenceText(InferenceResult inference, string? chosenKey, string? chosenId,
        string goalCode, string maneuverCode, string modeCode)
    {
        var lines = new List<string>();
        var map = inference.Facts.ToDictionary(f => f.Key);
        if (chosenKey != null && map.ContainsKey(chosenKey))
        {
            lines.Add("=== ЦЕПОЧКА ВЫВОДА (ПОЧЕМУ ВЫБРАНО МЕСТО) ===");
            var seen = new HashSet<string>();
            void Walk(string key, int level)
            {
                if (!map.TryGetValue(key, out var fact) || level > 6) return;
                string pad = new(' ', level * 2);
                string origin = fact.IsGiven
                    ? "факт наблюдения"
                    : $"вывод {fact.RuleId} «{fact.RuleName}»";
                lines.Add($"{pad}{(level == 0 ? "►" : "←")} {fact.Display}  μ={fact.Degree:F2}  ({origin})");
                if (!seen.Add(key)) return;
                foreach (var premise in fact.PremiseKeys) Walk(premise, level + 1);
            }
            Walk(chosenKey, 0);
        }
        else
        {
            lines.Add("=== ВЫВОД ===");
            lines.Add("► Пригодных мест не выведено: нет факта «выбрано(?м)».");
        }

        if (inference.Conflicts.Count > 0)
        {
            lines.Add("");
            lines.Add("=== РАЗРЕШЕНИЕ КОНФЛИКТОВ ===");
            foreach (var conflict in inference.Conflicts)
            {
                lines.Add($"• {conflict.Predicate}: победитель {conflict.Winner}");
                foreach (var loser in conflict.Losers) lines.Add($"    отклонено: {loser}");
                lines.Add($"    правило: {conflict.Reason}");
            }
        }

        lines.Add("");
        lines.Add("=== ИТОГОВЫЕ ЗАКЛЮЧЕНИЯ ===");
        var goalFact = inference.Facts.LastOrDefault(f => f.Predicate == Predicates.Goal);
        var maneuverFact = inference.Facts.LastOrDefault(f => f.Predicate == Predicates.Manoeuvre);
        var modeFact = inference.Facts.LastOrDefault(f => f.Predicate == Predicates.ControlMode);
        if (goalFact != null)
            lines.Add($"ЦЕЛЬ: {goalFact.Display} μ={goalFact.Degree:F2} — {goalFact.RuleId} «{goalFact.RuleName}» (требования: {PremiseText(goalFact, map)})");
        if (maneuverFact != null)
            lines.Add($"МАНЁВР: {maneuverFact.Display} μ={maneuverFact.Degree:F2} — {maneuverFact.RuleId} «{maneuverFact.RuleName}» (требования: {PremiseText(maneuverFact, map)})");
        if (modeFact != null)
            lines.Add($"КОМАНДА: {modeFact.Display} μ={modeFact.Degree:F2} — {modeFact.RuleId} «{modeFact.RuleName}» (из манёвра: {PremiseText(modeFact, map)})");

        var activeRules = inference.Applications.Where(a => a.Status == RuleApplicationStatus.Fired).ToList();
        if (activeRules.Count > 0)
        {
            lines.Add("");
            lines.Add("=== СРАБОТАВШИЕ ПРАВИЛА (ПОДСТАНОВКА) ===");
            foreach (var app in activeRules)
                lines.Add($"• {app.RuleId} «{app.RuleName}»: {app.Instantiation}  ⇒ μ={app.Degree:F2}");
        }
        var rejected = inference.Applications.Where(a => a.Status == RuleApplicationStatus.RejectedByConflict).ToList();
        if (rejected.Count > 0)
        {
            lines.Add("");
            lines.Add("=== ОТКЛОНЁННЫЕ КОНФЛИКТНЫЕ ВЫВОДЫ ===");
            foreach (var app in rejected)
                lines.Add($"• {app.RuleId} «{app.RuleName}»: {app.Instantiation}  (μ={app.Degree:F2}) — {app.ConflictNote}");
        }
        return string.Join("\n", lines);
    }

    private static string PremiseText(FactInfo fact, Dictionary<string, FactInfo> map) =>
        fact.PremiseKeys.Count == 0
            ? "—"
            : string.Join(", ", fact.PremiseKeys.Select(k => map.TryGetValue(k, out var p) ? $"{p.Display} μ={p.Degree:F2}" : k));
}
