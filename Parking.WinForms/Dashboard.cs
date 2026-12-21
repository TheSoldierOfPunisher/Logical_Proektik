namespace Parking.WinForms;

// Permanent instruments. All readings come from the same frame as the map.
internal sealed class Dashboard : Control
{
    Frame? frame;
    Scenario scene = Scenario.Default;
    public void UpdateData(Frame data, Scenario input)
    {
        frame = data; scene = input; Invalidate();
    }
    public Dashboard()
    {
        DoubleBuffered = ResizeRedraw = true;
        BackColor = Color.White;
        Size = new(290, 213);
        AccessibleName = "Скорость, руль и стадия парковки";
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (frame is not Frame f) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(Width / 290f, Height / 213f);
        using var font = new Font("Segoe UI", 13, GraphicsUnit.Pixel);
        using var bold = new Font("Segoe UI Semibold", 14, GraphicsUnit.Pixel);
        using var large = new Font("Segoe UI Semibold", 26, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(Theme.Ink);
        using var muted = new SolidBrush(Theme.Muted);
        using var blue = new SolidBrush(Theme.Blue);
        using var paper = new SolidBrush(Theme.Paper);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
        void Label(string s, Font type, Brush brush, float x, float y, float w, float h = 20)
            => g.DrawString(s, type, brush, new RectangleF(x - w / 2, y - h / 2, w, h), fmt);

        var car = f.Driver;
        var save = g.Save();
        g.TranslateTransform(45, 28);
        float scale = Math.Min(64 / (float)car.Length, 34 / (float)car.Width);
        g.ScaleTransform(scale, scale);
        Fleet.Draw(g, car with { X = 0, Y = 0, Angle = 0 }, false, false);
        g.Restore(save);
        g.DrawString(Fleet.Names[car.Model], bold, ink, 90, 8);
        g.DrawString($"{car.Length:F2} × {car.Width:F2} м", font, muted, 90, 29);

        using var arc = new Pen(Theme.C(0xe1e8f1), 7) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(arc, 23, 65, 108, 108, 145, 250);
        if (f.Speed is double speed)
        {
            // GDI+ бросает ExternalException на дуге почти нулевой длины,
            // например при скорости 0,00001 м/с в конце торможения.
            float sweep = (float)Math.Min(250, 250 * Math.Abs(speed) / scene.Start.MaxSpeed);
            arc.Color = Theme.Blue;
            if (sweep >= 0.5f) g.DrawArc(arc, 23, 65, 108, 108, 145, sweep);
        }
        using var tick = new Pen(Theme.Muted, 1.3f);
        for (int i = 0; i <= 10; i++)
        {
            var mark = g.Save();
            g.TranslateTransform(77, 119);
            g.RotateTransform(145 + 25 * i);
            g.DrawLine(tick, i % 5 == 0 ? 40 : 43, 0, 46, 0);
            g.Restore(mark);
        }
        Label(f.Speed is double v ? $"{Math.Abs(v) * 3.6:F1}" : "—", large, ink, 77, 112, 105, 34);
        Label("км/ч", font, muted, 77, 136, 68);
        Label("Скорость", bold, ink, 77, 164, 132);

        save = g.Save();
        g.TranslateTransform(214, 102);
        // Полтора оборота от центра до упора. Угол передних колёс
        // отдельно показан в телеметрии и ограничен радиусом машины.
        double limit = Parking.Physics.VehiclePhysics.SteeringLimit(Math.Max(.5, car.Length * .6), scene.Start.TurningRadius);
        double wheelAngle = Math.Clamp((f.Steering ?? 0) / limit, -1, 1) * (car.Model < 2 ? limit : 540);
        g.RotateTransform((float)wheelAngle);
        using var rim = new Pen(Theme.C(0x465b73), 5) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawEllipse(rim, -31, -31, 62, 62);
        g.DrawLine(rim, -29, -6, 0, 1); g.DrawLine(rim, 29, -6, 0, 1); g.DrawLine(rim, 0, 0, 0, 30);
        g.FillEllipse(ink, -11, -11, 22, 22);
        g.FillEllipse(paper, -5, -5, 10, 10);
        g.FillRectangle(f.Steering.HasValue ? blue : muted, -3, -34, 6, 6);
        g.Restore(save);
        Label(f.Steering.HasValue ? $"{wheelAngle:+0;-0;0}°" : "—", font, muted, 214, 146, 125);
        Label("Руль", bold, ink, 214, 164, 125);
        using var band = Theme.Round(12, 181, 266, 29, 8);
        g.FillPath(paper, band);
        Label("Этап  ·  " + (f.Phase ?? "—"), font, ink, 145, 195, 254);
    }
}

internal sealed class SensorDiagram : Control
{
    public Frame? Data;
    public SensorDiagram() { Size = new(250, 116); DoubleBuffered = true; BackColor = Color.White; }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Data is not Frame f) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(Width / 250f, Height / 116f);
        using var bg = new SolidBrush(Theme.Paper);
        using var box = Theme.Round(0, 0, 250, 116, 12);
        g.FillPath(bg, box);
        var b = f.Driver;
        g.TranslateTransform(125, 58);
        float k = Math.Min(146 / (float)b.Length, 68 / (float)b.Width);
        g.ScaleTransform(k, k);
        g.RotateTransform(-(float)b.Angle);
        g.TranslateTransform(-b.Center.X, -b.Center.Y);
        Fleet.Draw(g, b, false, false);
        foreach (var s in f.Sensors)
        {
            using var brush = new SolidBrush(Canvas.Signal(s.State));
            g.FillEllipse(Brushes.White, s.Origin.X - 6 / k, s.Origin.Y - 6 / k, 12 / k, 12 / k);
            g.FillEllipse(brush, s.Origin.X - 4 / k, s.Origin.Y - 4 / k, 8 / k, 8 / k);
        }
    }
}

