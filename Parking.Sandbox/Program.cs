using Parking.Logic.Analysis;
using Parking.Contracts;
using Parking.Logic.World;
using Parking.Logic.Expert;
using Parking.Logic.Expert.Control;
using Parking.Logic.Expert.Inference;
using Parking.Logic.Expert.Knowledge;
using Parking.Logic.Expert.Planning;
using Parking.Physics;
using PhysicsCommand = Parking.Physics.ControlCommand;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"OK  {name}");
}

var physicsSettings = new VehicleSettings(new VehicleSize(4.5, 1.8, .5), 10, 10,
    Heading.East, 14, 5, 10);
var movingCar = new VehiclePhysics(physicsSettings);
movingCar.ApplyCommand(new PhysicsCommand { Acceleration = 2 });
movingCar.Step(1);
Check(Math.Abs(movingCar.State.X - 11) < 1e-9 &&
    Math.Abs(movingCar.State.Speed - 2) < 1e-9 &&
    Math.Abs(movingCar.State.Distance - 1) < 1e-9 &&
    movingCar.State.Direction == MoveDirection.Forward, "Физика: движение и ускорение");

movingCar.ApplyCommand(new PhysicsCommand { Brake = true });
movingCar.Step(.1);
Check(Math.Abs(movingCar.State.Speed - 1.6) < 1e-9, "Физика: торможение занимает время");
movingCar.Step(.4);
Check(movingCar.State.Speed == 0 && movingCar.State.Direction == MoveDirection.Stop,
    "Физика: торможение до остановки");
movingCar.ApplyCommand(new PhysicsCommand { Brake = true });
movingCar.Step(.2);
Check(movingCar.State.Speed == 0 && Math.Abs(movingCar.State.X - 11.5) < 1e-9,
    "Физика: тормоз не вызывает движение назад");

var reversingCar = new VehiclePhysics(physicsSettings);
reversingCar.ApplyCommand(new PhysicsCommand { Acceleration = 2, Reverse = true });
reversingCar.Step(1);
Check(Math.Abs(reversingCar.State.X - 9) < 1e-9 &&
    reversingCar.State.Direction == MoveDirection.Reverse, "Физика: задний ход");
reversingCar.ApplyCommand(new PhysicsCommand { Brake = true });
reversingCar.Step(1);
Check(reversingCar.State.Speed == 0 && Math.Abs(reversingCar.State.X - 8.5) < 1e-9,
    "Физика: торможение при заднем ходе не меняет направление");

var turningCar = new VehiclePhysics(physicsSettings);
turningCar.ApplyCommand(new PhysicsCommand { Acceleration = 2, Steering = 20 });
turningCar.Step(1);
Check(turningCar.State.Angle > 0 && turningCar.State.Wheels > 0,
    "Физика: поворот рулём");

var physicsWorld = new PhysicsWorld();
physicsWorld.AddVehicle("test", new VehiclePhysics(physicsSettings));
physicsWorld.SetCommand("test", new PhysicsCommand { Acceleration = 2 });
physicsWorld.Update(1.0 / 60.0);
Check(physicsWorld.GetState("test") is { Speed: > 0 }, "Физика: фиксированный шаг мира");

var trafficMap = new Map(100, 20, new Area(0, 10, 100, 5), [], []);
var trafficCar = new ParkedCar("traffic-test", new Area(20, 4, 4, 2));
var trafficPhysics = new TrafficPhysics(speed: 5);
Check(trafficPhysics.TryStart(new TrafficRequest(1, trafficCar, Arriving: true), [trafficMap]),
    "Трафик: старт въезда");
var trafficFrame = trafficPhysics.Step(TimeSpan.FromSeconds(5));
Check(!trafficFrame.Complete && trafficFrame.Pose is { Brake: true }, "Трафик: замедление перед остановкой");
trafficFrame = trafficPhysics.Step(TimeSpan.FromSeconds(2));
Check(trafficFrame.Complete && trafficFrame.Bounds == trafficCar.Bounds,
    "Трафик: завершение въезда");

var firstRowCar = new ParkedCar("first", new Area(10, 6.35, 4.5, 1.8));
var frontMap = new Map(36, 8.5, new Area(0, 6, 36, 2.5), [], [firstRowCar]);
var rearMap = new Map(36, 11, new Area(0, 8.5, 36, 2.5), [], []);
var rearCar = new ParkedCar("rear", new Area(10, 8.85, 4.5, 1.8));
var trafficCheck = new TrafficPhysics(5);
Check(!trafficCheck.TryStart(new TrafficRequest(2, rearCar, true), [frontMap, rearMap]),
    "Трафик: перекрытый второй ряд отклоняется");
Check(trafficCheck.TryStart(new TrafficRequest(2, rearCar, true), [frontMap with { Cars = [] }, rearMap]),
    "Трафик: после отклонения разрешён следующий манёвр");
bool trafficTurned = false;
TrafficFrame arrived = new(default, false);
for (int i = 0; i < 400 && !arrived.Complete; i++)
{
    arrived = trafficCheck.Step(TimeSpan.FromMilliseconds(50));
    trafficTurned |= arrived.Pose is { } trafficPose && Math.Abs(trafficPose.HeadingDegrees) > 5;
}
Check(trafficTurned, "Трафик: кузов поворачивается при въезде");
Check(arrived.Complete && arrived.Bounds == rearCar.Bounds,
    "Трафик: въезд из-за границы карты во второй ряд");
Check(trafficCheck.TryStart(new TrafficRequest(2, rearCar, false),
    [frontMap with { Cars = [] }, rearMap with { Cars = [rearCar] }]), "Трафик: начало выезда из второго ряда");
bool departureTurned = false;
TrafficFrame departed = new(default, false);
for (int i = 0; i < 400 && !departed.Complete; i++)
{
    departed = trafficCheck.Step(TimeSpan.FromMilliseconds(50));
    departureTurned |= departed.Pose is { } outbound && Math.Abs(outbound.HeadingDegrees) > 5;
}
Check(departureTurned && departed.Complete && !new Area(0, 0, 36, 11).Overlaps(departed.Bounds),
    "Трафик: выезд с поворотами за границы карты");
