namespace Parking.WinForms;

internal enum ScenarioEvent { None, Intercept, Release }

internal static class DemoScenarios
{
    public static readonly string[] Names =
    [
        "0 мест", "1 место", "2 места",
        "Перехват места", "Освобождение места",
        "Случайная карта", "Своя карта"
    ];

    public const int RandomIndex = 5, CustomIndex = 6;

    public static Scenario Create(int index)
    {
        return index switch
        {
            0 => Make(36, 10, ScenarioEvent.None, [0, 4.5, 9, 13.5, 18, 22.5, 27, 31.5]),
            1 => Make(36, 18, ScenarioEvent.None, [0, 4.5, 9, 22.5, 27, 31.5]),
            2 => Make(36, 18, ScenarioEvent.None, [0, 4.5, 27, 31.5], [0, 4.5, 27, 31.5]),
            3 => Make(60, 15, ScenarioEvent.Intercept, [0, 4.5, 9, 13.5, 31.5, 49.5, 54]),
            4 => Make(36, 8, ScenarioEvent.Release, [0, 4.5, 13.5, 22.5, 27, 31.5]),
            RandomIndex => Scenario.Default with
            {
                Road = Scenario.Default.Road with { Seed = Random.Shared.Next() }
            },
            CustomIndex => Make(36, 10, ScenarioEvent.None, [], []) with { DynamicObjects = false },
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
    }

    private static Scenario Make(int length, double startX, ScenarioEvent script, params double[][] rows)
    {
        var road = new RoadOptions(length, 6, 2.5, rows.Length,
            new Settings(0, 0, 0, Dynamic: script != ScenarioEvent.None));
        var objects = rows.SelectMany((row, i) => row.Select((x, j) =>
        {
            var id = script == ScenarioEvent.Release && x == 13.5 ? "release" : $"R{i + 1}C{j + 1}";
            return Fleet.FromMap(new ParkedCar(id, new Area(x, 6.35 + i * 2.5, 4.5, 1.8)));
        })).ToArray();
        return new Scenario(road, new VehicleSettings(new VehicleSize(4.5, 1.8, .5),
            startX, 4.5, Heading.East, length >= 50 ? 50 : 24, 5, 10), 3, 0x1675ed,
            objects, DynamicObjects: true, Script: script);
    }
}
