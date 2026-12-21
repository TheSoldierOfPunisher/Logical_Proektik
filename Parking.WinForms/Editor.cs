namespace Parking.WinForms;

internal sealed class Editor : Form
{
    readonly Canvas map = new();
    readonly System.Windows.Forms.Timer animation = new() { Interval = 15 };
    protected override void Dispose(bool disposing)
    {
        if (disposing) animation.Dispose();
        base.Dispose(disposing);
    }
    readonly List<Body> items;
    readonly Body[] original;
    readonly RoadOptions initialRoad;
    readonly Label roadInfo = new() { Width = 191, Height = 42, ForeColor = Theme.Muted };
    readonly ComboBox type = Theme.Select(Fleet.Names, 3);
    readonly NumericUpDown length = Field(15), width = Field(6), x = Field(200), y = Field(26);
    readonly Label title = new() { Width = 196, Height = 28, Margin = new(0, 8, 0, 2), Font = new Font("Segoe UI Semibold", 9), TextAlign = ContentAlignment.MiddleLeft };
    readonly Button rotate = Theme.Button("Повернуть на 90°", 191);
    readonly Button paint = Theme.Button("Цвет кузова", 191);
    readonly Button remove = Theme.Button("Удалить", 191);
    PointF grab;
    bool binding;
    int selected = -1;
    public Scenario Result { get; private set; }
    static NumericUpDown Field(int max) => new() { Maximum = max, DecimalPlaces = 2, Increment = .1m, Width = 95 };

    public Editor(Scenario input, Frame frame)
    {
        Result = input;
        initialRoad = input.Road;
        animation.Tick += (_, _) => map.Animate(); animation.Start();
        Text = "Редактор карты";
        WindowState = FormWindowState.Maximized;
        MinimumSize = new(860, 580);
        BackColor = Color.White;
        items = [.. frame.Others, frame.Driver with { Angle = (frame.Driver.Angle + 360) % 360 }];
        original = items.ToArray();
        map.Scene = input; map.ShowFrame(frame);
        var tools = new FlowLayoutPanel
        {
            Width = 230,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Dock = DockStyle.Right,
            Padding = new(9, 8, 0, 10)
        };
        var panel = new Panel { Dock = DockStyle.Right, Width = 230 };
        tools.Dock = DockStyle.Fill;
        var actions = new FlowLayoutPanel { WrapContents = false, Height = 57, Dock = DockStyle.Bottom, Padding = new(9, 8, 0, 0) };
        Theme.CenterColumn(tools, 197);
        void AlignActions() => actions.Padding = new Padding(tools.Padding.Left, actions.Padding.Top, 0, 0);
        tools.PaddingChanged += (_, _) => AlignActions();
        AlignActions();
        var cancel = Theme.Button("Отмена", 84, () => DialogResult = DialogResult.Cancel);
        CancelButton = cancel;
        actions.Controls.AddRange([cancel, Theme.Button("Применить", 101, Apply, true)]);
        panel.Controls.AddRange([tools, actions]);
        Controls.AddRange([map, panel]);
        var add = Theme.Button("+  Автомобиль   ▾", 191);
        var menu = new ContextMenuStrip();
        for (int i = 0; i < Fleet.Names.Length; i++)
        {
            int id = i;
            menu.Items.Add(Fleet.Names[i], null, (_, _) => Insert(false, id));
        }
        add.Click += (_, _) => menu.Show(add, 0, add.Height);
        Disposed += (_, _) => menu.Dispose();
        type.Width = 191;
        tools.Controls.AddRange([Theme.Button("Параметры улицы", 191, EditRoad), roadInfo,
            Theme.Button("Сгенерировать", 191, Generate), add, Theme.Button("+  Препятствие", 191, () => Insert(true, 0)), title, type]);
        void Row(string caption, NumericUpDown field)
        {
            var row = new Panel { Width = 197, Height = 30, Margin = Padding.Empty };
            Theme.FieldRow(row, caption, field, 0, 30, 0, 194, 95);
            tools.Controls.Add(row);
            field.ValueChanged += (_, _) =>
            {
                if (!binding && selected >= 0) Replace(items[selected] with
                {
                    Length = (double)length.Value,
                    Width = (double)width.Value,
                    X = (double)x.Value,
                    Y = (double)y.Value
                });
            };
        }
        length.Minimum = width.Minimum = .1m;
        Row("Длина, м", length); Row("Ширина, м", width); Row("Центр X, м", x); Row("Центр Y, м", y);
        type.SelectionChangeCommitted += (_, _) =>
        {
            if (selected < 0 || items[selected].Barrier) return;
            int m = type.SelectedIndex; var size = Fleet.Sizes[m];
            Replace(items[selected] with { Model = m, Length = size.L, Width = size.W }); Bind(selected);
        };
        rotate.Click += (_, _) => { if (selected >= 0) Replace(items[selected] with { Angle = (items[selected].Angle + 90) % 360 }); };
        paint.Click += (_, _) =>
        {
            if (selected < 0 || items[selected].Barrier) return;
            using var dlg = new ColorDialog { Color = Theme.C(items[selected].Tint), FullOpen = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) Replace(items[selected] with { Tint = dlg.Color.ToArgb() });
        };
        remove.ForeColor = Theme.C(0xaf3232);
        remove.Click += (_, _) => { if (selected >= 0 && items[selected].Id != "Я") { items.RemoveAt(selected); Bind(-1); } };
        tools.Controls.AddRange([rotate, paint, remove, Theme.Button("Вся карта", 191, map.Full)]);
        tools.Controls.Add(new Label
        {
            Width = 192,
            AutoSize = true,
            MaximumSize = new(196, 0),
            Margin = new(0, 8, 0, 10),
            ForeColor = Theme.Muted,
            Text = "Перетащите машину в ряд.\nКлик вне авто снимет выбор."
        });
        map.Pick = (id, p) =>
        {
            Bind(items.FindIndex(b => b.Id == id));
            if (selected >= 0) grab = new(p.X - items[selected].Center.X, p.Y - items[selected].Center.Y);
        };
        map.MoveObject = p =>
        {
            if (selected < 0) return;
            Replace(items[selected] with
            {
                X = Math.Round(Math.Clamp(p.X - grab.X, 0, Result.Road.Length), 2),
                Y = Math.Round(Math.Clamp(p.Y - grab.Y, 0, Result.Across), 2)
            });
            Bind(selected);
        };
        ShowRoad();
        Bind(items.Count - 1); map.Full();
    }

