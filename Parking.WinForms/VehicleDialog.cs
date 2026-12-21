using Parking.Contracts;

namespace Parking.WinForms;

sealed class VehicleDialog : Form
{
    public VehicleSettings Result { get; private set; }

    public int Model;
    public Color PaintColor { get; private set; }
    public VehicleDialog(int model, Color color, VehicleSettings initial, RoadLayout road, double roadWidth)
    {
        Result = initial;
        Text = "Автомобиль и старт";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ClientSize = new Size(490, 541);
        int y = 10;
        void Add(string text, Control input)
        {
            Theme.FieldRow(this, text, input, y, 37, 18, 470, 200);
            y += 37;
        }
        NumericUpDown Field(string title, double value, decimal min, decimal max)
        {
            var n = new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                DecimalPlaces = 2,
                Increment = .1m,
                Value = (decimal)value
            };
            Add(title, n);
            return n;
        }
        Model = model;
        PaintColor = color;
        var type = Theme.Select(Fleet.Names, model);
        Add("Категория", type);
        var paint = Theme.Button("Цвет кузова");
        paint.BackColor = color;
        paint.ForeColor = color.GetBrightness() < .6 ? Color.White : Theme.Ink;
        paint.Click += (_, _) =>
        {
            using var picker = new ColorDialog { Color = PaintColor, FullOpen = true };
            if (picker.ShowDialog(this) == DialogResult.OK) PaintColor = paint.BackColor = picker.Color;
            paint.ForeColor = PaintColor.GetBrightness() < .6 ? Color.White : Theme.Ink;
        };
        Add("Окраска", paint);
        var length = Field("Длина, м", initial.Size.Length, 1, 15);
        var width = Field("Ширина, м", initial.Size.Width, .5m, 6);
        type.SelectedIndexChanged += (_, _) =>
        {
            Model = type.SelectedIndex;
            length.Value = (decimal)Fleet.Sizes[Model].L;
            width.Value = (decimal)Fleet.Sizes[Model].W;
        };
        var margin = Field("Запас с каждого конца, м", initial.Size.EndMargin, 0, 5);
        var x = Field("Центр X, м", initial.X, 0, (decimal)Math.Max(road.Length, roadWidth));
        var z = Field("Центр Y, м", initial.Y, 0, (decimal)Math.Max(road.Length, roadWidth));
        var heading = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        heading.Items.AddRange(["Север ↑", "Восток →", "Юг ↓", "Запад ←"]);
        heading.SelectedIndex = (int)initial.Direction;
        Add("Ориентация", heading);
        var range = Field("Дальность сенсора, м", initial.SensorRange, 1, 50);
        var radius = Field("Радиус поворота, м", initial.TurningRadius, .1m, 100);
        var speed = Field("Макс. скорость, км/ч", initial.MaxSpeed * 3.6, .36m, 360);
        speed.Increment = 1;
        Controls.Add(new Label
        {
            Left = 18,
            Top = y + 6,
            Width = 452,
            ForeColor = Theme.Muted,
            Height = 48,
            Text = "Начало координат — в левом верхнем углу. X растёт вправо, Y — вниз.\n" +
            (road.Vertical ? $"Дорога {roadWidth} × {road.Length} м." : $"Дорога {road.Length} × {roadWidth} м.") +
            " При нехватке места центр и ширина полосы подстроятся под кузов."
        });
        var apply = new Button { Text = "Применить" };
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
        Controls.AddRange([apply, cancel]);
        Theme.Dialog(this, apply, cancel);
        AcceptButton = apply;
        CancelButton = cancel;
        apply.Click += (_, _) =>
        {
            var settings = new VehicleSettings(new((double)length.Value, (double)width.Value, (double)margin.Value),
                (double)x.Value, (double)z.Value, (Heading)heading.SelectedIndex,
                (double)range.Value, (double)radius.Value, (double)(speed.Value / 3.6m));
            if (settings.Size.Width > 4.8)
            {
                MessageBox.Show(this, "Максимальная ширина парковочного ряда 5 м. Нужен запас 20 см.");
                return;
            }
            Result = settings;
            DialogResult = DialogResult.OK;
        };
    }
}
