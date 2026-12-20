using Parking.Logic.World;

namespace Parking.WinForms;

internal record RoadOptions(int Length, double Width, double LaneWidth, int Rows, Settings Traffic);

sealed class EnvironmentDialog : Form
{
    public RoadOptions Result { get; private set; }

    public EnvironmentDialog(RoadOptions initial)
    {
        Result = initial;
        Text = "Окружение";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ClientSize = new Size(480, 532);
        int y = 16;
        NumericUpDown Field(string title, double value, int min, int max, bool fractional = false)
        {
            var n = new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = fractional ? 1 : 0,
                Increment = fractional ? .1m : 1, Value = (decimal)value, Left = 320, Top = y, Width = 135 };
            Controls.Add(new Label { Text = title, AutoSize = true, Left = 20, Top = y + 4 });
            Controls.Add(n);
            y += 37;
            return n;
        }
        var t = initial.Traffic;
        var length = Field("Длина дороги, м", initial.Length, 16, 200);
        var width = Field("Ширина проезжей части, м", initial.Width, 3, 16, true);
        var lane = Field("Ширина парковочного ряда, м", initial.LaneWidth, 2, 5, true);
        var rows = Field("Количество рядов", initial.Rows, 1, 2);
        var fill = Field("Начальная заполненность, %", t.InitialOccupancy * 100, 0, 100);
        var arrival = Field("Вероятность въезда за шаг, %", t.Arrival * 100, 0, 100);
        var departure = Field("Вероятность выезда за шаг, %", t.Departure * 100, 0, 100);
        var interval = Field("Длительность шага, с", t.IntervalSeconds, 1, 300);
        var dynamicTraffic = new CheckBox { Text = "Динамические препятствия", Checked = t.Dynamic,
            AutoSize = true, Left = 20, Top = y };
        var access = new CheckBox { Text = "Учитывать блокировку второго ряда", Checked = t.CheckAccess,
            AutoSize = true, Left = 20, Top = y + 32 };
        void EnableFields()
        {
            arrival.Enabled = departure.Enabled = dynamicTraffic.Checked;
            access.Enabled = dynamicTraffic.Checked && rows.Value == 2;
        }
        rows.ValueChanged += (_, _) => EnableFields();
        dynamicTraffic.CheckedChanged += (_, _) => EnableFields();
        EnableFields();
        var note = new Label { Left = 20, Top = y + 70, Width = 440, Height = 88,
            Text = "Изменение размеров, числа рядов или начальной заполненности пересоздаст карту и сбросит время. Заполненность задаёт вероятность размещения машины на каждые 6 м дороги." };
        var apply = new Button { Text = "Применить", Bounds = new Rectangle(188, 480, 130, 35) };
        var cancel = new Button { Text = "Отмена", Bounds = new Rectangle(330, 480, 125, 35), DialogResult = DialogResult.Cancel };
        Controls.AddRange([dynamicTraffic, access, note, apply, cancel]);
        AcceptButton = apply;
        CancelButton = cancel;
        apply.Click += (_, _) =>
        {
            Result = new((int)length.Value, (double)width.Value, (double)lane.Value, (int)rows.Value,
                new((double)fill.Value / 100, (double)arrival.Value / 100, (double)departure.Value / 100,
                    (int)interval.Value, dynamicTraffic.Checked, access.Checked));
            DialogResult = DialogResult.OK;
        };
    }
}