var twoRowRoad = new ParkingRoad(new RoadOptions(36, 6, 2.5, 2, new Settings(0, 0, 1, 1)),
    [[firstRowCar], []], 42, new TrafficPhysics(5));
twoRowRoad.Advance(TimeSpan.FromSeconds(20));
Check(twoRowRoad.SnapshotCars().All(row => row.Length == 0),
    "Трафик: выезд первого ряда за границы карты");
var scriptedRoad = new ParkingRoad(new RoadOptions(36, 6, 2.5, 2, new Settings(0, 0, 0)),
    [[firstRowCar], []], 42, new TrafficPhysics(5));
Check(scriptedRoad.TrySchedule(new TrafficRequest(1, firstRowCar, false)), "Сценарий: заданный выезд стартует без случайных событий");
scriptedRoad.Advance(TimeSpan.FromSeconds(20));
Check(scriptedRoad.SnapshotCars()[0].Length == 0, "Сценарий: заданный выезд освобождает место");
var ray = new RaySensor();
var sensorPose = new SensorPose(12, 4, 20);
var visibleRear = rearMap with { Cars = [firstRowCar, rearCar] };
Check(!ray.Scan(sensorPose, visibleRear).Any(s => s.Blocked.Any(b => b.X < 12 && b.X + b.Width > 12)),
    "Датчик: автомобиль первого ряда закрывает второй");
Check(ray.Scan(sensorPose, visibleRear with { Cars = [rearCar] })
    .Any(s => s.Blocked.Any(b => b.X < 12 && b.X + b.Width > 12)),
    "Датчик: второй ряд виден после освобождения проёма");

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

// ── Экспертная система: база знаний, вывод, планирование, команды ─────────────

Map[] ExpertMaps(Scenario sc)
{
    double across = sc.Road.Width + sc.Road.Rows * sc.Road.LaneWidth;
    return Enumerable.Range(0, sc.Road.Rows).Select(i =>
    {
        var lane = new Area(0, sc.Road.Width + sc.Road.LaneWidth * i, sc.Road.Length, sc.Road.LaneWidth);
        return new Map(sc.Road.Length, across, lane, [], sc.Cars[i]);
    }).ToArray();
}

ExpertInput ExpertInputFor(Scenario sc, Map[] maps, RoadAnalyzer analyzer, VehiclePose pose,
    IReadOnlyList<ExpertObstacle>? extra = null)
{
    var sensorLocal = new MockSensor();
    var scans = maps.Select(m => sensorLocal.Scan(
        new SensorPose(pose.X, pose.Y, sc.Vehicle.SensorRange), m).ToArray()).ToArray();
    var report = analyzer.Observe(pose.X, sc.Vehicle.Size, scans);
    var obstacles = maps.SelectMany(m => m.Cars).Select(c => new ExpertObstacle(c.Id, c.Bounds)).ToList();
    if (extra != null) obstacles.AddRange(extra);
    return new ExpertInput(report, obstacles, pose, sc.Vehicle, sc.Road.Length, sc.Road.Width,
        sc.Road.LaneWidth, sc.Road.Rows, analyzer.CheckSpot);
}

VehiclePose StartPose(Scenario sc)
{
    var rotated = sc.Vehicle.Rotate(new RoadLayout(sc.Road.Length, sc.Vertical));
    return new VehiclePose(rotated.X, rotated.Y, 0);
}

