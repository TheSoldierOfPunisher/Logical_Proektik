using Parking.Logic.Expert.Knowledge;

namespace Parking.Logic.Expert.Planning;

public enum GearMode { Drive, Reverse, Park }

public sealed record VehiclePose(double X, double Y, double HeadingDegrees, double Speed = 0, double SteeringDegrees = 0)
{
    public PointD Point => new(X, Y);
}

public sealed record PathPoint(
    double X,
    double Y,
    double HeadingDegrees,
    double SteeringDegrees,
    GearMode Gear,
    string Stage,
    double Distance,
    double Speed)
{
    public PointD Point => new(X, Y);
}

public sealed record ManoeuvreSegment(
    string Code,
    string Title,
    GearMode Gear,
    double SteeringDegrees,
    double Speed,
    double StartDistance,
    double EndDistance,
    IReadOnlyList<PathPoint> Points);

public sealed record PlannedTrajectory(
    string Code,
    string Title,
    IReadOnlyList<PathPoint> Points,
    IReadOnlyList<ManoeuvreSegment> Segments,
    double EntryStartDistance,
    double FirstArcEndDistance,
    PointD StartPose,
    VehiclePose FinishPose)
{
    public bool Feasible { get; init; } = true;
    public bool CollisionFree { get; init; } = true;
    public double TotalLength => Points.Count == 0 ? 0 : Points[^1].Distance;
    public bool DriveIn => Segments.Any(s => s.Code == "вперёд_вправо");
    public bool HasReverseStage => Segments.Any(s => s.Gear == GearMode.Reverse);

    public PathPoint? AtDistance(double distance)
    {
        if (Points.Count == 0) return null;
        if (distance <= Points[0].Distance) return Points[0];
        for (int i = 1; i < Points.Count; i++)
        {
            if (Points[i].Distance < distance) continue;
            var a = Points[i - 1]; var b = Points[i];
            double span = b.Distance - a.Distance;
            double t = span < 1e-9 ? 1 : Math.Clamp((distance - a.Distance) / span, 0, 1);
            return b with
            {
                X = a.X + (b.X - a.X) * t,
                Y = a.Y + (b.Y - a.Y) * t,
                HeadingDegrees = a.HeadingDegrees + Geometry.NormalizeDegrees(b.HeadingDegrees - a.HeadingDegrees) * t,
                Distance = distance
            };
        }
        return Points[^1];
    }

    // Ближайшая точка плана и пройденная по плану дистанция (для отслеживания прогресса).
    public (int Index, double Distance) Nearest(double x, double y, int hint = 0, bool approachOnly = false)
    {
        if (Points.Count == 0) return (0, 0);
        // Дуга заднего хода почти совпадает с прямой подъезда у точки смены передачи.
        int count = approachOnly && EntryStartDistance > 0 ? Segments[0].Points.Count : Points.Count;
        int from = Math.Clamp(hint - 4, 0, count - 1);
        int to = Math.Min(count - 1, hint + 40);
        int best = from;
        double bestDist = double.PositiveInfinity;
        for (int i = from; i <= to; i++)
        {
            double d = Geometry.Distance(x, y, Points[i].X, Points[i].Y);
            if (d >= bestDist) continue;
            bestDist = d; best = i;
        }
        // Если автомобиль далеко от локального окна, ищем по всему плану.
        if (bestDist > 2.5)
        {
            for (int i = 0; i < count; i++)
            {
                double d = Geometry.Distance(x, y, Points[i].X, Points[i].Y);
                if (d >= bestDist) continue;
                bestDist = d; best = i;
            }
        }
        return (best, Points[best].Distance);
    }

    public IReadOnlyList<PathPoint> Remaining(double progress, double carX, double carY)
    {
        var result = new List<PathPoint> { new(carX, carY, Points.Count > 0 ? Points[0].HeadingDegrees : 0, 0,
            Points.Count > 0 ? Points[0].Gear : GearMode.Park, Points.Count > 0 ? Points[0].Stage : "", progress,
            Points.Count > 0 ? Points[0].Speed : 0) };
        foreach (var p in Points)
            if (p.Distance > progress + 1e-6) result.Add(p);
        return result;
    }
}

public static class ManoeuvreText
{
    public static string Title(string code) => code switch
    {
        "подъезд_вперёд" => "Подъезд вперёд к точке старта",
        "подъезд_назад" => "Подъезд задним ходом к точке старта",
        "восстановление" => "Восстановление траектории",
        "вперёд_вправо" => "Заезд передним ходом с рулём вправо",
        "вперёд_влево" => "Выравнивание передним ходом с рулём влево",
        "заезд_вправо" => "Задний ход с рулём вправо (заезд в промежуток)",
        "выравнивание_влево" => "Задний ход с рулём влево (выравнивание)",
        "стоп_препятствие" => "Стоп: препятствие на траектории",
        "остановка" => "Остановка и фиксация",
        "выравнивание" => "Выравнивание кузова",
        "коррекция_в_месте" => "Финальная коррекция положения и курса",
        "завершено" => "Парковка завершена",
        "уступить" => "Пропускаем движущийся автомобиль",
        "ожидание" => "Ожидание свободного места",
        "поиск_вперёд" => "Обследование улицы вперёд",
        "поиск_назад" => "Повторное обследование улицы задним ходом",
        _ => code
    };

    public static string Goal(string code) => code switch
    {
        "поиск" => "Поиск свободного парковочного места",
        "подъезд" => "Подъезд к выбранному месту",
        "заезд" => "Заезд в выбранное место",
        "выравнивание" => "Выравнивание автомобиля в месте",
        "остановка" => "Остановка и фиксация в месте",
        "стоп_препятствие" => "Безопасная остановка: препятствие на траектории",
        "завершено" => "Парковка завершена",
        _ => code
    };
}
