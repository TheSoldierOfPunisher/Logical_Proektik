using Parking.Contracts;
using Parking.Logic.Analysis;
using Parking.Logic.World;

namespace Parking.WinForms;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MapPreview());
    }
}

sealed class MapPreview : Form
{
    private RoadOptions options = new(36, 6, 2.5, 2, new Settings());
    private int LengthMetres => options.Length;
    private VehicleSettings start = new(new(4.5, 1.8, .5), 4.5, 29, Heading.North, 14, 5, 10);
    private RoadLayout LayoutMap => new(LengthMetres, vertical.Checked);
    private bool updating;
    private double Offset => vertical.Checked ? start.X : start.Y;
    private string Dimensions => $"{start.Size.Length:F1} × {start.Size.Width:F1} м   ·   Место от {start.Size.Length + 2 * start.Size.EndMargin:F1} м";
    private readonly ISensorSystem sensor = new MockSensor();
    private readonly TrackBar position = new() { Minimum = 25, Maximum = 335, Value = 70,
        TickFrequency = 25, Width = 105 };
    private readonly NumericUpDown range = new() { Minimum = 1, Maximum = 50, Value = 14, Width = 62, DecimalPlaces = 1 };
    private readonly CheckBox vertical = new() { Text = "Вертикально", Checked = true, AutoSize = true };
    private readonly ListView ranking = new() { View = View.Details, FullRowSelect = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, GridLines = true };
    private SpotTarget? tracked;
    private ParkingRoad road = null!;
    private RoadAnalyzer analyzer = null!;
    private RoadReport report = null!;
    private int seed = 42, seconds;
    private double XMetres => position.Value / 10d;