    void ShowRoad()
    {
        var road = Result.Road;
        roadInfo.Text = $"Дорога {road.Length} × {road.Width:0.#} м\nРяды парковки  {road.Rows} × {road.LaneWidth:0.#} м";
        map.Scene = Result;
        map.Full();
    }

    void EditRoad()
    {
        using var dialog = new EnvironmentDialog(Result.Road, editing: true);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Result != Result.Road)
            ChangeRoad(dialog.Result);
    }

    void ChangeRoad(RoadOptions road)
    {
        var old = Result.Road;
        var updated = new List<Body>();
        var id = selected < 0 ? null : items[selected].Id;
        foreach (var b in items)
        {
            var box = b.Box;
            if (b.Id == "Я")
            {
                if (box.Width > road.Length || box.Height > road.Width)
                {
                    MessageBox.Show(this, "Основной автомобиль не помещается на дороге. Увеличьте размеры или поверните автомобиль.");
                    return;
                }
                double center = b.Y;
                if (road.Width != old.Width && b.Angle % 180 == 0)
                    center = TravelLanes.Center(road.Width, b.Angle == 180);
                updated.Add(b with
                {
                    X = Math.Clamp(b.X, box.Width / 2, road.Length - box.Width / 2),
                    Y = Math.Clamp(center, box.Height / 2, road.Width - box.Height / 2)
                });
                continue;
            }
            int row = Math.Clamp((int)Math.Floor((b.Y - old.Width) / old.LaneWidth), 0, old.Rows - 1);
            if (row >= road.Rows || box.X + box.Width > road.Length + 1e-8) continue;
            double offset = b.Y - old.Width - (row + .5) * old.LaneWidth;
            if (old.LaneWidth != road.LaneWidth)
            {
                double room = Math.Max(0, (road.LaneWidth - box.Height) / 2);
                offset = Math.Clamp(offset, -room, room);
            }
            updated.Add(b with { Y = road.Width + (row + .5) * road.LaneWidth + offset });
        }
        int removed = items.Count - updated.Count;
        if (removed > 0 && MessageBox.Show(this,
            $"За пределами новой карты останется объектов — {removed}. Удалить их из черновика?",
            "Уменьшение карты", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Result = Result with { Road = road };
        items.Clear();
        items.AddRange(updated);
        ShowRoad();
        Bind(items.FindIndex(b => b.Id == id));
    }

    void Generate()
    {
        if (items.Count > 1 && MessageBox.Show(this,
            "Заменить расстановку машин и препятствий в редакторе? Основной автомобиль сохранится.",
            "Генерация", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var road = Result.Road;
        var generated = new ParkingRoad(road.Length, road.Rows, road.Traffic, road.Seed,
            roadWidth: road.Width, laneWidth: road.LaneWidth);
        var driver = items.Single(b => b.Id == "Я");
        items.Clear();
        items.AddRange(generated.SnapshotCars().SelectMany((cars, row) =>
            cars.Select(c => Fleet.FromMap(c with { Id = $"{row + 1}:{c.Id}" }))));
        items.Add(driver);
        Bind(items.Count - 1);
        map.Full();
    }

    void Insert(bool barrier, int m)
    {
        var size = Fleet.Sizes[m];
        items.Add(new(Guid.NewGuid().ToString("N")[..7], m, Fleet.Colors[items.Count % 8], Result.Road.Length / 2d,
            Result.Road.Width + Result.Road.LaneWidth / 2, barrier ? 1.4 : size.L, barrier ? .5 : size.W, 0, barrier));
        Bind(items.Count - 1); map.Full();
    }
    void Replace(Body b) { items[selected] = b; RefreshMap(); }
    void RefreshMap() { map.Draft = items.ToArray(); map.Invalidate(); }
    void Bind(int i)
    {
        binding = true; selected = i;
        var b = i < 0 ? null : items[i];
        map.Selected = b?.Id;
        rotate.Enabled = b != null;
        type.Visible = paint.Visible = b is { Barrier: false };
        remove.Enabled = b != null && b.Id != "Я";
        foreach (var field in new[] { length, width, x, y }) field.Enabled = b != null;
        title.Text = b == null ? "Выберите объект" : b.Barrier ? "Препятствие" : b.Id == "Я" ? "Основной автомобиль" : "Припаркованный автомобиль";
        if (b != null)
        {
            type.SelectedIndex = b.Model;
            x.Value = (decimal)b.X; y.Value = (decimal)b.Y;
            length.Value = (decimal)b.Length; width.Value = (decimal)b.Width;
        }
        binding = false; RefreshMap();
    }
    void Apply()
    {
        if (Result.Road == initialRoad && items.SequenceEqual(original)) { DialogResult = DialogResult.OK; return; }
        var car = items.Single(b => b.Id == "Я");
        var next = Result with
        {
            DynamicObjects = Result.Road.Traffic.Dynamic,
            Objects = items.Where(b => b.Id != "Я").ToArray(),
            Model = car.Model,
            Tint = car.Tint,
            Start = Result.Start with
            {
                X = car.X,
                Y = car.Y,
                Direction = (Heading)(((int)car.Angle / 90 + 1) % 4),
                Size = new(car.Length, car.Width, Result.Start.Size.EndMargin)
            }
        };
        try
        {
            next.Validate();
            if (next.DynamicObjects && next.Objects!.Any(b => b.Barrier ||
                !Enumerable.Range(0, next.Road.Rows).Any(i => b.Box.Y >= next.Lane(i).Y - 1e-8 &&
                    b.Box.Y + b.Box.Height <= next.Lane(i).Y + next.Road.LaneWidth + 1e-8)))
            {
                if (MessageBox.Show(this, "Для движения транспорта каждая машина должна помещаться в один ряд, а на карте не должно быть ручных препятствий. Применить как статичную карту?",
                    "Движение транспорта", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                next = next with { DynamicObjects = false, Road = next.Road with { Traffic = next.Road.Traffic with { Dynamic = false } } };
            }
            Result = next;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { MessageBox.Show(this, "Проверьте границы дороги и пересечения объектов. Основной автомобиль должен стоять на проезжей части, остальные — в парковочных рядах.\n\n" + ex.Message, "Проверка карты"); }
    }
}
