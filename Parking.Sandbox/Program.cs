using Parking.Logic.Analysis;
using Parking.Contracts;
using Parking.Logic.World;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"OK  {name}");
}

var settings = new Settings(0, 1, 1);
var lane = new Area(0, 6, 24, 2.5);
var copy = new Map(24, 9, lane, [], [
    new("B", new Area(12, 6, 4, 2)), new("A", new Area(2, 6, 4.5, 2))]);
var world = new WorldMap(copy, settings, 42);
var gaps = GapDetector.Find(copy).ToArray();
Check(gaps.Select(g => g.Width).SequenceEqual([2d, 5.5, 8]), "Несортированные машины и края");
Check(GapDetector.Fits(gaps[1], 4.5, 1.8, .5) && !GapDetector.Fits(gaps[0], 4.5, 1.8, .5), "Запас");
Check(!GapDetector.Find(copy with { Cars = [], Obstacles = [lane] }).Any(), "Полностью занято");
copy.Cars[0] = new("X", new Area(12, 6, 4, 2));
Check(world.Snapshot().Cars[0].Id == "B", "Изоляция снимка");
var requests = world.Requests(1);
Check(requests.Count(r => !r.Arriving) == 2 && world.Snapshot().Cars.Length == 2, "Заявка не освобождает место");
Check(!ParkingRoad.DirectAccess(copy, new Area(3, 9, 4, 2)), "Выезд перекрыт первым рядом");
Check(ParkingRoad.DirectAccess(copy, new Area(7, 9, 4, 2)), "Открытый коридор");
for (int seed = 0; seed < 100; seed++)
{
    var generated = WorldMap.Generate(48, new Settings(), seed);
    generated.Requests(1);
    var snapshot = generated.Snapshot();
    _ = new WorldMap(snapshot, settings, seed);
    if (Math.Abs(GapDetector.Find(snapshot).Sum(g => g.Width) + snapshot.Cars.Sum(c => c.Bounds.Width) - 48) > 1e-8)
        throw new Exception("Ошибка баланса длин");
}
Console.WriteLine("OK  100 случайных карт");

var file = Path.GetTempFileName();
try
{
    world.Save(file);
    var loaded = WorldMap.Load(file, settings, 42);
    Check(loaded.Snapshot().Cars.SequenceEqual(world.Snapshot().Cars), "Сохранение и загрузка");
}
finally { File.Delete(file); }

try
{
    _ = new WorldMap(copy with { Obstacles = [new Area(3, 6, 1, 1)] }, settings, 42);
    throw new Exception("Пропущено пересечение");
}
catch (InvalidDataException) { Console.WriteLine("OK  Пересечение отклонено"); }

var sensor = new MockSensor();
var empty = copy with { Cars = [] };
var known = new KnownMap(lane);
Area[] Free() => GapDetector.Find(known).ToArray();
void See(double x, Map map) => known.Update(sensor.Scan(new SensorPose(x, 4.5, 5), map));
known.Update(sensor.Scan(new SensorPose(5, 4.5, 2), empty));
Check(Free().Length == 0, "Недостаточная дальность");
See(3, empty);
See(15, empty);
Check(Free().Select(a => a.Width).SequenceEqual([6d, 6]), "Неизвестный участок разделяет промежутки");
See(9, empty);
Check(Free().Single().Width == 18, "Объединение соседних наблюдений");
See(3, copy);
Check(known.Blocked.Single().Width == 4 && Free().Last().X == 6, "Обрезка машины границей обзора");
See(15, empty);
Check(known.Blocked.Single().Width == 4, "Скрытый отъезд не меняет память");
See(3, empty);
Check(Free().Single().Width == 18, "Повторный осмотр после отъезда");
known.Update([new LaneScan(lane, [lane]), new LaneScan(lane with { X = 5, Width = 7 }, [])]);
Check(Free().Single().Width == 7 && known.Blocked.Count() == 2, "Частичное обновление препятствия");

