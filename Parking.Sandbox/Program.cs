using Parking.Logic.Analysis;
using Parking.Contracts;
using Parking.Logic.World;
using Parking.Physics;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"OK  {name}");
}

var physicsSettings = new VehicleSettings(new VehicleSize(4.5, 1.8, .5), 10, 10,
    Heading.East, 14, 5, 10);
var movingCar = new VehiclePhysics(physicsSettings);
movingCar.ApplyCommand(new ControlCommand { Acceleration = 2 });
movingCar.Step(1);
Check(Math.Abs(movingCar.State.X - 12) < 1e-9 &&
    Math.Abs(movingCar.State.Speed - 2) < 1e-9 &&
    Math.Abs(movingCar.State.Distance - 2) < 1e-9 &&
    movingCar.State.Direction == MoveDirection.Forward, "Физика: движение и ускорение");

movingCar.ApplyCommand(new ControlCommand { Brake = true });
movingCar.Step(.1);
Check(movingCar.State.Speed == 0 && movingCar.State.Direction == MoveDirection.Stop,
    "Физика: торможение до остановки");

var reversingCar = new VehiclePhysics(physicsSettings);
reversingCar.ApplyCommand(new ControlCommand { Acceleration = 2, Reverse = true });
reversingCar.Step(1);
Check(Math.Abs(reversingCar.State.X - 8) < 1e-9 &&
    reversingCar.State.Direction == MoveDirection.Reverse, "Физика: задний ход");

var turningCar = new VehiclePhysics(physicsSettings);
turningCar.ApplyCommand(new ControlCommand { Acceleration = 2, Steering = 20 });
turningCar.Step(1);
Check(turningCar.State.Angle > 0 && turningCar.State.Wheels > 0,
    "Физика: поворот рулём");

var physicsWorld = new PhysicsWorld();
physicsWorld.AddVehicle("test", new VehiclePhysics(physicsSettings));
physicsWorld.SetCommand("test", new ControlCommand { Acceleration = 2 });
physicsWorld.Update(1.0 / 60.0);
Check(physicsWorld.GetState("test") is { Speed: > 0 }, "Физика: фиксированный шаг мира");

var trafficMap = new Map(100, 20, new Area(0, 10, 100, 5), [], []);
var trafficCar = new ParkedCar("traffic-test", new Area(20, 4, 4, 2));
var trafficPhysics = new TrafficPhysics(speed: 5);
Check(trafficPhysics.TryStart(new TrafficRequest(1, trafficCar, Arriving: true), [trafficMap]),
    "Трафик: старт въезда");
var trafficFrame = trafficPhysics.Step(TimeSpan.FromSeconds(5));
Check(trafficFrame.Complete && trafficFrame.Bounds == trafficCar.Bounds,
    "Трафик: завершение въезда");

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

var presets = Scenario.Examples();
foreach (var (name, scenario) in presets)
{
    var model = scenario.CreateRoad();
    var seen = new RoadAnalyzer(model.Lanes).Observe(18, size, model.Scan(sensor, new(18, 4.5, 24)));
    if (name == "Второй ряд перекрыт") Check(seen.Candidates.Single().Access.Status == AccessStatus.Blocked, name);
    if (name == "Частичный доступ") Check(seen.Candidates.Single(c => c.Row == 2).Access.Status == AccessStatus.Partial, name);
    if (name == "Один промежуток") Check(seen.Candidates.Length == 1, name);
    if (name is "Слишком тесно" or "Все места заняты") Check(seen.Candidates.Length == 0, name);
}
var draft = new CarEditor(presets["Пустая парковка"]);
Check(draft.Place(0, 5, 4) && !draft.Place(0, 6, 4), "Редактор запрещает пересечение");
Check(draft.Place(1, 15, 4, draft.At(0, 5)) && draft.At(0, 5) == null, "Перенос между рядами");
var jsonFile = Path.GetTempFileName();
try
{
    draft.Draft.Save(jsonFile);
    var restored = Scenario.Load(jsonFile);
    Check(restored.Road == draft.Draft.Road && restored.Vehicle == draft.Draft.Vehicle &&
        restored.CreateRoad().SnapshotCars()[1].SequenceEqual(draft.Draft.Cars[1]), "Загрузка двухрядного сценария");
    var horizontal = restored with { Vertical = false, Vehicle = restored.Vehicle.Rotate(new(36, true)) with
        { SensorRange = 7, TurningRadius = 6 }, Road = restored.Road with { Traffic = new Settings(.3, .2, .4, 8) } };
    horizontal.Save(jsonFile);
    var loadedHorizontal = Scenario.Load(jsonFile);
    Check(!loadedHorizontal.Vertical && loadedHorizontal.Vehicle == horizontal.Vehicle &&
        loadedHorizontal.Road == horizontal.Road, "Горизонтальный сценарий и настройки");
    var invalid = restored with { Cars = [[], [restored.Cars[1][0], restored.Cars[1][0] with { Id = "duplicate" }]] };
    File.WriteAllText(jsonFile, System.Text.Json.JsonSerializer.Serialize(invalid));
    try { Scenario.Load(jsonFile); throw new Exception("Пропущено наложение машин"); }
    catch (InvalidDataException) { Console.WriteLine("OK  Некорректный сценарий отклонён"); }
    draft.Remove(draft.At(1, 15)!);
    Check(draft.At(1, 15) == null && restored.Cars[1].Length == 1, "Удаление без изменения сохранённой карты");
    draft.Place(0, 8, 4);
    draft.Clear();
    Check(draft.Draft.Cars.All(r => r.Length == 0), "Очистка рядов");
}
finally { File.Delete(jsonFile); }