var examples = Scenario.Examples();
{
    // Все места заняты: пригодных мест нет, цель — поиск.
    var sc = examples["Все места заняты"];
    var maps = ExpertMaps(sc);
    var spotAnalyzer = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var outcome = expert.Process(ExpertInputFor(sc, maps, spotAnalyzer, StartPose(sc)));
    Check(outcome.Target == null && outcome.GoalCode == "поиск" && outcome.Command.Gear == GearMode.Park,
        "Эксперт: все места заняты — поиск без движения");
    Check(outcome.InferenceText.Contains("Пригодных мест не выведено"), "Эксперт: объяснение поиска");
    Check(expert.Knowledge.Rules.Count >= 20, "Эксперт: база знаний загружена");
    var shortView = sc with { Vehicle = sc.Vehicle with { SensorRange = 7 } };
    var searching = new ExpertSystem().Process(ExpertInputFor(shortView, maps,
        new RoadAnalyzer(maps.Select(m => m.Lane).ToArray()), StartPose(shortView)));
    Check(searching.Target == null && searching.GoalCode == "поиск" && searching.Command.Gear == GearMode.Drive,
        "Эксперт: активный поиск за границей текущего обзора");
}
{
    // Один промежуток: место выбрано правилом, построен план из дуг, цель — подъезд.
    var sc = examples["Один промежуток"];
    var maps = ExpertMaps(sc);
    var spotAnalyzer = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var outcome = expert.Process(ExpertInputFor(sc, maps, spotAnalyzer, StartPose(sc)));
    Check(outcome.Target != null && outcome.Target.Bounds.X == 13.5 && outcome.Target.Bounds.Width == 9,
        "Эксперт: выбран единственный промежуток");
    Check(outcome.Applications.Any(a => a.RuleId == "R01" && a.Status == RuleApplicationStatus.Fired) &&
          outcome.Applications.Any(a => a.RuleId == "R02" && a.Status == RuleApplicationStatus.Fired) &&
          outcome.Applications.Any(a => a.RuleId == "S02" && a.Status == RuleApplicationStatus.Fired),
        "Эксперт: цепочка правил R01 → R02 → S02");
    Check(outcome.GoalCode == "подъезд" && outcome.ManoeuvreCode is "подъезд_вперёд" or "подъезд_назад",
        "Эксперт: цель подъезд, манёвр подъезда");
    Check(outcome.Trajectory != null &&
          outcome.Trajectory.Segments.Any(s => s.Code == "заезд_вправо") &&
          outcome.Trajectory.Segments.Any(s => s.Code == "выравнивание_влево"),
        "Эксперт: план содержит две дуги заезда");
    Check(outcome.Command.Gear == (outcome.ManoeuvreCode == "подъезд_назад" ? GearMode.Reverse : GearMode.Drive) &&
          outcome.Command.Speed > 0, "Эксперт: команда подъезда физическому модулю");
    Check(outcome.InferenceText.Contains("ЦЕПОЧКА ВЫВОДА") && outcome.InferenceText.Contains("S02"),
        "Эксперт: наглядная цепочка вывода выбора места");
    Console.WriteLine("OK  Эксперт: один промежуток — план и команда");
}
{
    // "Несколько вариантов": выбирается более предпочтительное место, затем перепланирование.
    var sc = examples["Несколько вариантов"];
    var maps = ExpertMaps(sc);
    var spotAnalyzer = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var start = StartPose(sc);
    var first = expert.Process(ExpertInputFor(sc, maps, spotAnalyzer, start));
    Check(first.Target != null && first.Target.Row == 1 && Math.Abs(first.Target.Bounds.X - 16.5) < 1e-6,
        "Эксперт: из нескольких вариантов выбран лучший");
    var blocked = new ExpertObstacle("внезапный", new Area(18, 6.35, 4.5, 1.8));
    var second = expert.Process(ExpertInputFor(sc, maps, spotAnalyzer, start, [blocked]));
    Check(second.Target != null && second.Target != first.Target && second.Target.Row == 1 &&
          Math.Abs(second.Target.Bounds.X - 4.5) < 1e-6,
        "Эксперт: занятие выбранного места запускает перепланирование");
    Check(second.Replan.Contains("Перепланирование") && second.Change.Contains("Смена цели"),
        "Эксперт: объяснение перепланирования и смены цели");
    Check(second.Applications.Any(a => a.RuleId == "R04" && a.Status == RuleApplicationStatus.Fired) &&
          second.Applications.Any(a => a.RuleId == "R05" && a.Status == RuleApplicationStatus.Fired),
        "Эксперт: немонотонные правила R04 → R05");
    Console.WriteLine("OK  Эксперт: перепланирование при занятии места");
}
{
    // Внезапное препятствие на траектории: аварийный стоп, затем продолжение после устранения.
    var sc = examples["Один промежуток"];
    var maps = ExpertMaps(sc);
    var spotAnalyzer = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var start = StartPose(sc);
    var normal = expert.Process(ExpertInputFor(sc, maps, spotAnalyzer, start));
    var barrier = new ExpertObstacle("барьер", new Area(start.X + 2.38, 4.5 - 0.6, 0.3, 1.2));
    var stopped = expert.Process(ExpertInputFor(sc, maps, spotAnalyzer, start, [barrier]));
    Check(stopped.GoalCode == "стоп_препятствие" && stopped.Command.Gear == GearMode.Park &&
          stopped.ObstacleNote != null && stopped.Event != null,
        "Эксперт: препятствие на траектории — аварийный стоп");
    var resumed = expert.Process(ExpertInputFor(sc, maps, spotAnalyzer, start));
    Check(resumed.GoalCode == "подъезд" && resumed.Command.Gear != GearMode.Park,
        "Эксперт: после устранения препятствия движение возобновлено");
    Console.WriteLine("OK  Эксперт: реакция на препятствие и возобновление");
}
{
    // Полный цикл: кинематический исполнитель выполняет команды эксперта до завершения парковки.
    var sc = examples["Один промежуток"];
    var maps = ExpertMaps(sc);
    var spotAnalyzer = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var start = StartPose(sc);
    var car = new VehicleKinematics(start, new ManoeuvrePlanner(sc.Vehicle.Size, sc.Vehicle.MaxSpeed).Wheelbase);
    ExpertOutcome? last = null;
    var stages = new List<string>();
    for (int i = 0; i < 500; i++)
    {
        var input = ExpertInputFor(sc, maps, spotAnalyzer, car.Pose);
        last = expert.Process(input);
        if (last.Command.Gear != GearMode.Park && last.Command.Speed > 0)
        {
            if (stages.Count == 0 || stages[^1] != last.ManoeuvreCode) stages.Add(last.ManoeuvreCode);
            car.Apply(last.Command, TimeSpan.FromMilliseconds(100));
        }
        else if (last.Command.Gear == GearMode.Park)
        {
            car.Apply(last.Command, TimeSpan.FromMilliseconds(100));
        }
        if (last.Completed) break;
    }
    Check(last is { Completed: true, GoalCode: "завершено" }, "Эксперт: парковка завершена");
    Check(stages.Contains("заезд_вправо") && stages.Contains("выравнивание_влево"),
        "Эксперт: пройдены обе дуги заезда");
    Check(last!.Command.Gear == GearMode.Park, "Эксперт: финальная команда — стояночный тормоз");
    Check(Math.Abs(car.Pose.Y - (6 + 2.5 / 2)) < 0.35 && Math.Abs(car.Pose.HeadingDegrees) < 3,
        "Эксперт: автомобиль в границах места с выровненным курсом");
    Console.WriteLine($"OK  Эксперт: цикл завершён за {stages.Count} этапов ({string.Join(" → ", stages)})");
}
{
    // Широкий промежуток 10.9 м на пользовательской карте: подъезд не должен
    // уводить автомобиль за пределы дороги, а переключение на задний ход — дребезжать.
    var hatch = new VehicleSize(3.7, 1.7, .5);
    var cars = new[]
    {
        new[]
        {
            new ParkedCar("L1", new Area(0, 6.35, 4.5, 1.8)),
            new ParkedCar("L2", new Area(4.5, 6.35, 4.6, 1.8)),
            new ParkedCar("R1", new Area(20.0, 6.35, 4.5, 1.8)),
            new ParkedCar("R2", new Area(24.5, 6.35, 4.5, 1.8)),
            new ParkedCar("R3", new Area(29.0, 6.35, 3.0, 1.8))
        },
        new[]
        {
            new ParkedCar("B1", new Area(0, 8.85, 4.5, 1.8)),
            new ParkedCar("B2", new Area(4.5, 8.85, 4.5, 1.8)),
            new ParkedCar("B3", new Area(9.0, 8.85, 4.5, 1.8)),
            new ParkedCar("B4", new Area(13.5, 8.85, 4.5, 1.8)),
            new ParkedCar("B5", new Area(18.0, 8.85, 4.5, 1.8)),
            new ParkedCar("B6", new Area(22.5, 8.85, 4.5, 1.8)),
            new ParkedCar("B7", new Area(27.0, 8.85, 5.0, 1.8))
        }
    };
    var sc = new Scenario(
        new RoadOptions(32, 6, 2.5, 2, new Settings(Dynamic: false), 42),
        new VehicleSettings(hatch, 10, 4.4, Heading.East, 14, 5, 10),
        false, 42, cars);
    var maps = ExpertMaps(sc);
    var spotAnalyzer = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var start = new VehiclePose(10, 4.4, 0);
    var car = new VehicleKinematics(start, new ManoeuvrePlanner(hatch, 10).Wheelbase);
    ExpertOutcome? last = null;
    var stages = new List<string>();
    bool returnedToApproach = false;
    bool leftMap = false;
    for (int i = 0; i < 900; i++)
    {
        var input = ExpertInputFor(sc, maps, spotAnalyzer, car.Pose);
        last = expert.Process(input);
        if (last.Command.Gear != GearMode.Park && last.Command.Speed > 0)
        {
            if (stages.Count == 0 || stages[^1] != last.ManoeuvreCode) stages.Add(last.ManoeuvreCode);
            car.Apply(last.Command, TimeSpan.FromMilliseconds(100));
        }
        else if (last.Command.Gear == GearMode.Park)
        {
            car.Apply(last.Command, TimeSpan.FromMilliseconds(100));
        }
        var corners = Parking.Logic.Expert.Planning.Geometry.Corners(
            car.Pose.X, car.Pose.Y, hatch.Length, hatch.Width, car.Pose.HeadingDegrees);
        if (corners.Any(c => c.Y < -0.03 || c.Y > 11.03 || c.X < -0.03 || c.X > 32.03))
            leftMap = true;
        if (stages.Contains("заезд_вправо") &&
            last.ManoeuvreCode is "подъезд_вперёд" or "подъезд_назад")
            returnedToApproach = true;
        if (last.Completed) break;
    }
    Check(last is { Completed: true, GoalCode: "завершено" },
        "Эксперт: широкий промежуток — парковка завершена");
    Check(!returnedToApproach, "Эксперт: широкий промежуток — нет возврата к подъезду");
    Check(!leftMap, "Эксперт: широкий промежуток — автомобиль не выходит за карту");
    Check(Math.Abs(car.Pose.Y - (6 + 2.5 / 2)) < 0.35 && Math.Abs(car.Pose.HeadingDegrees) < 3,
        "Эксперт: широкий промежуток — автомобиль в границах места");
    Console.WriteLine($"OK  Эксперт: широкий промежуток за {stages.Count} этапов ({string.Join(" → ", stages)})");
}
{
    // Восстановление из смещённой и невыровненной позы: кривая подъезда не должна
    // выводить кузов за проезжую часть, а парковка обязана завершиться.
    var sc = examples["Один промежуток"];
    var maps = ExpertMaps(sc);
    var spotAnalyzer = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var start = new VehiclePose(21.5, 4.0, 12);
    var car = new VehicleKinematics(start, new ManoeuvrePlanner(sc.Vehicle.Size, sc.Vehicle.MaxSpeed).Wheelbase);
    ExpertOutcome? last = null;
    bool leftRoad = false;
    for (int i = 0; i < 700; i++)
    {
        var input = ExpertInputFor(sc, maps, spotAnalyzer, car.Pose);
        last = expert.Process(input);
        if (last.Command.Gear != GearMode.Park && last.Command.Speed > 0)
            car.Apply(last.Command, TimeSpan.FromMilliseconds(100));
        else if (last.Command.Gear == GearMode.Park)
            car.Apply(last.Command, TimeSpan.FromMilliseconds(100));
        var corners = Parking.Logic.Expert.Planning.Geometry.Corners(
            car.Pose.X, car.Pose.Y, sc.Vehicle.Size.Length, sc.Vehicle.Size.Width, car.Pose.HeadingDegrees);
        if (corners.Any(c => c.X < -0.03 || c.X > sc.Road.Length + 0.03 ||
                c.Y < -0.03 || c.Y > sc.Road.Width + sc.Road.Rows * sc.Road.LaneWidth + 0.12))
            leftRoad = true;
        if (last.Completed) break;
    }
    Check(last is { Completed: true, GoalCode: "завершено" },
        "Эксперт: восстановление из смещённой позы — парковка завершена");
    Check(!leftRoad, "Эксперт: восстановление из смещённой позы — без выхода за карту");
    Check(Math.Abs(car.Pose.Y - (6 + 2.5 / 2)) < 0.35 && Math.Abs(car.Pose.HeadingDegrees) < 3,
        "Эксперт: восстановление из смещённой позы — автомобиль в месте");
}

