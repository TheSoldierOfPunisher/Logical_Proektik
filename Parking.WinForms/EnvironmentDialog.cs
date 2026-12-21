using Parking.Logic.World;

namespace Parking.WinForms;


sealed class EnvironmentDialog : Form
{
    public RoadOptions Result { get; private set; }

    public EnvironmentDialog(RoadOptions initial, bool editing = false)
    {
        Result = initial;
        Text = "Параметры улицы";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ClientSize = new Size(490, 590);
        int y = 10;
        NumericUpDown Field(string title, double value, int min, int max, bool fractional = false)
        {
            var n = new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                DecimalPlaces = fractional ? 1 : 0,
                Increment = fractional ? .1m : 1,
                Value = (decimal)value
            };
            Theme.FieldRow(this, title, n, y, 37, 18, 470, 166);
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
        var seed = Field("Код генерации (seed)", initial.Seed, 0, int.MaxValue);
        var categories = Theme.Select(["Все категории", .. Fleet.Names], (t.VehicleModel ?? -1) + 1);
        Theme.FieldRow(this, "Категории транспорта", categories, y, 37, 18, 470, 166);
        y += 37;
        void FitCategory()
        {
            if (categories.SelectedIndex > 0)
                lane.Value = Math.Max(lane.Value, (decimal)Fleet.Sizes[categories.SelectedIndex - 1].W);
        }
        categories.SelectedIndexChanged += (_, _) => FitCategory();
        var dynamicTraffic = new CheckBox
        {
            Text = "Динамические препятствия",
            Checked = t.Dynamic,
            AutoSize = true,
            Left = 20,
            Top = y + 6
        };
        var access = new CheckBox
        {
            Text = "Учитывать блокировку второго ряда",
            Checked = t.CheckAccess,
            AutoSize = true,
            Left = 20,
            Top = y + 36
        };
        void EnableFields()
        {
            arrival.Enabled = departure.Enabled = dynamicTraffic.Checked;
            access.Enabled = dynamicTraffic.Checked && rows.Value == 2;
        }
        rows.ValueChanged += (_, _) => EnableFields();
        dynamicTraffic.CheckedChanged += (_, _) => EnableFields();
        EnableFields();
        var note = new Label
        {
            Left = 18,
            ForeColor = Theme.Muted,
            Top = y + 72,
            Width = 452,
            Height = 76,
            Text = editing
                ? "Изменение размеров сохранит расстановку в пределах карты. Чтобы заново заполнить ряды по выбранным параметрам и коду генерации, нажмите «Сгенерировать» в редакторе."
                : "При смене размеров, числа рядов, категории, заполненности или кода генерации карта и время сбросятся.\n\nЗаполненность задаёт вероятность появления машины на каждом участке дороги длиной 6 м."
        };
        var apply = new Button { Text = "Применить" };
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
        Controls.AddRange([dynamicTraffic, access, note, apply, cancel]);
        Theme.Dialog(this, apply, cancel);
        AcceptButton = apply;
        CancelButton = cancel;
        apply.Click += (_, _) =>
        {
            FitCategory();
            Result = new((int)length.Value, (double)width.Value, (double)lane.Value, (int)rows.Value,
                new((double)fill.Value / 100, (double)arrival.Value / 100, (double)departure.Value / 100,
                    (int)interval.Value, dynamicTraffic.Checked, access.Checked,
                    categories.SelectedIndex == 0 ? null : categories.SelectedIndex - 1), (int)seed.Value);
            DialogResult = DialogResult.OK;
        };
    }
}
