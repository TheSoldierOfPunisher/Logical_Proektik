using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Parking.WinForms;

internal sealed class MainForm : Form
{
    readonly Canvas canvas = new();
    readonly Dashboard dash = new();
    readonly FlowLayoutPanel left = Column(212);
    readonly Panel right = new() { Width = 290, BackColor = Color.White };
    readonly FlowLayoutPanel[] pages = [Column(290), Column(290), Column(290), Column(290)];
    readonly Button[] tabs = new Button[4];
    readonly SensorDiagram diagram = new();
    readonly Label[] metrics = new Label[12];
    readonly Label connection = new(), sensorState = new();
    readonly FlowLayoutPanel sensorRows = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
    readonly Label[] decisions = new Label[13];
    readonly Label state = new(), clock = new(), status = new(), latest = new(), place = new(), readings = new(), info = new();
    readonly TrackBar slider = new() { AutoSize = false, Width = 178, Height = 25, TickStyle = TickStyle.None };
    readonly List<string> log = [];
    readonly System.Windows.Forms.Timer timer = new() { Interval = 15 };
    readonly Stopwatch watch = new();
    readonly Func<Scenario, ISource> factory;
    readonly Button play, step;
    readonly ComboBox speeds;
    readonly CheckBox vertical, follow;
    readonly Button scenario;
    readonly ToolTip tips = new();
    readonly Label positionTitle = Title("Позиция авто"), parkingTitle = Title("Найденные места", 248);
    readonly FlowLayoutPanel results = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
    readonly string[] presets = DemoScenarios.Names;
    bool edited;
    SpotTarget? tracked;
    readonly double[] rates = [.25, .5, 1, 2, 5, 10];
    ISource source = null!;
    bool updating, running;
    int selectedPage;
    long lastPanelRefresh;
    long lastDecisionRefresh;
    TimeSpan elapsed, carry;
    double rate = 1;
    int index = 1;
    Scenario current => canvas.Scene;
    static FlowLayoutPanel Column(int w) => new()
    {
        Width = w,
        AutoScroll = true,
        WrapContents = false,
        FlowDirection = FlowDirection.TopDown,
        BackColor = Color.White,
        Padding = new(10, 4, 0, 20)
    };
    static Label Title(string text, int w = 178) => new()
    {
        Text = text,
        Width = w,
        Height = 31,
        ForeColor = Theme.Ink,
        TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Segoe UI Semibold", 10),
        Margin = new(0, 6, 0, 1)
    };
    static void Copy(Label label, int width)
    {
        label.AutoSize = true;
        label.MaximumSize = new(width, 0);
        label.ForeColor = Theme.Muted; label.Margin = new(0, 2, 0, 7); label.UseMnemonic = false;
    }
    static CheckBox Toggle(string title, bool initial, Action<bool> apply)
    {
        var c = new CheckBox { Text = title, Checked = initial, AutoSize = true, Margin = new(3, 5, 1, 5), Cursor = Cursors.Hand };
        c.CheckedChanged += (_, _) => apply(c.Checked);
        return c;
    }
    public MainForm(Func<Scenario, ISource>? create = null)
    {
        factory = create ?? (s => new ExpertSource(s));
        Text = "Параллельная парковка";
        AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new(96, 96);
        BackColor = Theme.Paper; ForeColor = Theme.Ink;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new(1020, 610);
        ClientSize = new(1390, 860);
        WindowState = FormWindowState.Maximized;
        var brand = Title("Парковка", 145);
        brand.Padding = new Padding(38, 0, 0, 0);
        brand.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            int side = brand.Height - 2;
            using var badge = Theme.Round(2, 1, side, side, side * .26f);
            using var fill = new SolidBrush(Theme.Blue);
            g.FillPath(fill, badge);
            Theme.ParkingMark(g, new RectangleF(2, 1, side, side), .54f);
        };
        brand.ForeColor = Theme.Blue;
        brand.Font = new Font("Segoe UI Semibold", 12);
        brand.Margin = new(5, 5, 4, 0);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 59, BackColor = Color.White, Padding = new(10, 9, 0, 0), WrapContents = false, AutoScroll = false };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 51, BackColor = Color.White, Padding = new(10, 5, 0, 0), WrapContents = false, AutoScroll = true };
        Theme.CenterColumn(left, 184);
        left.Dock = DockStyle.Left; right.Dock = DockStyle.Right;
        Controls.AddRange([canvas, left, right, bottom, bar]);
        play = Theme.Button("▶  Старт", 118, () => Run(!running), true);
        step = Theme.Button("Шаг", 102, () => { Run(false); Advance(TimeSpan.FromSeconds(current.Road.Traffic.IntervalSeconds)); Run(false); });
        speeds = Theme.Select(["0,25×", "0,5×", "1×", "2×", "5×", "10×"], 2);
        speeds.Width = 73; speeds.Margin = new(3, 10, 3, 2);
        speeds.SelectedIndexChanged += (_, _) => rate = rates[speeds.SelectedIndex];
        scenario = Theme.Button("Сценарий", 210);
        var menu = new ContextMenuStrip();
        var choices = new List<ToolStripMenuItem>();
        for (int i = 0; i < presets.Length; i++)
        {
            int id = i;
            if (i is 3 or 5) menu.Items.Add(new ToolStripSeparator());
            var item = new ToolStripMenuItem(presets[i], null, (_, _) => Preset(id));
            menu.Items.Add(item);
            choices.Add(item);
        }
        menu.Opening += (_, _) =>
        {
            for (int j = 0; j < choices.Count; j++) choices[j].Checked = j == index;
        };
        scenario.Click += (_, _) => menu.Show(scenario, 0, scenario.Height);
        Disposed += (_, _) => menu.Dispose();
        state.Margin = new Padding(3); state.Size = new(85, 35); state.TextAlign = ContentAlignment.MiddleCenter;
        bar.Resize += (_, _) => brand.Visible = bar.Width > 1140 * DeviceDpi / 96;
        var settings = Theme.Button("Настройки", 104, () => left.Visible = !left.Visible);
        var details = Theme.Button("Сводка", 84, () => right.Visible = !right.Visible);
        var restart = Theme.Button("Сначала", 87, () => LoadScene(current, index));
        tips.SetToolTip(settings, "Скрыть или показать настройки слева");
        tips.SetToolTip(details, "Скрыть или показать результаты справа");
        tips.SetToolTip(step, "Пауза и один шаг окружения");
        tips.SetToolTip(speeds, "Скорость модельного времени");
        tips.SetToolTip(scenario, "Выбрать готовый сценарий");
        scenario.AccessibleName = "Выбрать сценарий";
        tips.SetToolTip(restart, "Вернуться к началу с той же картой");
        bar.Controls.AddRange([brand, settings, scenario, play, step, restart, speeds, state, details]);
        foreach (var label in new[] { clock, status, latest })
        {
            label.Margin = new Padding(3); label.Height = 35; label.TextAlign = ContentAlignment.MiddleLeft; label.AutoEllipsis = true;
        }
        clock.Margin = new Padding(4, 3, 3, 3);
        clock.Width = 95; status.Width = 405; latest.Width = 315; latest.ForeColor = Theme.Muted;
        bottom.Controls.AddRange([clock, status, Theme.Button("Журнал", 95, Journal), latest]);
        Copy(info, 184);
        vertical = Toggle("Повернуть карту", false, v => { canvas.Vertical = v; canvas.Full(); UpdatePanels(); });
        follow = Toggle("Следовать за авто", false, v => { canvas.Follow = v; if (v) canvas.FocusCar(); });
        slider.ValueChanged += (_, _) =>
        {
            if (updating || source is not Preview p) return;
            p.Position = slider.Value / 10d;
            canvas.ShowFrame(p.Sample(TimeSpan.Zero)); UpdatePanels();
        };
        var camera = new FlowLayoutPanel { Width = 184, Height = 41, Margin = Padding.Empty };
        camera.Controls.AddRange([Theme.Button("Вся карта", 86, canvas.Full), Theme.Button("К авто", 86, canvas.FocusCar)]);
        var files = new FlowLayoutPanel { Width = 184, Height = 41, Margin = Padding.Empty };
        files.Controls.AddRange([Theme.Button("Открыть", 86, Open), Theme.Button("Сохранить", 86, Save)]);
        tips.SetToolTip(files.Controls[1], "Сохранить начальную расстановку в JSON");
        left.Controls.AddRange([Title("Карта"),info,Theme.Button("Новая расстановка",178,NewRoad),
            Theme.Button("Параметры улицы",178,EnvironmentSettings),Theme.Button("Мой автомобиль",178,VehicleSettingsDialog),
            Theme.Button("Редактор карты",178,Edit),files,positionTitle,slider,Title("Камера"),camera,vertical,follow,
            Theme.Button("Слои карты",178,Layers)]);
        tips.SetToolTip(slider, "Перемещает автомобиль для проверки обзора. Стартовая позиция не меняется.");
        var help = new Label(); Copy(help, 184);
        help.Text = "Колесо меняет масштаб.\nПеретащите карту мышью, чтобы сдвинуть её.";
        left.Controls.Add(help);
        foreach (var (color, label) in new[] { (0x157452, "Въезд открыт"), (0x99520d, "Мало места или помеха"), (0xb22a2a, "Въезд перекрыт") })
            left.Controls.Add(new Label { AutoSize = true, Text = "●   " + label, ForeColor = Theme.C(color), Margin = new(0, 3, 0, 2) });
        foreach (var l in new[] { place, readings }) Copy(l, 252);
        BuildInspector();
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                tracked = canvas.Tracked = null;
                ShowPlaces(canvas.Data);
                canvas.Invalidate();
            }
        };
        LoadScene(DemoScenarios.Create(index), index);
        timer.Tick += (_, _) => TickUi();
        timer.Start();
    }
    void BuildInspector()
    {
        var strip = new FlowLayoutPanel { Height = 45, Dock = DockStyle.Top, Padding = new(8, 4, 0, 0), WrapContents = false };
        string[] labels = ["Места", "Авто", "Датчики", "Решения"];
        int[] widths = [59, 51, 70, 78];
        for (int i = 0; i < pages.Length; i++)
        {
            int id = i;
            var tab = Theme.Button(labels[i], widths[i], () => SelectPage(id));
            tab.Margin = new Padding(2, 1, 2, 1);
            tabs[i] = tab;
            strip.Controls.Add(tab);
            Theme.CenterColumn(pages[i], 252);
            pages[i].Dock = DockStyle.Fill;
            right.Controls.Add(pages[i]);
        }
        dash.Dock = DockStyle.Top;
        right.Controls.Add(strip);
        right.Controls.Add(dash);
        pages[0].Controls.AddRange([parkingTitle, place, results]);
        pages[1].Controls.Add(Title("Телеметрия", 250));
        string[] names = ["Скорость", "Направление", "Ускорение", "Путь", "Центр X", "Центр Y", "Ориентация", "Поворот колёс", "Машин в движении", "Найдено мест", "Датчиков", "До препятствия"];
        for (int i = 0; i < metrics.Length; i++)
        {
            var row = new Panel { Size = new(250, 28), Margin = new Padding(2, 0, 0, 0) };
            var caption = new Label { Text = names[i], Dock = DockStyle.Left, Width = 125, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted };
            metrics[i] = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true, AccessibleName = names[i] };
            row.Controls.AddRange([metrics[i], caption]);
            pages[1].Controls.Add(row);
        }
        Copy(connection, 250); Copy(sensorState, 250);
        pages[2].Controls.AddRange([Title("Датчики",250),diagram,sensorState,Title("Показания",250),readings,sensorRows,
            Theme.Button("Настроить слои",246,Layers)]);
        pages[3].Controls.AddRange([Title("Экспертная система",250),connection,
            Theme.Button("Журнал решений",246,Journal),Theme.Button("Цепочка вывода",246,Inference)]);
        for (int i = 0; i < decisions.Length; i++)
        {
            pages[3].Controls.Add(Title(Summaries.Fields[i], 250));
            decisions[i] = new Label();
            Copy(decisions[i], 250);
            pages[3].Controls.Add(decisions[i]);
        }
        SelectPage(0);
    }
    void SelectPage(int selected)
    {
        selectedPage = selected;
        for (int i = 0; i < pages.Length; i++)
        {
            bool active = i == selected;
            pages[i].Visible = active;
            tabs[i].BackColor = active ? Theme.Blue : Theme.Paper;
            tabs[i].ForeColor = active ? Color.White : Theme.Ink;
        }
        lastDecisionRefresh = 0;
        if (canvas.Data != null && source != null) UpdatePanels();
    }
    void UpdateInspector(Frame f)
    {
        string Value(double? v, string unit) => v.HasValue ? $"{v:F2} {unit}" : "—";
        var car = f.Driver;
        double x = canvas.Vertical ? car.Y : car.X;
        double y = canvas.Vertical ? current.Road.Length - car.X : car.Y;
        string[] values = [Value(f.Speed * 3.6,"км/ч"),f.Direction??"—",Value(f.Acceleration,"м/с²"),Value(f.Distance,"м"),
            Value(x,"м"),Value(y,"м"),$"{((car.Angle-(canvas.Vertical?90:0))%360+360)%360:F1}°",
            f.Steering.HasValue ? $"{car.Wheels:F1}°" : "—",f.Moving?.ToString()??"—",f.Report.Candidates.Length.ToString(),
            f.Sensors.Length==0?"—":f.Sensors.Length.ToString(),Value(f.Closest,"м")];
        if (selectedPage == 1)
            for (int i = 0; i < metrics.Length; i++)
                if (metrics[i].Text != values[i]) metrics[i].Text = values[i];
        if (selectedPage == 2)
        {
        diagram.Data = f; diagram.Invalidate();
        sensorState.Text = $"Дальность обзора   {current.Start.SensorRange:F1} м\nДо препятствия   {values[^1]}";
        readings.Text = f.Sensors.Length == 0 ? "Нет данных отдельных датчиков" : "";
        readings.Visible = f.Sensors.Length == 0;
        sensorRows.SuspendLayout();
        while (sensorRows.Controls.Count > f.Sensors.Length) sensorRows.Controls[^1].Dispose();
        for (int i = 0; i < f.Sensors.Length; i++)
        {
            if (i == sensorRows.Controls.Count)
            {
                var row = new Panel { Size = LogicalToDeviceUnits(new Size(246, 46)), Margin = new Padding(3), BackColor = Theme.Paper };
                row.Controls.AddRange([new Label{TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,Bounds=new Rectangle(LogicalToDeviceUnits(8),0,LogicalToDeviceUnits(151),LogicalToDeviceUnits(24))},
                    new Label{TextAlign=ContentAlignment.MiddleRight,Bounds=new Rectangle(LogicalToDeviceUnits(158),0,LogicalToDeviceUnits(80),LogicalToDeviceUnits(24))},
                    new Label{Bounds=new Rectangle(LogicalToDeviceUnits(8),LogicalToDeviceUnits(24),LogicalToDeviceUnits(230),LogicalToDeviceUnits(21))}]);
                sensorRows.Controls.Add(row);
            }
            var fields = sensorRows.Controls[i].Controls;
            var sensor = f.Sensors[i];
            fields[0].Text = sensor.Id;
            fields[1].Text = Value(sensor.Metres, "м");
            (fields[2].Text, fields[2].ForeColor) = sensor.State switch
            {
                Reading.Safe => ("Свободно", Color.SeaGreen),
                Reading.Near => ("Близко", Color.DarkGoldenrod),
                Reading.Danger => ("Опасно", Color.Firebrick),
                _ => ("Нет препятствия", Theme.Muted)
            };
        }
        sensorRows.ResumeLayout(true);
        }
        if (selectedPage != 3 || running && Environment.TickCount64 - lastDecisionRefresh < 650) return;
        lastDecisionRefresh = Environment.TickCount64;
        pages[3].SuspendLayout();
        try
        {
        connection.Text = f.Expert == null ? "Экспертная система не подключена" : "Подключена";
        connection.ForeColor = f.Expert == null ? Theme.Muted : Color.SeaGreen;
        if (f.Expert != null && source is ExpertSource) connection.Text = "Подключена   ·   прямое нечёткое рассуждение";
        var data = Summaries.Values(f.Expert);
        for (int i = 0; i < decisions.Length; i++)
        {
            string value = data[i];
            // Полное объяснение доступно в отдельном окне «Цепочка вывода».
            if (value.Length > 420) value = value[..420] + "…";
            if (decisions[i].Text != value) decisions[i].Text = value;
        }
        }
        finally { pages[3].ResumeLayout(true); }
    }
    void Layer(string name, bool enabled)
    {
        if (enabled) canvas.Hidden.Remove(name); else canvas.Hidden.Add(name);
        canvas.Invalidate();
    }
    void Layers()
    {
        using var form = new Form { Text = "Слои и датчики", MinimumSize = new(330, 330), ClientSize = new(370, 640), Padding = new Padding(8, 4, 8, 10), BackColor = Color.White, StartPosition = FormStartPosition.CenterParent };
        var list = Column(370); list.Dock = DockStyle.Fill; form.Controls.Add(list);
        void Group(string title, params string[] names)
        {
            list.Controls.Add(Title(title, 300));
            foreach (string name in names) list.Controls.Add(Toggle(name, canvas.On(name), v => Layer(name, v)));
        }
        Group("Карта", "Парковочные места", "Мини-карта", "Декор", "Тени");
        Group("Автомобили", "Подписи авто", "Габариты", "Координаты");
        Group("Обзор", "Сенсоры", "Секторы");

        {
            Group("Датчики", "Лучи", "Расстояния", "Точки обнаружения");
            foreach (var sensor in canvas.Data.Sensors)
            {
                var id = "sensor/" + sensor.Id;
                list.Controls.Add(Toggle(sensor.Id, canvas.On(id), v => Layer(id, v)));
            }
        }
        Group("Манёвр", "Геометрия", "Траектории", "План", "Пройденный путь", "Стрелки", "Область кузова", "Конечная позиция", "Опасные участки", "Точки манёвра");
        var note = new Label(); Copy(note, 315);
        note.Text = "Слои появятся на карте, когда модули передадут данные.";
        list.Controls.Add(note);
        var done = Theme.Button("Готово", 178, () => form.Close(), true);
        done.Dock = DockStyle.Bottom; form.Controls.Add(done); form.AcceptButton = done; form.CancelButton = done;
        form.ShowDialog(this);
    }
    bool CanSimulate()
    {
        if (canvas.Data?.Completed == true) return false;
        if (source is ExpertSource) return true;
        return source is not Preview p || p.CanAdvance && current.Road.Traffic.Dynamic;
    }
    void Run(bool on)
    {
        if (canvas.Data?.Completed == true)
        {
            running = false; carry = TimeSpan.Zero; watch.Restart();
            play.Text = "Завершено";
            state.Text = canvas.Data.Expert?.Goal == "Подходящих мест нет" ? "Мест нет" : "Готово";
            state.ForeColor = Color.SeaGreen;
            return;
        }
        running = on; watch.Restart();
        if (!on && canvas.Data != null) dash.UpdateData(canvas.Data, current);
        play.Text = on ? "Ⅱ  Пауза" : elapsed == TimeSpan.Zero ? "▶  Старт" : "▶  Продолжить";
        state.Text = !CanSimulate() ? "Просмотр" : on ? "В работе" : elapsed == TimeSpan.Zero ? "Готово" : "Пауза";
        state.ForeColor = on ? Color.SeaGreen : Theme.Blue;
    }
    void TickUi()
    {
        if (running)
        {
            carry += watch.Elapsed * rate; watch.Restart();
            var quantum = TimeSpan.FromMilliseconds(50);
            // Один кадр на проход таймера. Физика внутри Sample по-прежнему
            // выполняет каждый шаг в 50 мс, даже при ускорении.
            if (carry > TimeSpan.FromMilliseconds(500)) carry = TimeSpan.FromMilliseconds(500);
            int steps = Math.Min(5, (int)(carry.Ticks / quantum.Ticks));
            if (steps > 0)
            {
                var batch = TimeSpan.FromTicks(steps * quantum.Ticks);
                carry -= batch;
                Advance(batch);
            }
        }
        canvas.Animate();
        if (running) dash.UpdateData(canvas.InstrumentFrame(), current);
        if (follow.Checked != canvas.Follow) follow.Checked = canvas.Follow;
    }
    void Advance(TimeSpan dt)
    {
        if (canvas.Data.Completed) return;
        var old = canvas.Data;
        Frame f;
        try { f = source.Sample(dt); }
        catch (Exception ex)
        {
            Run(false); carry = TimeSpan.Zero;
            Log("Ошибка модуля · " + ex.Message);
            return;
        }
        elapsed += f.AdvancedTime ?? dt; canvas.Seconds = elapsed.TotalSeconds;
        if (f.Event != null) Log(f.Event);
        if (f.Report.Candidates.Any(c => c.AccessChanged)) Log("Изменился доступ во второй ряд");
        bool expertChanged = false;
        if (f.Expert != null && Summaries.Brief(f.Expert) != Summaries.Brief(old.Expert))
        {
            expertChanged = true;
            Log(Summaries.Brief(f.Expert));
        }
        if (source is Preview && !old.Others.SequenceEqual(f.Others))
        {
            var ids = f.Others.Select(x => x.Id).ToHashSet();
            int removed = old.Others.Count(b => !ids.Contains(b.Id));
            int added = ids.Count - old.Others.Length + removed;
            if (added != 0 || removed != 0)
                Log($"Въезд +{added}   ·   выезд −{removed}   ·   всего {ids.Count}");
        }
        if (f.Completed || source is not Preview || expertChanged || !old.Others.SequenceEqual(f.Others) || old.Driver != f.Driver)
        {
            canvas.ShowFrame(f, running && !f.Completed ? dt.TotalMilliseconds / rate : 0);
            if (f.Completed) Run(false);
            if (!running || f.Completed || Environment.TickCount64 - lastPanelRefresh >= 200)
                UpdatePanels();
        }
        else
        {
            clock.Text = elapsed.ToString(@"hh\:mm\:ss\.f");
            if (tracked != null && selectedPage == 0 && Environment.TickCount64 - lastPanelRefresh >= 200)
                UpdatePanels();
        }
    }
    RowCandidate[] displayed = [];
    void ShowPlaces(Frame f)
    {
        var list = f.Report.Candidates;
        parkingTitle.Text = $"Подходят по размеру   ·   {list.Length}";
        place.Text = list.Length == 0 ? "В зоне обзора нет подходящих мест. Попробуйте сдвинуть автомобиль." : "Нажмите на карточку для выбора места.";
        if (tracked != null && source is Preview p)
        {
            var check = p.CheckSpot(tracked);
            var occupancy = check.Occupancy switch
            {
                SpotOccupancy.Free => "свободно",
                SpotOccupancy.Occupied => "занято",
                SpotOccupancy.PartiallyOccupied => "частично занято",
                _ => "нет полного обзора"
            };
            var access = check.Access.Status switch
            {
                AccessStatus.Open => "открыт",
                AccessStatus.Partial => "частичный",
                AccessStatus.Blocked => "перекрыт",
                _ => "неизвестен"
            };
            place.Text = $"Цель · ряд {tracked.Row} · {occupancy}\nДоступ {access} · проём {check.Access.LongestOpening:F2} м\nEsc — снять выбор";
        }
        if (displayed.SequenceEqual(list)) return;
        displayed = list;
        results.SuspendLayout();
        while (results.Controls.Count > list.Length) results.Controls[^1].Dispose();
        while (results.Controls.Count < list.Length)
        {
            var card = Theme.Button("", LogicalToDeviceUnits(246));
            card.Height = LogicalToDeviceUnits(110);
            card.Click += (_, _) =>
            {
                var c = (RowCandidate)card.Tag!;
                tracked = canvas.Tracked = SpotTarget.From(c);
                Layer("Парковочные места", true);
                canvas.FocusGap(c.Candidate.Gap);
                ShowPlaces(canvas.Data);
            };
            ((Theme.SoftButton)card).DrawContent = g =>
            {
                var c = (RowCandidate)card.Tag!;
                g.ScaleTransform(card.Width / 246f, card.Height / 110f);
                using var heading = new Font("Segoe UI Semibold", 14, GraphicsUnit.Pixel);
                using var normal = new Font("Segoe UI", 13, GraphicsUnit.Pixel);
                using var ink = new SolidBrush(Theme.Ink);
                using var muted = new SolidBrush(Theme.Muted);
                var (label, color) = c.TrajectoryBlocked ? ("Нет безопасной траектории", 0x99520d) : c.Access.Status switch
                {
                    AccessStatus.Open => ("Проезд открыт", 0x157452),
                    AccessStatus.Partial => ("Частично перекрыт", 0x99520d),
                    AccessStatus.Blocked => ("Въезд перекрыт", 0xb22a2a),
                    _ => ("Проезд не обследован", 0x607187)
                };
                using var accent = new SolidBrush(Theme.C(color));
                using var alignRight = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
                void Pair(string key, string value, int y, Font face, Brush brush)
                {
                    g.DrawString(key, face, brush, 10, y);
                    g.DrawString(value, face, brush, new PointF(236, y), alignRight);
                }
                var gap = c.Candidate.Gap;
                Pair($"Ряд {c.Row}", $"{gap.Width:F2} × {gap.Height:F2} м", 9, heading, ink);
                g.DrawString(label + (c.AccessChanged ? " *" : ""), normal, accent, 10, 31);
                Pair("До центра", $"{c.Candidate.DistanceAlongLane:F1} м", 51, normal, muted);
                Pair("Ширина проёма", $"{c.Access.LongestOpening:F2} м", 69, normal, muted);
                Pair("Оценка", $"{c.Candidate.Score:F1}", 87, normal, muted);
            };
            results.Controls.Add(card);
        }
        for (int i = 0; i < list.Length; i++)
        {
            var c = list[i]; var card = results.Controls[i];
            card.Tag = c;
            card.AccessibleName = $"Ряд {c.Row}    ·    {c.Candidate.Gap.Width:F2} × {c.Candidate.Gap.Height:F2} м";
            tips.SetToolTip(card, Canvas.Access(c) + " · Показать на карте");
            card.Invalidate();
        }
        results.ResumeLayout(true);
    }
    void UpdatePanels()
    {
        lastPanelRefresh = Environment.TickCount64;
        var f = canvas.Data;
        if (!running) dash.UpdateData(f, current);
        UpdateInspector(f);
        clock.Text = elapsed.ToString(@"hh\:mm\:ss\.f");
        bool preview = source is Preview;
        bool expert = source is ExpertSource;
        bool active = CanSimulate();
        string mode = expert ? $"{source.Status}   ·   {f.Phase}" : preview
            ? (active ? $"Интервал событий {current.Road.Traffic.IntervalSeconds} с · без физики" : "Статичная карта · перемещайте авто ползунком")
            : $"{source.Status}   ·   {f.Phase}";
        status.Text = mode;
        play.Enabled = step.Enabled = speeds.Enabled = active;
        if (f.Completed)
        {
            state.Text = f.Expert?.Goal == "Подходящих мест нет" ? "Мест нет" : "Готово";
            play.Text = "Завершено";
            state.ForeColor = Color.SeaGreen;
        }
        else if (!active) state.Text = "Просмотр"; else if (!running)
        {
            state.Text = elapsed == TimeSpan.Zero ? "Готово" : "Пауза";
            play.Text = elapsed == TimeSpan.Zero ? "▶  Старт" : "▶  Продолжить";
        }
        scenario.Text = presets[index] + "   ▾";
        positionTitle.Text = $"Позиция авто   {f.Driver.X:F1} м";
        slider.Enabled = preview;
        if (selectedPage == 0) ShowPlaces(f);
        info.Text = $"{current.Road.Length} м   ·   {(current.Road.Rows == 1 ? "Один ряд" : "Два ряда")}";
    }
    void Log(string msg)
    {
        latest.Text = msg.Split('\n')[0];
        log.Insert(0, $"{elapsed:hh\\:mm\\:ss\\.ff}    {msg}");
        if (log.Count > 500) log.RemoveAt(log.Count - 1);
    }
    void Journal()
    {
        using var form = new Form { Text = "Журнал событий и решений", MinimumSize = new(365, 255), ClientSize = new(635, 480), Padding = new Padding(18, 16, 18, 16), BackColor = Color.White, StartPosition = FormStartPosition.CenterParent };
        var box = new RichTextBox { Dock = DockStyle.Fill, ForeColor = Theme.Ink, ReadOnly = true, BackColor = Color.White, BorderStyle = BorderStyle.None, Text = string.Join("\n\n", log), DetectUrls = false };
        form.Controls.Add(box); form.ShowDialog(this);
    }
    void Inference()
    {
        Run(false);
        var d = canvas.Data.Expert;
        var text = new StringBuilder();
        if (d == null) text.AppendLine("Экспертная система не подключена.");
        else
        {
            void Section(string title, string? body)
            {
                if (string.IsNullOrWhiteSpace(body)) return;
                text.AppendLine("=== " + title + " ===");
                text.AppendLine(body);
                text.AppendLine();
            }
            var target = d.Target is Area a ? $"\nМесто: X {a.X:F2}, Y {a.Y:F2}, {a.Width:F2} × {a.Height:F2} м" : "";
            Section("ЦЕЛЬ И ВЫБОР", $"{d.Goal}\nПричина: {d.Reason}{target}");
            Section("ОЦЕНКА КАНДИДАТОВ", d.Candidates is { Length: > 0 } candidates ? string.Join("\n", candidates) : null);
            Section("ФАКТЫ РАБОЧЕЙ ПАМЯТИ", d.Facts is { Length: > 0 } facts ? string.Join("\n", facts) : null);
            Section("СРАБОТАВШИЕ И ОТКЛОНЁННЫЕ ПРАВИЛА", d.Rules is { Length: > 0 } rules ? string.Join("\n", rules) : null);
            Section("СТЕПЕНИ ПРИНАДЛЕЖНОСТИ", d.Membership is { Count: > 0 } membership
                ? string.Join("\n", membership.Select(p => $"{p.Key,-30} {p.Value:F3}")) : null);
            Section("ЛОГИЧЕСКИЙ ВЫВОД", d.Inference);
            Section("ПОСЛЕДОВАТЕЛЬНОСТЬ МАНЁВРОВ", d.Manoeuvre);
            Section("УПРАВЛЯЮЩАЯ КОМАНДА", d.Commands);
            Section("ОСТАНОВКА / ПЕРЕПЛАНИРОВАНИЕ / СМЕНА ЦЕЛИ",
                $"Остановка: {d.Stop}\nПерепланирование: {d.Replan}\nСмена цели: {d.Change}");
            Section("ИТОГ", d.Result);
        }
        using var form = new Form
        {
            Text = "Цепочка вывода экспертной системы",
            MinimumSize = new(520, 400),
            ClientSize = new(840, 700),
            Padding = new Padding(12, 10, 12, 8),
            BackColor = Color.White,
            StartPosition = FormStartPosition.CenterParent
        };
        var box = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BackColor = Color.White,
            ForeColor = Theme.Ink,
            BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 9.5f),
            Text = text.ToString(),
            WordWrap = false,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.ForcedBoth
        };
        var close = Theme.Button("Закрыть", 120, form.Close, true);
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 6, 0, 0) };
        bottom.Controls.Add(close);
        form.Controls.Add(box);
        form.Controls.Add(bottom);
        form.AcceptButton = form.CancelButton = close;
        form.ShowDialog(this);
    }
    void LoadScene(Scenario s, int id, bool keepTarget = false)
    {
        try
        {
            if (s.Objects == null) s = s.InTravelLane();
            var next = factory(s);
            var f = next.Sample(TimeSpan.Zero);
            if (!ReferenceEquals(s, current)) edited = false;
            source = next; canvas.Scene = s; canvas.Seconds = 0;
            if (!keepTarget) tracked = canvas.Tracked = null;
            vertical.Checked = s.Vertical;
            elapsed = carry = TimeSpan.Zero; Run(false);
            index = id;
            canvas.ShowFrame(f); canvas.Full();
            SetSlider(s, f);
            step.Text = $"Шаг +{s.Road.Traffic.IntervalSeconds} с";
            log.Clear(); Log($"Карта загружена · {f.Others.Length} объектов" + (s.Objects == null ? $" · seed {s.Road.Seed}" : ""));
            UpdatePanels();
            if (f.Expert != null) Log(Summaries.Brief(f.Expert));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Сценарий"); }
    }
    void SetSlider(Scenario s, Frame f)
    {
        updating = true;
        slider.Enabled = source is Preview;
        slider.Minimum = (int)Math.Ceiling(s.Driver.Box.Width * 5);
        slider.Maximum = (int)Math.Floor(s.Road.Length * 10 - s.Driver.Box.Width * 5);
        slider.Value = Math.Clamp((int)Math.Round(f.Driver.X * 10), slider.Minimum, slider.Maximum);
        updating = false;
    }
    bool CanReplace() => !edited || MessageBox.Show(this, "Заменить карту? Несохранённые изменения пропадут.", "Смена сценария", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    Scenario RandomScene()
    {
        // У встроенных карт машины заданы вручную, а генератор выключен.
        // После настройки улицы используем именно введённые параметры, включая 0%.
        var sourceScene = current;
        if (index < DemoScenarios.RandomIndex && current.Objects != null)
            sourceScene = current with { Road = current.Road with { Traffic = Scenario.Default.Road.Traffic } };
        return sourceScene.Reshuffle() with { Vertical = canvas.Vertical };
    }
    void NewRoad()
    {
        if (!CanReplace()) return;
        LoadScene(RandomScene(), DemoScenarios.RandomIndex);
    }
    void Preset(int i)
    {
        if (!CanReplace()) return;
        var s = i == DemoScenarios.RandomIndex
            ? RandomScene()
            : DemoScenarios.Create(i);
        if (i == DemoScenarios.CustomIndex)
        {
            Run(false);
            using var editor = new Editor(s, factory(s).Sample(TimeSpan.Zero));
            if (editor.ShowDialog(this) != DialogResult.OK) return;
            LoadScene(editor.Result with { Script = ScenarioEvent.None }, i);
            edited = true;
            return;
        }
        LoadScene(s, i);
    }
    void EnvironmentSettings()
    {
        Run(false);
        using var form = new EnvironmentDialog(current.Road);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        var next = form.Result;
        if (next == current.Road) return;

        if (source is Preview p && p.CanAdvance && next == (current.Road with { Traffic = next.Traffic }) &&
            next.Traffic.InitialOccupancy == current.Road.Traffic.InitialOccupancy &&
            next.Traffic.VehicleModel == current.Road.Traffic.VehicleModel)
        {
            edited = true; p.Configure(next.Traffic); canvas.Scene = current with { Road = next };
            step.Text = $"Шаг +{next.Traffic.IntervalSeconds} с"; index = DemoScenarios.CustomIndex; UpdatePanels(); Log("Параметры движения обновлены"); return;
        }
        if (current.Objects != null && MessageBox.Show(this, "Заменить ручную карту сгенерированной?", "Окружение", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        if (current.Objects == null && !CanReplace()) return;
        var updated = (current with
        {
            Vertical = canvas.Vertical, Road = next, Objects = null, Script = ScenarioEvent.None
        }).FitVehicle().InTravelLane(recenter: next.Width != current.Road.Width);
        LoadScene(updated, DemoScenarios.CustomIndex);
        if (current == updated)
        {
            edited = true;
            if (updated.Road != next)
                Log($"Под габариты автомобиля · дорога {updated.Road.Width:F1} м · ряд {updated.Road.LaneWidth:F1} м");
        }
    }
    void VehicleSettingsDialog()
    {
        Run(false);
        var layout = new RoadLayout(current.Road.Length, canvas.Vertical);
        using var dialog = new VehicleDialog(current.Model, Theme.C(current.Tint),
            canvas.Vertical ? current.Start.Rotate(layout with { Vertical = false }) : current.Start, layout, current.Road.Width);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var next = current with
        {
            Model = dialog.Model,
            Tint = dialog.PaintColor.ToArgb(),
            Start = canvas.Vertical ? dialog.Result.Rotate(layout) : dialog.Result
        };
        next = (next with { Vertical = canvas.Vertical }).FitVehicle().InTravelLane(recenter: next.Start.Direction != current.Start.Direction);
        if (next == current) return;
        if (next.Road != current.Road)
        {
            LoadScene(next, index);
            if (current == next)
            {
                edited = true;
                Log($"Под габариты автомобиля · дорога {next.Road.Width:F1} м · ряд {next.Road.LaneWidth:F1} м");
            }
            return;
        }
        if (source is Preview preview)
        {
            try
            {
                preview.UpdateVehicle(next);
                canvas.Scene = next;
                canvas.ShowFrame(preview.Sample(TimeSpan.Zero));
                SetSlider(next, canvas.Data);
                UpdatePanels();
                edited = true; Log("Настройки автомобиля обновлены");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Проверка автомобиля"); }
        }
        else LoadScene(next, DemoScenarios.CustomIndex);
    }
    void Edit()
    {
        Run(false);
        using var editor = new Editor(current, canvas.Data);
        if (editor.ShowDialog(this) == DialogResult.OK && editor.Result != current)
        {
            var next = editor.Result with { Vertical = canvas.Vertical, Script = ScenarioEvent.None };
            LoadScene(next, DemoScenarios.CustomIndex, keepTarget: true);
            if (current == next) edited = true;
        }
    }
    void Save()
    {
        using var file = new SaveFileDialog { Filter = "Сценарий JSON|*.json", FileName = "parking.json" };
        if (file.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllText(file.FileName, JsonSerializer.Serialize(current with { Vertical = canvas.Vertical }, new JsonSerializerOptions { WriteIndented = true })); edited = false; Log("Сценарий сохранён"); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }
    void Open()
    {
        using var file = new OpenFileDialog { Filter = "Сценарий JSON|*.json" };
        if (file.ShowDialog(this) != DialogResult.OK) return;
        if (!CanReplace()) return;
        try
        {
            var json = File.ReadAllText(file.FileName);
            using var document = JsonDocument.Parse(json);
            var loaded = document.RootElement.TryGetProperty("Vehicle", out _)
                ? Scenario.FromLogic(Parking.Logic.World.Scenario.Load(file.FileName))
                : JsonSerializer.Deserialize<Scenario>(json) ?? throw new InvalidDataException("Пустой сценарий");
            LoadScene(loaded, DemoScenarios.CustomIndex);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (edited && e.CloseReason == CloseReason.UserClosing &&
            MessageBox.Show(this, "Закрыть без сохранения изменений карты?", "Выход", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) e.Cancel = true;
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing) { if (disposing) { timer.Dispose(); tips.Dispose(); } base.Dispose(disposing); }
}