    public MapPreview()
    {
        Text = "Параллельная парковка · Обзор и доступ";
        ClientSize = new Size(1080, 740);
        MinimumSize = new Size(1010, 700);
        DoubleBuffered = ResizeRedraw = true;
        var step = new Button { Text = "Шаг +5 с", Width = 105 };
        var reset = new Button { Text = "Карта ▾", Width = 115 };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 60, Padding = new Padding(12, 10, 0, 0) };
        var settings = new Button { Text = "Автомобиль", Width = 112 };
        settings.Click += (_, _) =>
        {
            using var dialog = new VehicleDialog(start, LayoutMap, options.Width);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            start = dialog.Result;
            SetStart();
            analyzer = new RoadAnalyzer(road.Lanes);
            Observe();
        };
        var environment = new Button { Text = "Окружение", Width = 105 };
        environment.Click += (_, _) =>
        {
            using var dialog = new EnvironmentDialog(options);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            ApplyOptions(dialog.Result);
            step.Text = $"Шаг +{options.Traffic.IntervalSeconds} с";
        };
        bar.Controls.AddRange([settings, environment, step, reset, vertical, new Label { Text = "Обзор, м", AutoSize = true },
            range, new Label { Text = "Путь", AutoSize = true }, position]);
        Controls.AddRange([bar, ranking]);
        foreach (var (title, width) in new (string,int)[] { ("Ряд", 50), ("От — до, м", 122),
            ("Длина", 75), ("Балл", 65), ("Проём, м", 90), ("Прямой доступ", 155), ("Изменился", 105) })
            ranking.Columns.Add(title, width);
        ranking.MouseDoubleClick += (_, e) =>
        {
            if (ranking.GetItemAt(e.X, e.Y)?.Tag is RowCandidate selected)
            {
                tracked = SpotTarget.From(selected);
                Invalidate();
            }
        };
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { tracked = null; Invalidate(); }
        };
        Scenario CaptureScenario() => new(options, start, vertical.Checked, seed, road.SnapshotCars());
        void OpenScenario(Scenario scenario, bool editing = false)
        {
            var next = scenario.CreateRoad();
            updating = true;
            options = scenario.Road;
            seed = scenario.Seed;
            start = scenario.Vehicle;
            vertical.Checked = scenario.Vertical;
            road = next;
            analyzer = new RoadAnalyzer(road.Lanes);
            step.Text = $"Шаг +{options.Traffic.IntervalSeconds} с";
            if (!editing) tracked = null;
            if (!editing) { seconds = 0; SetStart(); }
            updating = false;
            Arrange();
            Observe();
        }
        var menu = new ContextMenuStrip();
        reset.Disposed += (_, _) => menu.Dispose();
        reset.Click += (_, _) => menu.Show(reset, 0, reset.Height);
        menu.Items.Add("Редактор карты…", null, (_, _) =>
        {
            using var editor = new MapEditorDialog(CaptureScenario());
            if (editor.ShowDialog(this) == DialogResult.OK) OpenScenario(editor.Result, true);
        });
        menu.Items.Add("Новая случайная карта", null, (_, _) => { seed = Random.Shared.Next(); ResetRoad(); });
        var examples = new ToolStripMenuItem("Готовые карты");
        foreach (var (name, scenario) in Scenario.Examples())
            examples.DropDownItems.Add(name, null, (_, _) => OpenScenario(scenario));
        menu.Items.Add(examples);
        menu.Items.Add(new ToolStripSeparator());
        void ScenarioFile(bool saving)
        {
            using FileDialog file = saving ? new SaveFileDialog { FileName = "parking.json" } : new OpenFileDialog();
            file.Filter = "Сценарий парковки (*.json)|*.json";
            file.DefaultExt = "json";
            if (file.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                if (saving) CaptureScenario().Save(file.FileName);
                else OpenScenario(Scenario.Load(file.FileName));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or System.Text.Json.JsonException or ArgumentException or OverflowException)
            {
                MessageBox.Show(this, ex.Message, "Ошибка сценария", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        menu.Items.Add("Сохранить сценарий…", null, (_, _) => ScenarioFile(true));
        menu.Items.Add("Загрузить сценарий…", null, (_, _) => ScenarioFile(false));
        vertical.CheckedChanged += (_, _) =>
        {
            if (updating) return;
            start = start.Rotate(new RoadLayout(LengthMetres, !vertical.Checked));
            Arrange();
            Observe();
        };
        position.ValueChanged += (_, _) => Observe();
        range.ValueChanged += (_, _) =>
        {
            start = start with { SensorRange = (double)range.Value };
            Observe();
        };
        step.Click += (_, _) =>
        {
            road.Advance(TimeSpan.FromSeconds(options.Traffic.IntervalSeconds));
            seconds += options.Traffic.IntervalSeconds;
            Observe();
        };
        Resize += (_, _) => Arrange();
        ResetRoad();
        Arrange();
    }

    private void ApplyOptions(RoadOptions next)
    {
        if (next == options) return;
        if (next == (options with { Traffic = next.Traffic }) &&
            next.Traffic.InitialOccupancy == options.Traffic.InitialOccupancy)
        {
            options = next;
            road.ConfigureTraffic(next.Traffic);
            Invalidate();
            return;
        }

        // Сохраняем расстояние от начала дороги, а не от верхней кромки окна.
        var body = start.LocalBounds(LayoutMap);
        double margin = Math.Ceiling(body.Height * 5) / 10;
        if (2 * margin > next.Width + 1e-8)
        {
            MessageBox.Show(this, "Машина не помещается на дороге. Увеличьте ширину или смените ориентацию машины.");
            return;
        }
        double edge = Math.Ceiling(body.Width * 5) / 10;
        double along = Math.Clamp(body.X + body.Width/2, edge, next.Length - edge);
        double offset = Math.Clamp(Offset, margin, Math.Max(margin, next.Width - margin));
        start = vertical.Checked ? start with { X = offset, Y = next.Length - along }
            : start with { X = along, Y = offset };
        options = next;
        ResetRoad();
    }

    private void Arrange()
    {
        int left = vertical.Checked ? ClientSize.Width - 425 : 20;
        int top = vertical.Checked ? 200 : ClientSize.Height - 187;
        ranking.SetBounds(left, top, ClientSize.Width - left - 20, vertical.Checked ? Math.Min(230, ClientSize.Height - top - 130) : 166);
        int[] widths = vertical.Checked ? [42, 0, 68, 58, 80, 129, 0] : [50,122,75,65,90,155,105];
        for (int i = 0; i < widths.Length; i++) ranking.Columns[i].Width = widths[i];
        Invalidate();
    }

    private void SetStart()
    {
        updating = true;
        var bounds = start.LocalBounds(LayoutMap);
        int edge = (int)Math.Ceiling(bounds.Width * 5);
        position.Minimum = edge;
        position.Maximum = LengthMetres * 10 - edge;
        position.Value = (int)Math.Round((bounds.X + bounds.Width/2) * 10);
        range.Value = (decimal)start.SensorRange;
        updating = false;
    }

    private void ResetRoad()
    {
        tracked = null;
        SetStart();
        seconds = 0;
        road = new ParkingRoad(LengthMetres, options.Rows, options.Traffic, seed, roadWidth: options.Width, laneWidth: options.LaneWidth);
        analyzer = new RoadAnalyzer(road.Lanes);
        Observe();
    }

    private void Observe()
    {
        if (updating) return;
        var scans = road.Scan(sensor, new SensorPose(XMetres, Offset, start.SensorRange));
        report = analyzer.Observe(XMetres, start.Size, scans);
        ranking.BeginUpdate();
        ranking.Items.Clear();
        foreach (var item in report.Candidates)
        {
            var c = item.Candidate;
            var gap = c.Gap;
            var status = item.Access.Status switch
            {
                AccessStatus.Open => "Открыт",
                AccessStatus.Partial => "Частичный",
                AccessStatus.Blocked => "Перекрыт",
                _ => "Неизвестен"
            };
            var row = ranking.Items.Add(item.Row.ToString());
            row.Tag = item;
            if (item.AccessChanged) status += " *";
            row.SubItems.AddRange(new string[] { $"{gap.X:F2} — {gap.X+gap.Width:F2}", $"{gap.Width:F2}",
                $"{c.Score:F1}", $"{item.Access.LongestOpening:F2}", status, item.AccessChanged ? "Да" : "—" });
            if (item.Access.Status != AccessStatus.Open) row.ForeColor = Color.SaddleBrown;
        }
        ranking.EndUpdate();
        Invalidate();
    }

    private string TrackingText()
    {
        if (tracked == null) return vertical.Checked ? "Прямой доступ    * изменение проёма"
            : "Двойной щелчок — выбрать место · Esc — снять";
        var check = analyzer.CheckSpot(tracked);
        string state = check.Occupancy switch
        {
            SpotOccupancy.Free => "свободно",
            SpotOccupancy.Occupied => "занято",
            SpotOccupancy.PartiallyOccupied => "частично занято",
            _ => "нет полного обзора"
        };
        string access = check.Access.Status switch
        {
            AccessStatus.Open => "открыт",
            AccessStatus.Blocked => "перекрыт",
            AccessStatus.Partial => "частичный",
            _ => "неизвестен"
        };
        return $"Ряд {tracked.Row} · {state} · доступ {access}";
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        bool up = vertical.Checked;
        var layout = new RoadLayout(LengthMetres, up);
        float across = (float)(options.Width + options.Rows * options.LaneWidth);
        void PaintRoad(float left, float top, float scale, float start, float span, bool overview)
        {
            var state = g.Save();
            g.TranslateTransform(left, top);
            g.SetClip(new RectangleF(0, 0, (up ? across : span)*scale, (up ? span : across)*scale));
            if (up) g.TranslateTransform(0, -start * scale);
            void Draw(Area a, Brush brush, string label = "")
            {
                var b = layout.ToWorld(a);
                var rect = new RectangleF((float)b.X*scale, (float)b.Y*scale, (float)b.Width*scale, (float)b.Height*scale);
                g.FillRectangle(brush, rect);
                if (overview || label.Length == 0) return;
                var size = g.MeasureString(label, Font);
                if (size.Width <= rect.Width && size.Height <= rect.Height)
                    g.DrawString(label, Font, Brushes.Black, rect.X+(rect.Width-size.Width)/2, rect.Y+(rect.Height-size.Height)/2);
            }
            Draw(new(0,0,LengthMetres,options.Width), Brushes.DarkSlateGray);
            for (int i = 0; i < LengthMetres; i += 4) Draw(new(i, options.Width/2, 2, .08), Brushes.WhiteSmoke);
            var body = this.start.LocalBounds(layout);
            Draw(body with { X = XMetres - body.Width / 2 }, Brushes.LightSkyBlue,
                "↑→↓←"[(int)this.start.Direction].ToString());
            foreach (var lane in road.Lanes) Draw(lane, Brushes.SlateGray);
            foreach (var row in report.Rows)
            {
                foreach (var gap in row.Gaps)
                    Draw(gap, row.Candidates.Any(c => c.Gap == gap) ? Brushes.PaleGreen : Brushes.Wheat, $"{gap.Width:F1}");
                foreach (var blocked in row.Blocked) Draw(blocked, Brushes.Coral);
            }
            if (options.Rows == 2) Draw(new(0,options.Width + options.LaneWidth - .03,LengthMetres,.06), Brushes.White);
            if (tracked != null)
            {
                var b = layout.ToWorld(tracked.Bounds);
                using var outline = new Pen(Color.Indigo, overview ? 2 : 3);
                g.DrawRectangle(outline, (float)b.X*scale, (float)b.Y*scale,
                    (float)b.Width*scale, (float)b.Height*scale);
            }
            g.Restore(state);
        }

        if (up)
        {
            float height = ClientSize.Height - 117;
            float width = ranking.Left - 60;
            float mini = Math.Min(height / LengthMetres, Math.Min(width * .31f / across, height / (across * 2.4f)));
            float scale = Math.Min((width - mini * across) / across, height / 14);
            float span = Math.Min(LengthMetres, height / scale);
            float start = Math.Clamp(LengthMetres - (float)XMetres - span/2, 0, LengthMetres - span);
            float left = 20 + (width - (scale + mini)*across) / 2;
            float overviewLeft = left + scale*across + 20;
            g.DrawString($"Участок у машины   ·   {span:F1} м", Font, Brushes.DarkSlateGray, left, 65);
            g.DrawString("Вся дорога", Font, Brushes.DarkSlateGray, overviewLeft, 65);
            PaintRoad(left, 94, scale, start, span, false);
            PaintRoad(overviewLeft, 94, mini, 0, LengthMetres, true);
            using var frame = new Pen(Color.DodgerBlue, 3);
            g.DrawRectangle(frame, overviewLeft - 2, 94 + start*mini, across*mini + 4, span*mini);
        }
        else
        {
            float height = ranking.Top - 135;
            float scale = Math.Min((ClientSize.Width - 40) / (float)LengthMetres, height / across);
            PaintRoad((ClientSize.Width - LengthMetres*scale)/2, 70 + (height - across*scale)/2, scale, 0, LengthMetres, false);
        }
        void Note(string s, int y) => g.DrawString(s, Font, Brushes.DarkSlateGray, ranking.Left, y);
        Note($"{seconds} с   ·   Позиция {XMetres:F1} м   ·   По размеру: {report.Candidates.Length}", ranking.Top - 54);
        if (up)
        {
            Note("Двойной щелчок — выбрать место · Esc — снять", 85);
            Note(Dimensions, 114);
            Note(TrackingText(), ranking.Top - 27);
            Note("Зелёный — подходит   ·   Жёлтый — мало места", ranking.Bottom + 18);
            Note("Серый — вне обзора    ·    Оранжевый — занято", ranking.Bottom + 46);
            Note("Синяя рамка — участок на крупном плане.", ranking.Bottom + 74);
            Note("Балл учитывает близость и длину.", ranking.Bottom + 102);
        }
        else
        {
            Note(Dimensions + "     " + TrackingText(), ranking.Top - 27);
        }
    }
}
