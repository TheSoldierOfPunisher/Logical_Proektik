namespace Parking.Logic.Expert.Knowledge;

// База знаний предметной области «параллельная парковка».
// Правила заданы в декларативной форме: посылки (с порогами) ⇒ заключение.
public static class ParkingKnowledgeBase
{
    public const string Evaluation = "Оценка мест";
    public const string Selection = "Выбор места";
    public const string Goal = "Цель";
    public const string Manoeuvre = "Манёвр";
    public const string Command = "Команда";

    private const string M = "?м";

    private static Literal P(string predicate, params string[] terms) => new(predicate, terms);
    private static Literal P(string predicate, double threshold, params string[] terms) => new(predicate, terms, false, threshold);
    private static Literal N(string predicate, double threshold = 0.5, params string[] terms) => new(predicate, terms, true, threshold);
    private static Literal C(string keyword) => new(keyword, []);

    public static KnowledgeBase Create()
    {
        var rules = new List<Rule>();

        // ── Слой 1. Нечёткая оценка пригодности мест ─────────────────────────
        rules.Add(new("R01", "Пригодность места", Evaluation,
            [P(Predicates.Free, 0.5, M), P(Predicates.Fits, 0.5, M), P(Predicates.AccessOpen, 0.5, M), P(Predicates.Room, 0.5, M)],
            P(Predicates.Suitable, M), Strength: 1.0,
            Explanation: "Место свободно, автомобиль помещается, проезд открыт и запас длины приемлем."));

        rules.Add(new("R02", "Предпочтительность места", Evaluation,
            [P(Predicates.Suitable, 0.5, M), P(Predicates.Score, 0.05, M)],
            P(Predicates.Preferred, M), Strength: 1.0,
            Explanation: "Место пригодно, а его оценка среды (запас + близость) высока."));

        rules.Add(new("R03", "Появление выбора", Evaluation,
            [P(Predicates.Chosen, 0.05, M)],
            P(Predicates.HasChoice), Strength: 1.0,
            Explanation: "Выбрано хотя бы одно место — цель поиска достигнута."));

        rules.Add(new("R04", "Занятие выбранного места", Evaluation,
            [P(Predicates.SelectedBefore, 0.5, M), P(Predicates.Occupied, 0.5, M)],
            P(Predicates.OccupiedAfterChoice, M), Strength: 1.0,
            Explanation: "Ранее выбранное место перестало быть свободным."));

        rules.Add(new("R05", "Требуется перепланирование", Evaluation,
            [P(Predicates.OccupiedAfterChoice, 0.5, M)],
            P(Predicates.NeedsReplan, M), Strength: 1.0,
            Explanation: "Прежняя цель недействительна — запускается перепланирование."));

        // ── Слой 2. Выбор конфликтующих кандидатов (правила выбора) ─────────
        rules.Add(new("S04", "Выбор у бордюра до начала заезда", Selection,
            [P(Predicates.Preferred, 0.05, M), P(Predicates.Curbside, 0.5, M)],
            P(Predicates.Chosen, M), Priority: 25, Kind: RuleKind.Selection,
            Explanation: "Через свободное место можно припарковаться у бордюра, оставив первый ряд открытым."));

        rules.Add(new("S01", "Удержание прежнего выбора", Selection,
            [P(Predicates.Preferred, 0.05, M), P(Predicates.SelectedBefore, 0.5, M)],
            P(Predicates.Chosen, M), Priority: 20, Kind: RuleKind.Selection,
            Explanation: "Ранее выбранное место всё ещё пригодно — удерживаем его без смены цели."));

        rules.Add(new("S02", "Максимальная предпочтительность", Selection,
            [P(Predicates.Preferred, 0.05, M)],
            P(Predicates.Chosen, M), Priority: 10, Kind: RuleKind.Selection,
            Explanation: "Из всех предпочтительных мест выбирается место с максимальной степенью принадлежности."));

        rules.Add(new("S03", "Приоритет второго ряда", Selection,
            [P(Predicates.Preferred, 0.05, M), P(Predicates.SecondRow, 0.5, M)],
            P(Predicates.Chosen, M), Priority: 15, Kind: RuleKind.Selection,
            Explanation: "Свободный второй ряд выбирается первым, если проверена траектория заезда без пересечений."));

        // ── Слой 3. Целевые состояния ────────────────────────────────────────
        rules.Add(new("G01", "Парковка завершена", Goal,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.InPlace, 0.9, M), C(Predicates.Aligned), P(Predicates.Stopped, 0.9)],
            P(Predicates.Goal, "завершено", M), Priority: 100,
            Explanation: "Автомобиль целиком в выбранном месте, курс выровнен, скорость погашена."));

        rules.Add(new("G02", "Стоп из-за препятствия", Goal,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.ObstacleOnPath, 0.5)],
            P(Predicates.Goal, "стоп_препятствие", M), Priority: 95,
            Explanation: "На планируемой траектории обнаружено препятствие — нужна безопасная остановка."));

        rules.Add(new("G07", "Коррекция в парковочном месте", Goal,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.ParkingCorrection, 0.5, M)],
            P(Predicates.Goal, "выравнивание", M), Priority: 96,
            Explanation: "Кузов почти встал в место. Выполняем проверенную коррекцию положения и курса."));

        rules.Add(new("G03", "Остановка в месте", Goal,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.InPlace, 0.9, M), C(Predicates.Aligned), N(Predicates.Stopped)],
            P(Predicates.Goal, "остановка", M), Priority: 90,
            Explanation: "Место достигнуто и курс выровнен, остаётся погасить скорость."));

        rules.Add(new("G04", "Выравнивание в месте", Goal,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.InPlace, 0.9, M), N(Predicates.Aligned)],
            P(Predicates.Goal, "выравнивание", M), Priority: 85,
            Explanation: "Автомобиль в границах места, но курс не выровнен."));

        rules.Add(new("G05", "Заезд в выбранное место", Goal,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.EntryStarted, 0.5), N(Predicates.InPlace, 0.9, M)],
            P(Predicates.Goal, "заезд", M), Priority: 80,
            Explanation: "Точка старта достигнута — выполняется запланированный заезд."));

        rules.Add(new("G06", "Подъезд к месту", Goal,
            [P(Predicates.Chosen, 0.05, M), N(Predicates.EntryStarted), N(Predicates.InPlace, 0.9, M)],
            P(Predicates.Goal, "подъезд", M), Priority: 70,
            Explanation: "Место выбрано, нужно подъехать к точке начала манёвра."));

        rules.Add(new("G10", "Поиск свободного места", Goal,
            [N(Predicates.HasChoice, 0.05)],
            P(Predicates.Goal, "поиск", "-"), Priority: 1,
            Explanation: "Нет пригодных мест в зоне обзора — цель состоит в поиске."));

        // ── Слой 4. Выбор манёвра (исключающие правила по приоритету) ────────
        rules.Add(new("M01", "Аварийная остановка", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.ObstacleOnPath, 0.5)],
            P(Predicates.Manoeuvre, M, "стоп_препятствие"), Priority: 100,
            Explanation: "Препятствие на траектории отменяет движение: торможение до выяснения обстановки."));

        rules.Add(new("M11", "Финальная коррекция", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.ParkingCorrection, 0.5, M)],
            P(Predicates.Manoeuvre, M, "коррекция_в_месте"), Priority: 101,
            Explanation: "Направление движения выбирается по свободному запасу перед машиной и позади неё."));

        rules.Add(new("M02", "Завершение манёвра", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.InPlace, 0.9, M), C(Predicates.Aligned), P(Predicates.Stopped, 0.9)],
            P(Predicates.Manoeuvre, M, "завершено"), Priority: 90,
            Explanation: "Все условия успешной парковки выполнены."));

        rules.Add(new("M03", "Остановка и фиксация", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.InPlace, 0.9, M), C(Predicates.Aligned), N(Predicates.Stopped)],
            P(Predicates.Manoeuvre, M, "остановка"), Priority: 85,
            Explanation: "Автомобиль встал в место ровно — включаем тормоз."));

        rules.Add(new("M04", "Выравнивание кузова", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), P(Predicates.InPlace, 0.9, M), N(Predicates.Aligned)],
            P(Predicates.Manoeuvre, M, "выравнивание"), Priority: 80,
            Explanation: "Нужно довернуть кузов до курса парковочного ряда."));

        rules.Add(new("M05", "Выравнивание рулём влево", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), N(Predicates.DriveIn), P(Predicates.FirstArcDone, 0.5), N(Predicates.InPlace, 0.9, M)],
            P(Predicates.Manoeuvre, M, "выравнивание_влево"), Priority: 75,
            Explanation: "Первая дуга пройдена — задним ходом с рулём влево выравниваем автомобиль в ряд."));

        rules.Add(new("M06", "Заезд задним ходом с рулём вправо", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), N(Predicates.DriveIn), P(Predicates.EntryStarted, 0.5), N(Predicates.FirstArcDone, 0.5)],
            P(Predicates.Manoeuvre, M, "заезд_вправо"), Priority: 70,
            Explanation: "Точка старта достигнута — задним ходом с рулём вправо заводим корму в промежуток."));

        rules.Add(new("M14", "Въезд передним ходом", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), C(Predicates.DriveIn), C(Predicates.EntryStarted), N(Predicates.FirstArcDone)],
            P(Predicates.Manoeuvre, M, "вперёд_вправо"), Priority: 70,
            Explanation: "Нет безопасного старта задним ходом. Въезжаем передним ходом по проверенной дуге."));
        rules.Add(new("M15", "Завершение въезда передним ходом", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), C(Predicates.DriveIn), C(Predicates.FirstArcDone), N(Predicates.InPlace, 0.9, M)],
            P(Predicates.Manoeuvre, M, "вперёд_влево"), Priority: 75,
            Explanation: "На второй дуге возвращаем кузов параллельно бордюру."));

        rules.Add(new("M07", "Подъезд вперёд к точке старта", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), N(Predicates.EntryStarted), C(Predicates.StartAhead)],
            P(Predicates.Manoeuvre, M, "подъезд_вперёд"), Priority: 60,
            Explanation: "Точка начала заезда впереди — двигаемся к ней передним ходом."));

        rules.Add(new("M08", "Подъезд задним ходом к точке старта", Manoeuvre,
            [P(Predicates.Chosen, 0.05, M), N(Predicates.EntryStarted), C(Predicates.StartBehind)],
            P(Predicates.Manoeuvre, M, "подъезд_назад"), Priority: 60,
            Explanation: "Точка начала заезда позади — подаём автомобиль к ней задним ходом."));

        rules.Add(new("M13", "Пропустить движущийся автомобиль", Manoeuvre,
            [N(Predicates.HasChoice, 0.05), C(Predicates.CrossingTraffic)],
            P(Predicates.Manoeuvre, "-", "уступить"), Priority: 8,
            Explanation: "Движущийся автомобиль пересекает путь поиска. Продолжим после освобождения проезда."));

        rules.Add(new("M09", "Ожидание места", Manoeuvre,
            [N(Predicates.HasChoice, 0.05), N(Predicates.SearchClear), N(Predicates.SearchReverse)],
            P(Predicates.Manoeuvre, "-", "ожидание"), Priority: 5,
            Explanation: "Пригодных мест нет — автомобиль остаётся неподвижным."));
        rules.Add(new("M10", "Обследование улицы", Manoeuvre,
            [N(Predicates.HasChoice, 0.05), C(Predicates.SearchClear)],
            P(Predicates.Manoeuvre, "-", "поиск_вперёд"), Priority: 6,
            Explanation: "Впереди есть необследованный участок и безопасный путь к нему."));
        rules.Add(new("M12", "Повторное обследование улицы", Manoeuvre,
            [N(Predicates.HasChoice, 0.05), C(Predicates.SearchReverse)],
            P(Predicates.Manoeuvre, "-", "поиск_назад"), Priority: 6,
            Explanation: "Автомобиль обследует улицу в обратном направлении, поскольку обстановка меняется."));

        // ── Слой 5. Формирование режима управления ──────────────────────────
        AddMode(rules, "C01", "подъезд_вперёд", "вперёд_к_старту", "Движение вперёд к точке старта с рулём по курсу.");
        AddMode(rules, "C02", "подъезд_назад", "назад_к_старту", "Движение задним ходом к точке старта.");
        AddMode(rules, "C03", "заезд_вправо", "назад_вправо", "Задний ход, руль вправо (первая дуга заезда).");
        AddMode(rules, "C04", "выравнивание_влево", "назад_влево", "Задний ход, руль влево (вторая дуга, выравнивание).");
        AddMode(rules, "C05", "выравнивание", "выравнивание", "Малый ход с подруливанием до нулевого угла.");
        AddMode(rules, "C06", "остановка", "тормоз", "Торможение до полной остановки.");
        AddMode(rules, "C07", "завершено", "парковка", "Стояночный тормоз, передача Park.");
        AddMode(rules, "C08", "стоп_препятствие", "аварийный_стоп", "Экстренное торможение и удержание.");
        AddMode(rules, "C09", "ожидание", "ожидание", "Ожидание без движения.");
        AddMode(rules, "C10", "поиск_вперёд", "поиск_вперёд", "Медленное движение вперёд для обследования улицы.");
        AddMode(rules, "C11", "коррекция_в_месте", "коррекция_в_месте", "Малая скорость и подруливание в свободную сторону.");
        AddMode(rules, "C14", "вперёд_вправо", "вперёд_вправо", "Медленный въезд с поворотом вправо.");
        AddMode(rules, "C15", "вперёд_влево", "вперёд_влево", "Выравнивание с поворотом влево.");
        AddMode(rules, "C13", "уступить", "ожидание", "Торможение перед движущимся автомобилем.");
        AddMode(rules, "C12", "поиск_назад", "поиск_назад", "Безопасное движение задним ходом для повторного обследования.");

        return new KnowledgeBase(rules, [Predicates.Chosen, Predicates.Goal, Predicates.Manoeuvre, Predicates.ControlMode]);
    }

    private static void AddMode(List<Rule> rules, string id, string manoeuvre, string mode, string text) =>
        rules.Add(new(id, "Режим управления: " + mode, Command,
            [new Literal(Predicates.Manoeuvre, ["?м", manoeuvre], false, 0.05)],
            new Literal(Predicates.ControlMode, [mode]),
            Priority: 10, Explanation: text));
}