{
    var sc = examples["Свободный второй ряд"];
    var maps = ExpertMaps(sc);
    var parked = maps.SelectMany(m => m.Cars).ToArray();
    var secondRowAnalyzer = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var config = sc.Vehicle.Rotate(new RoadLayout(sc.Road.Length, sc.Vertical));
    var start = StartPose(sc);
    var car = new VehicleKinematics(start, new ManoeuvrePlanner(config.Size, config.MaxSpeed).Wheelbase, config);
    var realSensor = new RaySensor();
    ExpertOutcome? result = null;
    bool safe = true;
    for (int i = 0; i < 1200; i++)
    {
        var readings = maps.Select(m => realSensor.Scan(new SensorPose(car.Pose.X, car.Pose.Y, config.SensorRange),
            m with { Cars = parked }).ToArray()).ToArray();
        var secondRowReport = secondRowAnalyzer.Observe(car.Pose.X, config.Size, readings);
        result = expert.Process(new ExpertInput(secondRowReport, parked.Select(c => new ExpertObstacle(c.Id, c.Bounds)).ToArray(),
            car.Pose, config, sc.Road.Length, sc.Road.Width, sc.Road.LaneWidth, sc.Road.Rows, secondRowAnalyzer.CheckSpot));
        if (i == 0) Check(result.Target?.Row == 2, "Эксперт: приоритет выполнимого второго ряда");
        car.Apply(result.Command, TimeSpan.FromMilliseconds(50));
        var corners = Geometry.Corners(car.Pose.X, car.Pose.Y, config.Size.Length, config.Size.Width, car.Pose.HeadingDegrees);
        if (corners.Any(p => p.X < -.003 || p.X > sc.Road.Length + .003 || p.Y < -.003 ||
                p.Y > sc.Road.Width + sc.Road.Rows * sc.Road.LaneWidth + .003) ||
            parked.Any(c => Geometry.PolygonsIntersect(corners, Geometry.RectCorners(c.Bounds)))) safe = false;
        if (result.Completed) break;
    }
    Check(result is { Completed: true, Target.Row: 2 }, "Эксперт: физически выполненная парковка во второй ряд");
    Check(safe, "Эксперт: второй ряд без столкновений и выхода за карту");
}