var analyzer = new EnvironmentAnalyzer(lane);
var size = new VehicleSize(4.5, 1.8, .5);
var report = analyzer.Observe(3, size, sensor.Scan(new SensorPose(3, 4.5, 5), empty));
Check(report.Candidates.Single().Gap.Width == 6, "Кандидат в пределах обзора");
report = analyzer.Observe(15, size, sensor.Scan(new SensorPose(15, 4.5, 5), empty));
Check(report.Candidates.Single().Gap.X == 12 && report.LastObservedFree.Count == 2,
    "История отделена от текущих кандидатов");
report = analyzer.Observe(15, size, []);
Check(report.Gaps.Count == 0 && report.Candidates.Count == 0, "Без обзора нет кандидатов");
report = analyzer.Observe(3, size, [new LaneScan(lane, [new Area(6, 6, 12, 2)])]);
Check(report.Candidates.Count == 2 && report.Candidates[0].DistanceAlongLane == 0 &&
    report.Candidates[0].Score > report.Candidates[1].Score, "Сортировка по близости при равной длине");
report = analyzer.Observe(3, size, sensor.Scan(new SensorPose(3, 4.5, 5), copy));
Check(report.Candidates.Count == 0, "Занятое место исключено при повторном обзоре");

var near = new Area(0, 6, 12, 2.5);
var far = near with { Y = 8.5 };
var roadAnalyzer = new RoadAnalyzer(near, far);
RowCandidate Rear(params LaneScan[] front) =>
    roadAnalyzer.Observe(5, size, front, [new LaneScan(far, [])]).Candidates.Single(c => c.Row == 2);
Check(Rear(new LaneScan(near, [])).Access.Status == AccessStatus.Open, "Совпадающие проёмы");
var partial = Rear(new LaneScan(near, [near with { X = 4, Width = 3 }]));
Check(partial.Access == new Entrance(AccessStatus.Partial, 5) && partial.AccessChanged,
    "Раздельные проёмы и изменение доступа");
Check(Rear(new LaneScan(near, [near])).Access.Status == AccessStatus.Blocked, "Перекрытый доступ");
var hidden = Rear();
Check(hidden.Access.Status == AccessStatus.Unknown && !hidden.AccessChanged, "Потеря обзора");
Check(new RoadLayout(36, true).ToWorld(far) == new Area(8.5, 24, 2.5, 12), "Вертикальные координаты");
foreach (int count in new[] { 1, 2 })
{
    var road = new ParkingRoad(36, count, new Settings(), 42);
    var analysis = new RoadAnalyzer(road.Lanes);
    for (int step = 0; step < 100; step++)
    {
        road.Advance(TimeSpan.FromSeconds(5));
        var frame = road.Scan(sensor, new SensorPose(7, 4.5, 14));
        var result = analysis.Observe(7, size, frame);
        if (result.Rows.Length != count || result.Rows.Any(r => r.Gaps.Concat(r.Blocked).Any(g => g.X > 21)))
            throw new Exception("Ошибка обзора");
    }
    Console.WriteLine($"OK  Рядов {count}, 100 шагов");
}

var driver = new TestTraffic();
var traffic = new ParkingRoad(6, 2, new Settings(1, 0, 1), 42, driver);
LaneScan[][] ReadTraffic() => traffic.Scan(sensor, new SensorPose(3, 4, 30));
traffic.Advance(TimeSpan.FromSeconds(5));
Check(driver.Last?.Row == 1 && ReadTraffic().All(r => r.Single().Blocked.Length == 1), "До начала движения места заняты");
traffic.Advance(TimeSpan.FromSeconds(1));
Check(ReadTraffic()[0].Single().Blocked.Length == 1, "Незавершённый манёвр");
traffic.Advance(TimeSpan.FromSeconds(4));
Check(driver.Last?.Row == 2 && ReadTraffic()[0].Single().Blocked.Length == 0, "Второй ряд после выезда первого");
var stalled = new ParkingRoad(6, 2, new Settings(1, 0, 1), 42);
int[] Counts() => stalled.Scan(sensor, new SensorPose(3, 4, 30))
    .Select(r => r.Single().Blocked.Length).ToArray();
stalled.Advance(TimeSpan.FromSeconds(5));
Check(Counts().SequenceEqual([0, 1]), "Перекрытый второй ряд остаётся занятым");
stalled.Advance(TimeSpan.FromSeconds(5));
Check(Counts().SequenceEqual([0, 0]), "После освобождения первого ряда выезд разрешён");
var instant = new ParkingRoad(6, 2, new Settings(0, 1, 0), 42);
instant.Advance(TimeSpan.FromSeconds(5));
int[] ArrivalCounts() => instant.Scan(sensor, new SensorPose(3, 4, 30))
    .Select(r => r.Single().Blocked.Length).ToArray();
