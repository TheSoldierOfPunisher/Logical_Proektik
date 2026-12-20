namespace Parking.WinForms;

internal static class Theme
{
    internal static Color C(int rgb) => Color.FromArgb(rgb | unchecked((int)0xff000000));
    public static readonly Color Ink = C(0x19283b), Muted = C(0x607187), Blue = C(0x1265e5), Paper = C(0xf2f5fa);
    public static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var path = new GraphicsPath();
        float d = Math.Min(Math.Min(w, h), r * 2);
        if (d <= 0) path.AddRectangle(new RectangleF(x, y, w, h));
        else
        {
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
        }
        return path;
    }
    // Fit the visible outline rather than the font's line box (which includes the descender).
    public static void ParkingMark(Graphics g, RectangleF bounds, float fraction)
    {
        using var glyph = new GraphicsPath();
        using var family = new FontFamily("Segoe UI");
        glyph.AddString("P", family, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
        var ink = glyph.GetBounds();
        float height = Math.Min(bounds.Width, bounds.Height) * fraction;
        // Match the pixel grid at small toolbar sizes without distorting the letter.
        if (bounds.Height >= 16)
            height = bounds.Height - 2 * MathF.Round((bounds.Height - height) / 2);
        float k = height / ink.Height;
        using var transform = new Matrix(k, 0, 0, k,
            bounds.X + bounds.Width / 2 - (ink.X + ink.Width / 2) * k,
            bounds.Y + bounds.Height / 2 - (ink.Y + ink.Height / 2) * k);
        glyph.Transform(transform);
        g.FillPath(Brushes.White, glyph);
    }

    // Center a fixed-width column in the usable area, including after a scrollbar appears.
    public static void CenterColumn(FlowLayoutPanel panel, int contentWidth)
    {
        void Align()
        {
            int inset = Math.Max(0, (panel.ClientSize.Width - panel.LogicalToDeviceUnits(contentWidth)) / 2);
            var pad = panel.Padding;
            if (pad.Left != inset) panel.Padding = new Padding(inset, pad.Top, 0, pad.Bottom);
        }
        panel.ClientSizeChanged += (_, _) => Align();
        panel.DpiChangedAfterParent += (_, _) => Align();
        panel.HandleCreated += (_, _) => Align();
        Align();
    }
    public static Button Button(string text, int w = 128, Action? click = null, bool primary = false)
    {
        var b = new SoftButton
        {
            Text = text,
            Size = new(w, 35),
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Blue : Paper,
            ForeColor = primary ? Color.White : Ink,
            Cursor = Cursors.Hand
        };
        b.FlatAppearance.BorderSize = 0;
        if (click != null) b.Click += (_, _) => click();
        return b;
    }
    internal sealed class SoftButton : Button
    {
        public Action<Graphics>? DrawContent;
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Color.White);
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using var p = Round(0, 0, Width, Height, Math.Min(Height * .28f, 13 * DeviceDpi / 96f));
            using var brush = new SolidBrush(!Enabled ? Paper : ClientRectangle.Contains(PointToClient(MousePosition)) ?
                ControlPaint.Dark(BackColor, .07f) : BackColor);
            g.FillPath(brush, p);
            g.PixelOffsetMode = PixelOffsetMode.Default;
            if (DrawContent != null) DrawContent(g);
            else TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? ForeColor : Color.DarkGray,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4));
        }
    }
    public static ComboBox Select(string[] items, int selected)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Width = 190, BackColor = Paper, ForeColor = Ink };
        box.Items.AddRange(items);
        box.SelectedIndex = selected;
        return box;
    }
    // Center captions on their controls even when Windows changes the preferred height.
    public static void FieldRow(Control parent, string caption, Control input, int top, int height, int left, int right, int fieldWidth)
    {
        var label = new Label
        {
            Text = caption,
            TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false,
            Bounds = new Rectangle(left, top, right - fieldWidth - left - 8, height)
        };
        input.AccessibleName = caption;
        input.Width = fieldWidth;
        if (input is NumericUpDown number) number.TextAlign = HorizontalAlignment.Right;
        if (input is Button) input.Height = height - 6;
        void Align() => input.Location = new(label.Left + label.Width + label.LogicalToDeviceUnits(8), label.Top + (label.Height - input.Height) / 2);
        parent.Controls.AddRange([label, input]);
        Align();
        label.SizeChanged += (_, _) => Align();
        input.SizeChanged += (_, _) => Align();
        parent.DpiChangedAfterParent += (_, _) => Align();
    }

    public static void Dialog(Form form, Button ok, Button cancel)
    {
        form.BackColor = Color.White;
        form.ForeColor = Ink;
        cancel.SetBounds(form.ClientSize.Width - 268, form.ClientSize.Height - 55, 120, 35);
        ok.SetBounds(form.ClientSize.Width - 140, form.ClientSize.Height - 55, 120, 35);
        foreach (var b in new[] { ok, cancel })
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = b == ok ? Blue : Paper;
            b.ForeColor = b == ok ? Color.White : Ink;
        }
    }
}
