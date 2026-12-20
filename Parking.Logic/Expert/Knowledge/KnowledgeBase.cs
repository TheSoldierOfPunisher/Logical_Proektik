namespace Parking.Logic.Expert.Knowledge;

public static class Predicates
{
    // Факты, поставляемые модулем анализа среды и датчиков
    public const string Free = "свободно";
    public const string Occupied = "занято";
    public const string NoView = "нет_обзора";
    public const string Fits = "помещается";
    public const string Room = "запас";
    public const string AccessOpen = "проезд_открыт";
    public const string Score = "оценка";
    public const string Near = "близко";
    public const string SelectedBefore = "выбрано_ранее";
    public const string Curbside = "проезд_к_бордюру";
    public const string SecondRow = "второй_ряд_достижим";
    public const string SearchClear = "можно_продолжить_поиск";
    public const string CrossingTraffic = "транспорт_на_пути";
    public const string SearchReverse = "поиск_задним_ходом";
    public const string OccupiedAfterChoice = "занято_после_выбора";
    public const string ObstacleOnPath = "препятствие_на_траектории";

    // Факты о текущем положении автомобиля относительно плана
    public const string AtStart = "в_точке_старта";
    public const string DriveIn = "въезд_передним_ходом";
    public const string EntryStarted = "заезд_начат";
    public const string FirstArcDone = "пройдена_дуга_1";
    public const string InPlace = "в_месте";
    public const string ParkingCorrection = "коррекция_в_месте";
    public const string Aligned = "курс_выровнен";
    public const string Stopped = "остановлен";
    public const string StartAhead = "старт_впереди";
    public const string StartBehind = "старт_позади";

    // Выводимые факты
    public const string Suitable = "пригодно";
    public const string Preferred = "предпочтительно";
    public const string Chosen = "выбрано";
    public const string HasChoice = "есть_выбор";
    public const string NeedsReplan = "нужно_перепланирование";
    public const string Goal = "цель";
    public const string Manoeuvre = "маневр";
    public const string ControlMode = "режим";
}

public sealed class KnowledgeBase
{
    public IReadOnlyList<Rule> Rules { get; }
    public IReadOnlyCollection<string> ExclusivePredicates { get; }

    public KnowledgeBase(IEnumerable<Rule> rules, IEnumerable<string>? exclusive = null)
    {
        Rules = rules.ToArray();
        ExclusivePredicates = (exclusive ?? []).ToHashSet();
    }

    public IEnumerable<Rule> ByCategory(string category) => Rules.Where(r => r.Category == category);
}