{
    // Небольшой остаточный угол у переднего края места не должен приводить
    // к чередованию коротких движений после каждого обновления датчиков.
    var config = new VehicleSettings(new(4.5, 1.8, .5), 18, 4.5, Heading.East, 24, 5, 10);
    var gap = new Area(13.5, 6, 5.85, 4.9);
    var slot = new ParkingCandidate(gap, 1, 0, 80);
    var observed = new RoadReport([new([gap], [slot], [], [gap])],
        [new(1, slot, new(AccessStatus.Open, gap.Width), false)]);
    foreach (double angle in new[] { 1.5, -1.5, 3.0, -3.0 })
    {
        var car = new VehicleKinematics(new VehiclePose(16.7, 8.31, angle), 2.7, config);
        var expert = new ExpertSystem();
        int direction = 0, reversals = 0;
        for (int step = 0; step < 300 && !expert.Completed; step++)
        {
            var decision = expert.Process(new ExpertInput(observed, [], car.Pose, config, 36, 6, 4.9, 1));
            car.Apply(decision.Command, TimeSpan.FromMilliseconds(50));
            int next = Math.Sign(car.Pose.Speed);
            if (next == 0) continue;
            if (direction != 0 && next != direction) reversals++;
            direction = next;
        }
        Check(expert.Completed && direction == -1 && reversals == 0 && Math.Abs(car.Pose.HeadingDegrees) <= 1,
            $"Доводка с угла {angle}° за один проход без смены направления");
    }
}

{
    // Почти припаркованный автомобиль стоит вплотную к заднему соседу.
    // Свободное место впереди должно использоваться для выравнивания.
    var sc = examples["Один промежуток"];
    var maps = ExpertMaps(sc);
    var finalAnalyzer = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var config = sc.Vehicle.Rotate(new RoadLayout(sc.Road.Length, sc.Vertical));
    var initial = new VehiclePose(13.5 + config.Size.Length / 2 + 0.13, 7.1, -4);
    var car = new VehicleKinematics(initial, new ManoeuvrePlanner(config.Size, config.MaxSpeed).Wheelbase, config);
    ExpertOutcome? result = null;
    for (int i = 0; i < 500; i++)
    {
        var input = ExpertInputFor(sc, maps, finalAnalyzer, car.Pose) with { Settings = config };
        result = expert.Process(input);
        if (i == 0) Check(result.Command.Gear == GearMode.Drive &&
            result.ManoeuvreCode == "коррекция_в_месте", "Эксперт: выравнивание вперёд при малом заднем зазоре");
        car.Apply(result.Command, TimeSpan.FromMilliseconds(50));
        if (result.Completed) break;
    }
    Check(result is { Completed: true } &&
        Math.Abs(car.Pose.HeadingDegrees) <= 1.01 && car.Pose.X > initial.X + .2,
        "Эксперт: доводка завершена после выравнивания и увеличения заднего зазора");
}

{
    var sc = examples["Все места заняты"];
    var maps = ExpertMaps(sc);
    var analyzerForPatrol = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var expert = new ExpertSystem();
    var config = sc.Vehicle.Rotate(new RoadLayout(sc.Road.Length, sc.Vertical)) with { SensorRange = 9 };
    var easternEnd = new VehiclePose(33, 4.5, 0);
    var first = expert.Process(ExpertInputFor(sc with { Vehicle = config }, maps, analyzerForPatrol, easternEnd)
        with { ContinuousSearch = true });
    Check(first.Command.Gear == GearMode.Reverse && first.GoalCode == "поиск",
        "Эксперт: на динамической карте поиск продолжается от правой границы");
    var westernEnd = new VehiclePose(3, 4.5, 0);
    var second = expert.Process(ExpertInputFor(sc with { Vehicle = config }, maps, analyzerForPatrol, westernEnd)
        with { ContinuousSearch = true });
    Check(second.Command.Gear == GearMode.Drive, "Эксперт: на левой границе поиск снова идёт вперёд");

    expert = new ExpertSystem();
    analyzerForPatrol = new RoadAnalyzer(maps.Select(m => m.Lane).ToArray());
    var car = new VehicleKinematics(easternEnd, config.Size.Length * .6, config);
    var changed = maps.ToArray();
    changed[0] = changed[0] with { Cars = changed[0].Cars.Where(c => c.Bounds.X != 4.5 && c.Bounds.X != 9).ToArray() };
    ExpertOutcome? found = null;
    for (int i = 0; i < 600; i++)
    {
        var currentMaps = i < 20 ? maps : changed;
        var decision = expert.Process(ExpertInputFor(sc with { Vehicle = config }, currentMaps, analyzerForPatrol, car.Pose)
            with { ContinuousSearch = true });
        if (decision.Target != null)
        {
            found = decision;
            break;
        }
        car.Apply(decision.Command, TimeSpan.FromMilliseconds(100));
    }
    Check(found?.Target is { Row: 1 } && car.Pose.X < 24,
        "Эксперт: повторный проезд обнаруживает место, освобождённое вне исходного обзора");
}

CheckMotionAndTraffic();

