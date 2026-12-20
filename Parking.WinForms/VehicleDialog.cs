using Parking.Contracts;

namespace Parking.WinForms;

sealed class VehicleDialog : Form
{
    public VehicleSettings Result { get; private set; }

    public VehicleDialog(VehicleSettings initial, RoadLayout road, double roadWidth)
    {
        Result = initial;
        Text = "Автомобиль и старт";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ClientSize = new Size(440, 492);
        int y = 16;
        void Add(string text, Control input)
        {
            Controls.Add(new Label { Text = text, AutoSize = true, Left = 18, Top = y + 4 });
            input.SetBounds(292, y, 128, 28);
            Controls.Add(input);
            y += 37;
        }
        NumericUpDown Field(string title, double value, decimal min, decimal max)
        {
            var n = new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = 1,
                Increment = .1m, Value = (decimal)value };
            Add(title, n);
            return n;
        }
        var length = Field("Длина, м", initial.Size.Length, 1, 15);
        var width = Field("Ширина, м", initial.Size.Width, .5m, 6);
        var margin = Field("Запас с каждого конца, м", initial.Size.EndMargin, 0, 5);
        var x = Field("Центр X, м", initial.X, 0, (decimal)Math.Max(road.Length, roadWidth));
        var z = Field("Центр Y, м", initial.Y, 0, (decimal)Math.Max(road.Length, roadWidth));
        var heading = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        heading.Items.AddRange(["Север ↑", "Восток →", "Юг ↓", "Запад ←"]);
        heading.SelectedIndex = (int)initial.Direction;
        Add("Ориентация", heading);
        var range = Field("Дальность сенсора, м", initial.SensorRange, 1, 50);
        var radius = Field("Радиус поворота, м", initial.TurningRadius, .1m, 100);
        var speed = Field("Макс. скорость, м/с", initial.MaxSpeed, .1m, 100);
        Controls.Add(new Label { Left = 18, Top = y, Width = 410, Height = 74,
            Text = "Начало координат в левом верхнем углу. X вправо, Y вниз.\n" +
            (road.Vertical ? $"Дорога {roadWidth} × {road.Length} м." : $"Дорога {road.Length} × {roadWidth} м.") +
            " Радиус и скорость для модуля физики." });
        var apply = new Button { Text = "Применить", Bounds = new Rectangle(165, 438, 125, 35) };
        var cancel = new Button { Text = "Отмена", Bounds = new Rectangle(300, 438, 120, 35), DialogResult = DialogResult.Cancel };
        Controls.AddRange([apply, cancel]);
        AcceptButton = apply;
        CancelButton = cancel;
        apply.Click += (_, _) =>
        {
            var settings = new VehicleSettings(new((double)length.Value, (double)width.Value, (double)margin.Value),
                (double)x.Value, (double)z.Value, (Heading)heading.SelectedIndex,
                (double)range.Value, (double)radius.Value, (double)speed.Value);
            var b = settings.LocalBounds(road);
            if (b.X < -1e-8 || b.Y < -1e-8 || b.X + b.Width > road.Length + 1e-8 || b.Y + b.Height > roadWidth + 1e-8)
            {
                MessageBox.Show(this, "Машина выходит за пределы дороги. Проверьте центр и ориентацию.");
                return;
            }
            Result = settings;
            DialogResult = DialogResult.OK;
        };
    }
}
