using Parking.Contracts;
using Parking.Logic.World;
using LogicScenario = Parking.Logic.World.Scenario;

namespace Parking.WinForms;

sealed class MapEditorDialog : Form
{
    private sealed class Canvas : Panel
    {
        public Canvas() => DoubleBuffered = true;
    }

    private readonly CarEditor editor;
    public LogicScenario Result => editor.Draft;

    public MapEditorDialog(LogicScenario scenario)
    {
        editor = new(scenario);
        Text = "Редактор парковки";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(990, 420);
        MinimumSize = new Size(800, 450);
        var config = scenario.Road;
        var help = new Label { Left = 18, Top = 14, AutoSize = true,
            Text = "ЛКМ — поставить машину или перетащить её. ПКМ — удалить. Ряд 1 ближе к дороге." };
        var length = new NumericUpDown { Left = 180, Top = 50, Minimum = 2, Maximum = 12,
            DecimalPlaces = 1, Value = 4.5m, Increment = .1m };
        var clear = new Button { Text = "Очистить карту", Left = 318, Top = 46, Width = 152, Height = 32 };
        var info = new Label { Left = 18, Top = 353, AutoSize = true, ForeColor = Color.DarkSlateGray };
        var apply = new Button { Text = "Применить", Left = 490, Top = 350, Width = 120, Height = 35, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", Left = 624, Top = 350, Width = 120, Height = 35, DialogResult = DialogResult.Cancel };
        CancelButton = cancel;
        const int unit = 28, top = 56, band = 80;
        var scroll = new Panel { Left = 18, Top = 94, Width = 950, Height = 248, AutoScroll = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
        var canvas = new Canvas { Width = unit*config.Length, Height = top + band*config.Rows };
        scroll.Controls.Add(canvas);
        Controls.AddRange([help, new Label { Text = "Длина машины, м", Left = 18, Top = 53, AutoSize = true },
            length, clear, scroll, info, apply, cancel]);
        ParkedCar? drag = null;
        double delta = 0;
        var pointer = Point.Empty;
        var pressed = Point.Empty;
        int Row(Point p) => p.Y < top ? -1 : (p.Y-top)/band;
        void RefreshMap(string message = "")
        {
            info.Text = message == "" ? $"Машин на карте: {Result.Cars.Sum(r => r.Length)}" : message;
            canvas.Invalidate();
        }
        clear.Click += (_, _) => { editor.Clear(); RefreshMap(); };
        canvas.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.Clear(Color.DarkSlateGray);
            g.DrawString(scenario.Vertical ? "Вдоль дороги на север →" : "Вдоль дороги на восток →", Font, Brushes.White, 10, 4);
            for (int i = 0; i < config.Length; i += 5)
                g.DrawString($"{i} м", Font, Brushes.WhiteSmoke, i*unit, 31);
            for (int i = 0; i < config.Rows; i++)
            {
                int y = top + i*band;
                g.FillRectangle(i == 0 ? Brushes.Honeydew : Brushes.Azure, 0, y, canvas.Width, band-1);
                foreach (var car in Result.Cars[i])
                {
                    float x = (float)car.Bounds.X*unit;
                    g.FillRectangle(car == drag ? Brushes.Silver : Brushes.Coral, x+1, y+10, (float)car.Bounds.Width*unit-2, band-20);
                    g.DrawString($"{car.Bounds.Width:F1} м", Font, Brushes.Black, x+6, y+30);
                }
            }
            if (drag != null)
                g.DrawRectangle(Pens.DodgerBlue, pointer.X-(float)(delta+drag.Bounds.Width/2)*unit,
                    pointer.Y-30, (float)drag.Bounds.Width*unit, 60);
        };
        canvas.MouseDown += (_, e) =>
        {
            int row = Row(e.Location);
            if (row < 0 || row >= config.Rows) return;
            double x = e.X/(double)unit;
            var hit = editor.At(row, x);
            if (e.Button == MouseButtons.Right && hit != null) editor.Remove(hit);
            if (e.Button == MouseButtons.Left)
            {
                if (hit == null)
                {
                    if (!editor.Place(row, x, (double)length.Value)) { RefreshMap("Недостаточно места для машины."); return; }
                }
                else
                {
                    drag = hit;
                    pressed = pointer = e.Location;
                    delta = x - hit.Bounds.X - hit.Bounds.Width/2;
                }
            }
            RefreshMap();
        };
        canvas.MouseMove += (_, e) => { if (drag != null) { pointer = e.Location; canvas.Invalidate(); } };
        canvas.MouseUp += (_, e) =>
        {
            if (drag == null) return;
            var car = drag;
            drag = null;
            if (e.Location == pressed)
            {
                RefreshMap();
                return;
            }
            bool ok = canvas.ClientRectangle.Contains(e.Location) &&
                editor.Place(Row(e.Location), e.X/(double)unit - delta, car.Bounds.Width, car);
            RefreshMap(ok ? "" : "Перемещение невозможно. Машина осталась на месте.");
        };
        RefreshMap();
    }
}