static void CheckMotionAndTraffic()
{
    var config = new VehicleSettings(new(4.6, 1.8, .5), 10, 4.4, Heading.East, 14, 5, 10);
    var rack = new VehiclePhysics(config);
    var lockAngle = VehiclePhysics.SteeringLimit(2.76, 5);
    rack.ApplyCommand(new PhysicsCommand { Steering = 70, Brake = true });
    Check(rack.State.Wheels == 0, "Руль: команда не меняет мгновенно направление колёс");
    rack.Step(.05);
    Check(Math.Abs(rack.State.Wheels - 2) < 1e-8, "Руль: ограничение скорости поворота");
    rack.Step(1);
    Check(Math.Abs(rack.State.Wheels - lockAngle) < 1e-8, "Руль: правый упор с учётом радиуса");
    rack.ApplyCommand(new PhysicsCommand { Steering = -70, Brake = true });
    for (int i = 0; i < 40; i++)
    {
        double old = rack.State.Wheels;
        rack.Step(.05);
        if (rack.State.Wheels > old || old - rack.State.Wheels > 2.00001)
            throw new Exception("Скачок угла колёс при перекладке");
    }
    Check(Math.Abs(rack.State.Wheels + lockAngle) < 1e-8 && rack.State.Distance == 0,
        "Руль: плавная перекладка от правого упора до левого на тормозе");
    rack.ApplyCommand(new PhysicsCommand { Brake = true });
    rack.Step(1);
    Check(rack.State.Wheels == 0, "Руль: возврат в центр");
    var one = new VehiclePhysics(config);
    var many = new VehiclePhysics(config);
    var run = new PhysicsCommand { TargetSpeed = 1.4, Steering = 65 };
    one.ApplyCommand(run);
    many.ApplyCommand(run);
    one.Step(2);
    for (int i = 0; i < 200; i++) many.Step(.01);
    Check(Math.Abs(one.State.Distance - 2.31) < 1e-8 &&
        Geometry.Distance(one.State.X, one.State.Y, many.State.X, many.State.Y) < 1e-8 &&
        Math.Abs(one.State.Angle - many.State.Angle) < 1e-8 &&
        Geometry.Rad(one.State.Angle) * config.TurningRadius < one.State.Distance &&
        Math.Abs(one.State.Steering - VehiclePhysics.SteeringLimit(2.76, 5)) < 1e-8,
        "Физика: плавный разгон и дуга предельного радиуса не зависят от шага");
    one.ApplyCommand(new PhysicsCommand { TargetSpeed = .5, Reverse = true });
    one.Step(.1);
    Check(one.State.Speed > 0 && one.State.Acceleration < 0, "Физика: торможение перед сменой передачи");
    one.Step(.5);
    Check(one.State.Speed == 0, "Физика: смена направления через остановку");
    one.Step(.1);
    Check(one.State.Speed < 0, "Физика: набор скорости заднего хода");

    var map = new Map(36, 8.5, new Area(0, 6, 36, 2.5), [], []);
    var car = new ParkedCar("test", new Area(12, 6.35, 4.5, 1.8));
    var traffic = new TrafficPhysics(4);
    var road = new ParkingRoad(new RoadOptions(36, 6, 2.5, 1, new Settings(0, 0, 0)), [[]], 1, traffic);
    Check(road.TrySchedule(new(1, car, true)), "Трафик: свободный путь к месту");
    road.Advance(TimeSpan.FromSeconds(1));
    traffic.DriverBounds = () => new Area(7, 3.5, 4, 1.8);
    road.Advance(TimeSpan.FromSeconds(1));
    Check(road.TrafficMoving && road.SnapshotCars()[0].Length == 0, "Трафик: при помехе место не занято досрочно");
    road.Advance(TimeSpan.FromSeconds(12));
    Check(road.LastMoveCancelled && !road.TrafficMoving && road.SnapshotCars()[0].Length == 0,
        "Трафик: при взаимной блокировке возврат к границе без телепортации");
    traffic.DriverBounds = null;
    Check(road.TrySchedule(new(1, car, true)), "Трафик: повторный въезд после отмены");
    road.Advance(TimeSpan.FromSeconds(12));
    Check(!road.LastMoveCancelled && road.SnapshotCars()[0].Single().Id == car.Id,
        "Трафик: место занято по завершении повторного въезда");

    var stream = new OncomingTraffic(36, 6, 12);
    stream.TryEnter(1, null);
    Check(stream.Current!.Bounds.X >= 36, "Встречная машина начинает движение за картой");
    stream.Advance(TimeSpan.FromSeconds(2), null);
    var passing = stream.Current!;
    Check(passing.Bounds.X < 36 && passing.Pose is { HeadingDegrees: 180, Reverse: false },
        "Встречная машина едет по своей полосе передним ходом");
    stream.Advance(TimeSpan.FromSeconds(5), new Area(13, 1, 4.5, 1.8));
    Check(stream.Current is { Bounds.X: > 17.5, Pose.Brake: true },
        "Встречный транспорт тормозит перед препятствием");
    stream.Advance(TimeSpan.FromSeconds(12), null);
    Check(stream.Current == null, "После освобождения дороги встречный транспорт уезжает");

    var sensorOrigin = new SensorPose(0, 0, 10);
    var hit = RaySensor.CastBodies(sensorOrigin, 0, [new TrafficPose(6, 0, 4, 2, 45)]);
    Check(hit.HasValue && Math.Abs(hit.Value - (6 - Math.Sqrt(2))) < 1e-8,
        "Сенсор: расстояние до повёрнутого кузова, а не до габаритной рамки");
    var expert = new ExpertSystem();
    var report = new RoadReport([new([], [], [], [])], []);
    var input = new ExpertInput(report, [new ExpertObstacle("moving", new Area(13, 4, 4, 1.8), true)],
        new VehiclePose(10, 4.4, 0), config, map.Width, map.Lane.Y, map.Lane.Height, 1, ContinuousSearch: true);
    var wait = expert.Process(input);
    Check(wait.Command.Gear == GearMode.Park && wait.ManoeuvreCode == "уступить" &&
        wait.Applications.Any(a => a.RuleId == "M13" && a.Status == RuleApplicationStatus.Fired),
        "Эксперт: уступает движущейся машине по правилу M13");
    var clearRoad = input with { Obstacles = [] };
    var cruise = expert.Process(clearRoad).Command;
    var approaching = expert.Process(input with { Obstacles = [new ExpertObstacle("other", new Area(19, 4, 4, 1.8), true, -3)] });
    Check(cruise.Speed > 2 && approaching.Command.Speed < cruise.Speed,
        "Эксперт: на свободной прямой ускоряется, при сближении снижает скорость");
    Check(expert.Process(clearRoad with { Settings = config with { MaxSpeed = 1 } }).Command.Speed <= 1,
        "Эксперт: ограничение скорости в настройках имеет приоритет");
    Check(expert.Process(input with { Obstacles = [] }).Command.Gear == GearMode.Drive,
        "Эксперт: продолжает поиск в исходном направлении после проезда машины");
}