Check(ArrivalCounts().SequenceEqual([1, 0]), "Одновременный въезд: первый ряд перекрывает второй");
instant.Advance(TimeSpan.FromSeconds(5));
Check(ArrivalCounts().SequenceEqual([1, 0]), "Занятый первый ряд блокирует повторную попытку въезда");
var arriving = new ParkingRoad(6, 1, settings, 42, new TestTraffic());
arriving.Advance(TimeSpan.FromSeconds(5));
Check(arriving.Scan(sensor, new SensorPose(3, 4, 30))[0].Single().Blocked.Length == 0, "Заявка не создаёт автомобиль на месте");
arriving.Advance(TimeSpan.FromSeconds(5));
Check(arriving.Scan(sensor, new SensorPose(3, 4, 30))[0].Single().Blocked.Length == 1, "Подтверждённый въезд");

var vehicle = new VehicleSettings(size, 4.5, 29, Heading.North, 14, 5, 10);
var north = new RoadLayout(36, true);
var east = new RoadLayout(36, false);
Check(vehicle.LocalBounds(north) == new Area(4.75, 3.6, 4.5, 1.8), "Стартовые габариты");
Check(vehicle.Rotate(north).LocalBounds(east) == vehicle.LocalBounds(north) &&
    vehicle.Rotate(north).Rotate(east) == vehicle, "Поворот карты сохраняет положение");
Check((vehicle with { Direction = Heading.West }).LocalBounds(north).Height == 4.5, "Поперечная ориентация");
Check(analyzer.Observe(3, new VehicleSize(6, 1.8, .5), [new LaneScan(lane with { Width = 6 }, [])]).Candidates.Count == 0,
    "Пересчёт при увеличении длины");

var custom = new ParkingRoad(54, 2, new Settings(0, 1, 0, 7, false), 12, roadWidth: 7, laneWidth: 3);
Check(custom.Lanes.SequenceEqual([new Area(0, 7, 54, 3), new Area(0, 10, 54, 3)]), "Размеры окружения");
int[] Occupied() => custom.Scan(sensor, new SensorPose(27, 4, 50)).Select(s => s.Single().Blocked.Length).ToArray();
custom.Advance(TimeSpan.FromSeconds(70));
Check(Occupied().SequenceEqual([0, 0]), "Отключение динамики");
custom.ConfigureTraffic(new Settings(0, 1, 0, 7, true, false));
custom.Advance(TimeSpan.FromSeconds(6));
Check(Occupied().SequenceEqual([0, 0]), "Длительность шага");
custom.Advance(TimeSpan.FromSeconds(1));
Check(Occupied().SequenceEqual([1, 1]), "Включение динамики");
custom.ConfigureTraffic(new Settings(0, 0, 1, 1, true, false));
Check(Occupied().SequenceEqual([1, 1]), "Настройка без сброса карты");
custom.Advance(TimeSpan.FromSeconds(1));
Check(Occupied().SequenceEqual([0, 0]), "Новые вероятности");
var unrestricted = new ParkingRoad(6, 2, new Settings(0, 1, 0, CheckAccess: false), 42);
unrestricted.Advance(TimeSpan.FromSeconds(5));
Check(unrestricted.Scan(sensor, new SensorPose(3, 4, 30)).All(r => r.Single().Blocked.Length == 1),
    "Отключение блокировки");

sealed class TestTraffic : ITrafficPhysics
{
    public TrafficRequest? Last { get; private set; }
    private TimeSpan time;
    public bool TryStart(TrafficRequest request, Map[] rows)
    {
        Last = request;
        time = TimeSpan.Zero;
        return true;
    }
    public TrafficFrame Step(TimeSpan elapsed)
    {
        time += elapsed;
        var bounds = Last!.Car.Bounds;
        if (time < TimeSpan.FromSeconds(2)) return new(bounds, false);
        return new(Last.Arriving ? bounds : bounds with { X = 10 }, true);
    }
}
