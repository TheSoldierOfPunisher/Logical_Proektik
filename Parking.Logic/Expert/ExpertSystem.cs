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
    public bool Completed => completed;

    public ExpertSystem()
    {
        engine = new InferenceEngine(knowledgeBase);
        planner = new ManoeuvrePlanner(new VehicleSize(0, 0, 0), 1);
    }

    // Сброс исполнительной части (например, при ручном перемещении автомобиля ползунком).
    public void ResetExecution()
    {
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

    public ExpertOutcome Process(ExpertInput input)
    {
        // Планировщик зависит от габаритов и максимальной скорости автомобиля.
        var carSize = input.Settings.Size;
        var activePlanner = new ManoeuvrePlanner(carSize, input.Settings.MaxSpeed);
        var planBounds = new PlanBounds(input.RoadLength, input.RoadWidth,
            input.RoadWidth + input.Rows * input.LaneWidth);
        double length = carSize.Length, width = carSize.Width, margin = carSize.EndMargin;

        var given = new List<GivenFact>();
        var spots = new List<SpotData>();
        var spotById = new Dictionary<string, SpotData>();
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

            var data = new SpotData
            {
                Id = spotId, Row = candidate.Row, Gap = gap, Target = SpotTarget.From(candidate),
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
                if (check.Occupancy == SpotOccupancy.Unknown)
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
            double lengthRoom = 0.6 + 0.4 * Math.Clamp(data.Extra / Math.Max(0.5, 0.75 * length), 0, 1);
            if (data.Candidate != null)
            {
                var c = data.Candidate;
                data.Extra = Math.Max(0, data.Gap.Width - length - 2 * margin);
                data.FitsBySize = GapDetector.Fits(data.Gap, length, width, margin);
                data.Fit = data.FitsBySize ? 1 : 0;
                data.Room = data.FitsBySize ? lengthRoom : 0;
                data.Access = AccessMembership(c.Access.Status, c.Access.LongestOpening, data.Gap.Width);
                data.AccessStatus = c.Access.Status.ToString();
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
        if (chosen != null)
        {
            string signature = SpotSignature(chosen.Target);
            bool targetChanged = plan == null || planTargetId != chosen.Id || !plan.Feasible;
            if (targetChanged || plan == null)
            {
                plan = activePlanner.Plan(input.Pose, input.Settings, chosen.Target, input.Obstacles, planBounds);
                planTargetId = chosen.Id;
                planSignature = signature;
                progress = 0;
                nearestHint = 0;
                entryLatched = false;
                firstArcLatched = false;
            }
            else
            {
                var (index, dist) = plan.Nearest(input.Pose.X, input.Pose.Y, nearestHint);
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
            double targetCx = plan?.FinishPose.X ?? (gap.X + gap.Width / 2);
            double targetCy = plan?.FinishPose.Y ?? (gap.Y + gap.Height / 2);
            bool inPlace = Geometry.RectContains(gap, corners, 0.03) &&
                           Math.Abs(input.Pose.X - targetCx) <= 0.35 &&
                           Math.Abs(input.Pose.Y - targetCy) <= 0.35 &&
                           Math.Abs(Geometry.NormalizeDegrees(input.Pose.HeadingDegrees)) <= 30;
            bool aligned = Math.Abs(Geometry.NormalizeDegrees(input.Pose.HeadingDegrees)) <= 2.5;
            bool stopped = Math.Abs(input.Pose.Speed) <= 0.03;
            double distToStart = Geometry.Distance(input.Pose.X, input.Pose.Y, plan!.StartPose.X, plan.StartPose.Y);
            bool hasReverse = plan.HasReverseStage;
            double headingNorm = Math.Abs(Geometry.NormalizeDegrees(input.Pose.HeadingDegrees));
            bool canStartEntry = hasReverse &&
                ((distToStart <= 0.12 && Math.Abs(input.Pose.Speed) <= 0.6 && headingNorm <= 10) ||
                 progress > plan.EntryStartDistance + 0.06);
            if (canStartEntry) entryLatched = true;
            bool entryStarted = hasReverse && entryLatched;
            bool atStart = distToStart <= 0.16;
            bool hasFirstArc = plan.FirstArcEndDistance > plan.EntryStartDistance + 1e-4;
            if (hasFirstArc && progress >= plan.FirstArcEndDistance - 0.03) firstArcLatched = true;
            bool firstArcDone = hasFirstArc && firstArcLatched;
            obstacleOnPath = DetectObstacle(plan, progress, input.Pose, carSize, input.Obstacles, out obstacleNote);

            string sid = chosen.Id;
            if (atStart) given.Add(new(Predicates.AtStart, [], 1, $"До точки старта {distToStart:F2} м"));
            if (entryStarted) given.Add(new(Predicates.EntryStarted, [], 1, "Точка старта достигнута — начат заезд"));
            if (firstArcDone) given.Add(new(Predicates.FirstArcDone, [], 1, "Первая дуга заднего хода пройдена"));
            if (inPlace) given.Add(new(Predicates.InPlace, [sid], 1, "Кузов в границах выбранного места"));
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
        if (plan != null && !plan.Feasible && command.Gear != GearMode.Park)
            command = ControlCommand.Park("нет допустимой траектории в границах дороги");
        if (plan != null && command.Gear != GearMode.Park &&
            !NextStepInsideBounds(input.Pose, command, activePlanner.Wheelbase, carSize, planBounds, modeCode))
            command = ControlCommand.Park("защита границы дороги");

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
        if (obstacleOnPath && chosen != null)
            stop = $"Препятствие на траектории: {obstacleNote ?? "объект впереди"} — движение остановлено до устранения.";
        else if (chosen == null)
            stop = previousTarget == null && occupiedOldId == null
                ? "Пригодных мест для парковки в зоне обзора нет — ожидание."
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

        return new ExpertOutcome(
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
                if (dist <= 0.05)
                    return ControlCommand.Park("точка старта достигнута");
                double cruise = reverse ? planner.SlowSpeed : planner.CruiseSpeed;
                double speed = Math.Min(cruise, Math.Max(0.08, dist * 1.4));
                double steer = FollowSteering(plan, modeCode, progress, pose, reverse);
                var gear = reverse ? GearMode.Reverse : GearMode.Drive;
                double brake = 0;
                return MakeMoveCommand(gear, speed, steer, brake);
            }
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
                if (progress >= plan.TotalLength - 0.12) speed = Math.Min(speed, 0.18);
                double steer = FollowSteering(plan, modeCode, progress, pose, true);
                return MakeMoveCommand(GearMode.Reverse, speed, steer, 0);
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
            case "ожидание":
            default:
                phase = goalCode == "поиск" ? "Поиск свободного места" : "Ожидание";
                return ControlCommand.Park(goalCode == "поиск" ? "поиск свободного места" : "ожидание");
        }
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
            "остановка" => "Остановка в выбранном месте" + spot,
            "завершено" => "Парковка завершена" + spot,
            "стоп_препятствие" => "Стоп: препятствие на траектории" + spot,
            "ожидание" => "Поиск свободного места",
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
                s.Id == chosenId, s.WasPrevious, reason));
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