CheckNarrowParking();

static void CheckNarrowParking()
{
    // При вычитании длины из правой границы получалось 11.746497493496046.
    var section = new Area(11.746497493496047, 6, 6.49, 2.5);
    var candidate = new ParkingCandidate(section, .89, 0, 55);
    var reportAtLimit = new RoadReport([new([section], [candidate], [], [section])],
        [new(1, candidate, new(AccessStatus.Open, section.Width), false)]);
    var config = new VehicleSettings(new(4.6, 1.8, .5), 10, 4.4, Heading.East, 14, 5, 10);
    var initial = new VehiclePose(config.X, config.Y, 0);
    var decision = new ExpertSystem().Process(new ExpertInput(reportAtLimit, [], initial, config, 36, 6, 2.5, 1));
    Check(decision.Target != null, "Эксперт: резервирование всей длины проёма без ошибки округления");

    foreach (bool edge in new[] { false, true })
    {
        var lane = new Area(0, 6, 36, 2.5);
        Area[] neighbours = edge ? [new(0, 6.35, 27.68, 1.8)] : [new(7.1, 6.35, 4.7, 1.8), new(18.39, 6.35, 4.3, 1.8)];
        var world = new Map(36, 8.5, lane, neighbours, []);
        var objects = neighbours.Select((a, i) => new ExpertObstacle(i.ToString(), a)).ToArray();
        var vehicle = new VehicleKinematics(initial, new ManoeuvrePlanner(config.Size, config.MaxSpeed).Wheelbase, config);
        var expert = new ExpertSystem();
        var sensor = new RaySensor();
        var observer = new RoadAnalyzer([lane]);
        bool usedForward = false;
        for (int i = 0; i < 1200; i++)
        {
            var pose = vehicle.Pose;
            var scan = sensor.Scan(new SensorPose(pose.X, pose.Y, config.SensorRange), world);
            var observation = observer.Observe(pose.X, config.Size, [scan.ToArray()]);
            decision = expert.Process(new ExpertInput(observation, objects, pose, config, 36, 6, 2.5, 1,
                observer.CheckSpot, ContinuousSearch: true));
            usedForward |= decision.ManoeuvreCode == "вперёд_вправо";
            if (decision.Completed) break;
            vehicle.Apply(decision.Command, TimeSpan.FromMilliseconds(50));
            var hull = Geometry.Corners(vehicle.Pose.X, vehicle.Pose.Y, 4.6, 1.8, vehicle.Pose.HeadingDegrees);
            if (hull.Any(p => p.Y > world.Height || p.Y < 0 || p.X < 0 || p.X > world.Width) ||
                neighbours.Any(a => Geometry.PolygonsIntersect(hull, Geometry.RectCorners(a))))
                throw new Exception("Выход за границу или столкновение при заезде");
        }
        if (edge)
            Check(usedForward && decision.Completed && vehicle.Pose.X > 30 && vehicle.Pose.Y > 6.9,
                "Эксперт: въезд передним ходом в конце улицы");
        else
            Check(decision.Completed && vehicle.Pose.X is > 14.5 and < 15.7 && vehicle.Pose.Y > 6.9,
                "Эксперт: парковка седана 4,6 м в проём 6,59 м с частичной потерей обзора");
    }

    // Два проёма у конца улицы. При откате к началу дуги сосед закрывает часть обзора.
    foreach (bool curbFree in new[] { true, false })
    {
        Area[] neighbours = [new(0, 6.35, 26.9, 1.8), new(0, 8.85, curbFree ? 28.9 : 36, 1.8)];
        Area[] lanes = [new(0, 6, 36, 2.5), new(0, 8.5, 36, 2.5)];
        var worlds = lanes.Select(l => new Map(36, 11, l, neighbours, [])).ToArray();
        var objects = neighbours.Select((a, i) => new ExpertObstacle(i.ToString(), a)).ToArray();
        var observer = new RoadAnalyzer(lanes);
        var sensor = new RaySensor();
        var expert = new ExpertSystem();
        var vehicle = new VehicleKinematics(new VehiclePose(32, 4.4, 0),
            new ManoeuvrePlanner(config.Size, config.MaxSpeed).Wheelbase, config);
        for (int i = 0; i < 1000; i++)
        {
            var pose = vehicle.Pose;
            var scans = worlds.Select(w => sensor.Scan(new SensorPose(pose.X, pose.Y, 14), w).ToArray()).ToArray();
            decision = expert.Process(new ExpertInput(observer.Observe(pose.X, config.Size, scans),
                objects, pose, config, 36, 6, 2.5, 2, observer.CheckSpot));
            if (decision.Completed) break;
            vehicle.Apply(decision.Command, TimeSpan.FromMilliseconds(50));
            var hull = Geometry.Corners(vehicle.Pose.X, vehicle.Pose.Y, 4.6, 1.8, vehicle.Pose.HeadingDegrees);
            if (hull.Any(p => p.X < 0 || p.X > 36 || p.Y < 0 || p.Y > 11) ||
                neighbours.Any(a => Geometry.PolygonsIntersect(hull, Geometry.RectCorners(a))))
                throw new Exception("Небезопасный манёвр у конца улицы");
        }
        Check(decision.Completed && decision.Target?.Row == (curbFree ? 2 : 1) &&
            (curbFree ? vehicle.Pose.Y > 9 : vehicle.Pose.Y < 8),
            curbFree ? "Заезд к бордюру через проёмы 9,1 и 7,1 м" : "Первый ряд при занятом месте у бордюра");
    }
}