internal static class Summaries
{
    static string Text(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
    static string Lines(string[]? values) => values is { Length: > 0 } ? string.Join("\n", values) : "—";
    public static readonly string[] Fields = ["Цель", "Выбранное место", "Причина выбора", "Манёвр", "Команды", "Факты", "Активные правила", "Степени принадлежности", "Вывод", "Причина остановки", "Перепланирование", "Смена цели", "Итог"];
    public static string Expert(Decision? d) => string.Join("\n", Fields.Zip(Values(d), (title, value) => title + "   " + value));
    public static string Brief(Decision? d)
    {
        if (d == null) return "Экспертная система: нет решения";
        var parts = new List<string> { d.Goal };
        if (d.Target is Area a) parts.Add($"место X {a.X:F1}…{a.X + a.Width:F1}");
        if (!string.IsNullOrWhiteSpace(d.Stop) && d.Stop != "—") parts.Add(d.Stop);
        if (!string.IsNullOrWhiteSpace(d.Replan) && d.Replan != "—") parts.Add(d.Replan);
        if (!string.IsNullOrWhiteSpace(d.Change) && d.Change != "—") parts.Add(d.Change);
        if (!string.IsNullOrWhiteSpace(d.Result) && d.Result != "—") parts.Add(d.Result);
        return string.Join(" · ", parts);
    }
    public static string[] Values(Decision? d)
    {
        string target = d?.Target is Area a ? $"X {a.X:F2}   Y {a.Y:F2}\n{a.Width:F2} × {a.Height:F2} м" : "—";
        var membership = d?.Membership is { Count: > 0 } ? string.Join("\n", d.Membership.Select(p => $"{p.Key}   {p.Value:F3}")) : "—";
        return [Text(d?.Goal), target, Text(d?.Reason), Text(d?.Manoeuvre), Text(d?.Commands), Lines(d?.Facts), Lines(d?.Rules), membership, Text(d?.Inference), Text(d?.Stop), Text(d?.Replan), Text(d?.Change), Text(d?.Result)];
    }
}
