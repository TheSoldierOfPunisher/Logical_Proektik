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
        animation.Tick += (_, _) => map.Animate(); animation.Start();
        Text = "Редактор  /  Статичная карта";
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
        tools.Controls.AddRange([add, Theme.Button("+  Препятствие", 191, () => Insert(true, 0)), title, type]);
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
                X = Math.Round(Math.Clamp(p.X - grab.X, 0, input.Road.Length), 2),
                Y = Math.Round(Math.Clamp(p.Y - grab.Y, 0, input.Across), 2)
            });
            Bind(selected);
        };
        Bind(items.Count - 1); map.Full();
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
        if (items.SequenceEqual(original)) { DialogResult = DialogResult.OK; return; }
        var car = items.Single(b => b.Id == "Я");
        var next = Result with
        {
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
        try { next.Validate(); Result = next; DialogResult = DialogResult.OK; }
        catch (Exception ex) { MessageBox.Show(this, "Проверьте границы дороги и пересечения объектов. Основной автомобиль должен стоять на проезжей части, остальные — в парковочных рядах.\n\n" + ex.Message, "Проверка карты"); }
    }
}