// Регрессии: цель не должна метаться при изменении обзора, а курс на запад поддерживается.
foreach (var (range, west, name) in new[]
{
    (14d, false, "Эксперт: выбранная цель удерживается при частичной потере обзора"),
    (24d, true, "Эксперт: парковка машины, смотрящей на запад"),
})
{
    double[] taken = [0, 4.5, 27, 31.5];
    var regMaps = new[] { 6d, 8.5 }.Select(top => new Map(36, 11, new Area(0, top, 36, 2.5), [],
        taken.Select((x, i) => new ParkedCar($"{top}-{i}", new Area(x, top + .35, 4.5, 1.8))).ToArray())).ToArray();
    var regConfig = new VehicleSettings(new VehicleSize(4.5, 1.8, .5), 18, 4.5,
        west ? Heading.West : Heading.East, range, 5, 10);
    var regExpert = new ExpertSystem();
    var regSensor = new RaySensor();
    var regAnalyzer = new RoadAnalyzer(regMaps.Select(m => m.Lane).ToArray());
    var regVehicle = new VehicleKinematics(new VehiclePose(18, 4.5, west ? 180 : 0), 2.7, regConfig);
    var boxes = regMaps.SelectMany(m => m.Cars).Select(c => c.Bounds).ToArray();
    bool done = false;
    for (int step = 0; step < 2400 && !done; step++)
    {
        var pose = regVehicle.Pose;
        var eye = new SensorPose(pose.X, pose.Y, range);
        var regReport = regAnalyzer.Observe(pose.X, regConfig.Size, regMaps.Select(m => regSensor.Scan(eye, m).ToArray()).ToArray());
        var seen = regMaps.SelectMany(m => m.Cars).Where(c => new[] { c.Bounds.X, c.Bounds.X + c.Bounds.Width }.Any(x =>
                RaySensor.Visible(eye, x, c.Bounds.Y, boxes, c.Bounds)))
            .Select(c => new ExpertObstacle(c.Id, c.Bounds)).ToArray();
        var outcome = regExpert.Process(new ExpertInput(regReport, seen, pose, regConfig, 36, 6, 2.5, 2, regAnalyzer.CheckSpot));
        done = outcome.Completed;
        if (!done) regVehicle.Apply(outcome.Command, TimeSpan.FromMilliseconds(50));
    }
    Check(done, name);
}

CheckTravelLanes();
CheckVehicleSettings();

static void CheckTravelLanes()
{
    foreach (double width in new[] { 3, 5.9, 6, 9.9, 10, 16 })
    {
        var world = new Map(80, width + 5, new Area(0, width, 80, 5), [], []);
        foreach (var (length, breadth) in Settings.VehicleSizes)
        foreach (bool west in new[] { false, true })
        {
            double x = west ? 55 : 25;
            var target = new ParkedCar("test", new Area(x - length / 2, width + (5 - breadth) / 2, length, breadth));
            var traffic = new TrafficPhysics();
            if (!traffic.TryStart(new(1, target, true), [world])) throw new Exception($"Нет въезда при ширине {width}");
            var pose = traffic.Step(TimeSpan.FromSeconds(.1)).Pose ?? throw new Exception("Нет позы");
            double expected = width < 6 ? width / 2 : width * (west ? .25 : .75);
            if (Math.Abs(pose.Y - expected) > .001 || pose.HeadingDegrees != (west ? 180 : 0))
                throw new Exception($"Неверная полоса при ширине {width}, длине {length}, курс {pose.HeadingDegrees}");
        }
        Check(true, $"Полосы движения при ширине {width} м, оба направления и все категории");
    }
}


static void CheckVehicleSettings()
{
    // Проверяем не только исходную генерацию, но и заявки на въезд после неё.
    for (int model = 0; model < Settings.VehicleSizes.Length; model++)
    {
        var filter = new Settings(1, 1, 0, VehicleModel: model);
        var populated = WorldMap.Generate(54, filter, 42, 6, 3).Snapshot();
        var incoming = WorldMap.Generate(54, filter with { InitialOccupancy = 0 }, 42, 6, 3).Requests(1);
        var (length, width) = Settings.VehicleSizes[model];
        Check(populated.Cars.Length > 0 && incoming.Count > 0 &&
            populated.Cars.Concat(incoming.Select(r => r.Car)).All(c => c.Bounds.Width == length && c.Bounds.Height == width),
            $"Категория {model}: габариты при генерации и въезде");
    }

    foreach (int model in new[] { 0, 3, 12 })
    foreach (var heading in new[] { Heading.North, Heading.South })
    {
        var (length, width) = Settings.VehicleSizes[model];
        double roadWidth = model == 12 ? 8.2 : 6;
        var lane = new Area(0, roadWidth, 36, 3.2);
        var world = new Map(36, roadWidth + lane.Height, lane, [], []);
        var config = new VehicleSettings(new(length, width, .5), 10, roadWidth / 2, heading, 14, 5, 5 / 3.6);
        var vehicle = new VehicleKinematics(new VehiclePose(10, config.Y, heading == Heading.North ? -90 : 90),
            length * .6, config);
        var observer = new RoadAnalyzer([lane]);
        var sensor = new RaySensor();
        var expert = new ExpertSystem();
        bool turned = false;
        for (int step = 0; step < 3000 && !expert.Completed; step++)
        {
            var pose = vehicle.Pose;
            var scans = sensor.Scan(new SensorPose(pose.X, pose.Y, 14), world).ToArray();
            var report = observer.Observe(pose.X, config.Size, [scans]);
            var decision = expert.Process(new ExpertInput(report, [], pose, config, 36, roadWidth, lane.Height, 1, observer.CheckSpot));
            vehicle.Apply(decision.Command, TimeSpan.FromMilliseconds(50));
            var after = vehicle.Pose;
            turned |= Math.Abs(after.HeadingDegrees) is (> 30 and < 60) or (> 120 and < 150);
            if (Math.Abs(after.Speed) > config.MaxSpeed + 1e-8 ||
                Math.Abs(Geometry.NormalizeDegrees(after.HeadingDegrees - pose.HeadingDegrees)) > 5 ||
                Geometry.Corners(after.X, after.Y, length, width, after.HeadingDegrees)
                    .Any(p => p.X < 0 || p.X > 36 || p.Y < 0 || p.Y > world.Height))
                throw new Exception($"Нарушение ограничений {model} {heading}");
        }
        Check(turned && expert.Completed, $"Поперечный старт {heading}, модель {model}, лимит 5 км/ч");
    }
}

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