var tracker = new RoadAnalyzer(near, far);
LaneScan[] Front(params Area[] cars) => [new LaneScan(near, cars)];
LaneScan[] Back(params Area[] cars) => [new LaneScan(far, cars)];
var initialReport = tracker.Observe(5, size, Front(), Back(far with { Width = 2 }));
var target = SpotTarget.From(initialReport.Candidates.Single(c => c.Row == 2));
Check(tracker.CheckSpot(target).Occupancy == SpotOccupancy.Free, "Выбранный промежуток свободен");
tracker.Observe(5, size, Front(near), Back());
var trackedStatus = tracker.CheckSpot(target);
Check(trackedStatus.Occupancy == SpotOccupancy.Free && trackedStatus.Access.Status == AccessStatus.Blocked,
    "Место расширилось, но доступ перекрыт");
tracker.Observe(5, size, Front(near with { X = 5, Width = 2 }), Back(far with { X = 6, Width = 2 }));
trackedStatus = tracker.CheckSpot(target);
Check(trackedStatus.Occupancy == SpotOccupancy.PartiallyOccupied && trackedStatus.BlockedLength == 2 &&
    trackedStatus.Access.Status == AccessStatus.Partial && trackedStatus.Access.LongestOpening == 5,
    "Независимая проверка частичной занятости и проёма");
var noGaps = tracker.Observe(5, size, Front(near), Back(far));
Check(noGaps.Candidates.Length == 0 && tracker.CheckSpot(target).Occupancy == SpotOccupancy.Occupied,
    "Цель исчезла из рейтинга");
tracker.Observe(5, size, [], []);
Check(tracker.CheckSpot(target) is { Occupancy: SpotOccupancy.Unknown, Access.Status: AccessStatus.Unknown },
    "Память не подменяет текущий обзор");
tracker.Observe(5, size, Front(), [new LaneScan(far with { Width = 8 }, [])]);
Check(tracker.CheckSpot(target) is { Occupancy: SpotOccupancy.Unknown, ObservedLength: 6 },
    "Часть исходного места вышла из обзора");
tracker.Observe(5, size, Front(), Back());
Check(tracker.CheckSpot(target) is { Occupancy: SpotOccupancy.Free, Access.Status: AccessStatus.Open },
    "Место и доступ снова свободны");

var nested = new KnownMap(near);
nested.Update([new LaneScan(near, [near with { Width = 10 }, near with { X = 2, Width = 1 },
    near with { X = 6, Width = 2 }])]);
Check(nested.Blocked.Single().Width == 10, "Вложенные препятствия учитываются один раз");
var firstTen = near with { Width = 10 };
tracker.Observe(5, size, [new LaneScan(firstTen, []),
    new LaneScan(near with { X = 2, Width = 1 }, []),
    new LaneScan(near with { X = 6, Width = 2 }, [])], Back());
Check(tracker.CheckSpot(target).Access.Status == AccessStatus.Unknown, "Вложенные сканы не расширяют обзор");
var small = far with { X = 4, Width = 2 };
var external = tracker.Observe(5, size, Front(), [new LaneScan(small, [small])]);
external.Rows[1] = external.Rows[0];
Check(tracker.CheckSpot(target) is { Occupancy: SpotOccupancy.Unknown, BlockedLength: 2 },
    "Видна только занятая часть цели, внешний отчёт изолирован");
Check(!draft.Place(0, 5, 4, new ParkedCar("stale", small)), "Отменён перенос уже удалённой машины");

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
