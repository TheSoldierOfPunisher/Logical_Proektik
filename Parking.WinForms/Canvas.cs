namespace Parking.WinForms;

internal sealed class Canvas : Control
{
    readonly Street street = new();
    readonly ToolTip hint = new() { AutoPopDelay = 15000 };
    public Scenario Scene = Scenario.Default;
    public Frame Data = null!;
    public Body[]? Draft;
    public string? Selected;
    public SpotTarget? Tracked;
    public Action<string?, PointF>? Pick;
    public Action<PointF>? MoveObject;
    public readonly HashSet<string> Hidden = [];
    public readonly Dictionary<int, Image> Sprites = [];
    public bool Vertical, Follow;
    bool fit = true, drag, edit;
    float zoom = 1, target = 1;
    PointF center, grab, anchor;
    Point cursor;
    string tip = "";
    Frame? previous;
    Dictionary<string, Body> before = [];
    long received;
    double period;
    public double Seconds;
    public Canvas()
    {
        DoubleBuffered = ResizeRedraw = true;
        Dock = DockStyle.Fill;
        Cursor = Cursors.Hand;
        Hidden.UnionWith(["Подписи авто", "Координаты", "Габариты", "Геометрия"]);
    }
    public bool On(string key) => !Hidden.Contains(key);
    private double FrameFraction => period <= 0 ? 1 :
        Math.Clamp((Environment.TickCount64 - received) / period, 0, 1);

    // Карта и приборы отображают одну фазу движения между тактами физики.
    public Frame InstrumentFrame()
    {
        if (previous == null) return Data;
        double t = FrameFraction;
        var driver = previous.Driver.Blend(Data.Driver, t);
        return Data with { Driver = driver, Steering = driver.Wheels,
            Speed = previous.Speed + (Data.Speed - previous.Speed) * t };
    }

    public void ShowFrame(Frame next, double milliseconds = 0)
    {
        previous = milliseconds > 0 ? Data : null;
        before = previous?.Others.ToDictionary(b => b.Id) ?? [];
        received = Environment.TickCount64;
        period = milliseconds;
        Data = next;
        Invalidate();
    }
    float ScaleFit => Math.Min((Vertical ? Height : Width) / (Scene.Road.Length + 1f),
        (Vertical ? Width : Height) / ((float)Scene.Across + 4));
    public void Full()
    {
        fit = true; Follow = false;
        center = new(Scene.Road.Length / 2f, (float)Scene.Across / 2);
        zoom = target = Math.Max(.1f, ScaleFit);
        Invalidate();
    }
    public void FocusGap(Area gap)
    {
        fit = Follow = false;
        center = new((float)(gap.X + gap.Width / 2), (float)(gap.Y + gap.Height / 2));
        zoom = target = Math.Max(ScaleFit, Math.Min((Vertical ? Height : Width) / (float)(gap.Width + 4), (Vertical ? Width : Height) / 12f));
        Invalidate();
    }
    public void FocusCar()
    {
        fit = false;
        center = Data.Driver.Center;
        zoom = target = Math.Max(ScaleFit, Math.Min(Width, Height) / 14f);
        Invalidate();
    }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (fit) Full();
    }
    PointF Delta(PointF p)
    {
        float a = (p.X - Width / 2f) / zoom, b = (p.Y - Height / 2f) / zoom;
        return Vertical ? new(-b, a) : new(a, b);
    }
    PointF World(Point p)
    {
        var d = Delta(p);
        return new(center.X + d.X, center.Y + d.Y);
    }
    PointF Screen(PointF p)
    {
        float a = (p.X - center.X) * zoom, b = (p.Y - center.Y) * zoom;
        return new(Width / 2f + (Vertical ? b : a), Height / 2f + (Vertical ? -a : b));
    }
    RectangleF View
    {
        get
        {
            var a = World(Point.Empty); var b = World(new(Width, Height));
            return new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        }
    }
    public void Zoom(int n, Point p)
    {
        fit = Follow = false; cursor = p; anchor = World(p);
        target = Math.Clamp(target * MathF.Pow(1.23f, n), Math.Max(.1f, ScaleFit * .75f), Math.Max(180, ScaleFit));
    }
    protected override void OnMouseWheel(MouseEventArgs e) => Zoom(Math.Sign(e.Delta), e.Location);
    public void Animate()
    {
        if (zoom != target)
        {
            zoom = Math.Abs(target - zoom) < .04 ? target : zoom + (target - zoom) * .25f;
            var d = Delta(cursor);
            center = new(anchor.X - d.X, anchor.Y - d.Y);
            Invalidate();
        }
        if (previous != null || Follow && Data != null && center != Data.Driver.Center) Invalidate();
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus(); Capture = true; grab = World(e.Location); target = zoom;
        if (Draft != null && e.Button == MouseButtons.Left)
        {
            var b = Draft.LastOrDefault(b => Rect(b.Box).Contains(grab));
            Pick?.Invoke(b?.Id, grab);
            edit = b != null;
            if (edit) return;
        }
        drag = true; fit = Follow = false;
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) drag = edit = false;
        base.OnMouseCaptureChanged(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) { Capture = false; drag = edit = false; }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Data == null) return;
        var p = World(e.Location);
        if (edit) { MoveObject?.Invoke(p); return; }
        if (drag)
        {
            center = new(center.X + grab.X - p.X, center.Y + grab.Y - p.Y);
            Invalidate(); return;
        }
        string msg = "";
        if (On("Парковочные места") && Draft == null)
            for (int i = 0; i < Data.Report.Rows.Length; i++)
            {
                var row = Data.Report.Rows[i];
                foreach (var gap in row.LastObservedFree)
                    if (Rect(gap).Contains(p)) msg = "Ранее обследовано · сведения могли устареть";
                foreach (var gap in row.Gaps) if (Rect(gap).Contains(p))
                {
                    var c = Data.Report.Candidates.FirstOrDefault(c => c.Candidate.Gap == gap);
                    var a = new RoadLayout(Scene.Road.Length, Vertical).ToWorld(gap);
                    msg = $"Ряд {i + 1}   ·   {gap.Width:F2} × {gap.Height:F2} м\nX {a.X:F2}   Y {a.Y:F2}\n" +
                        (c == null ? "Недостаточно места с учётом запаса" :
                        $"До центра вдоль ряда {c.Candidate.DistanceAlongLane:F2} м   ·   {c.Candidate.Score:F1} балла\n{Access(c)}   ·   проём {c.Access.LongestOpening:F2} м");
                }
            }
        if (msg != tip) { tip = msg; hint.SetToolTip(this, msg); }
    }
    public static string Access(RowCandidate c) => c.TrajectoryBlocked ? "Нет безопасной траектории" : (c.Access.Status switch
    {
        AccessStatus.Open => "Проезд открыт",
        AccessStatus.Partial => "Первый ряд частично перекрывает въезд",
        AccessStatus.Blocked => "Первый ряд перекрывает въезд",
        _ => "Проезд не обследован"
    }) + (c.AccessChanged ? " · изменился" : "");
    static RectangleF Rect(Area a) => new((float)a.X, (float)a.Y, (float)a.Width, (float)a.Height);
    static Pen Stroke(Color c, float w, bool dash = false) => new(c, w) { DashStyle = dash ? DashStyle.Dash : DashStyle.Solid };
    void Places(Graphics g, List<(PointF, string)> labels)
    {
        using var fill = new SolidBrush(Color.FromArgb(65, 49, 225, 150));
        using var old = Stroke(Color.LightGray, .055f, true);
        foreach (var row in Data.Report.Rows)
        {
            foreach (var a in row.LastObservedFree) g.DrawRectangle(old, Rect(a));
            foreach (var a in row.Gaps)
            {
                var c = Data.Report.Candidates.FirstOrDefault(x => x.Candidate.Gap == a);
                var r = Rect(a);
                if (c is { Access.Status: AccessStatus.Open, TrajectoryBlocked: false }) g.FillRectangle(fill, r);
                else { using var tint = new SolidBrush(Color.FromArgb(38, c?.Access.Status == AccessStatus.Blocked ? Color.Red : Color.Orange)); g.FillRectangle(tint, r); }
                var color = c?.TrajectoryBlocked == true ? Color.Orange : c?.Access.Status switch
                {
                    AccessStatus.Open => Theme.C(0x54f0ab),
                    AccessStatus.Unknown => Color.Silver,
                    AccessStatus.Blocked => Color.Salmon,
                    _ => Color.Orange
                };
                using var pen = Stroke(Data.Expert?.Target == a ? Color.DeepSkyBlue : color, .085f);
                g.DrawRectangle(pen, r);
                if (c?.Row == 2)
                {
                    using var entry = Stroke(color, .16f, c.Access.Status != AccessStatus.Open);
                    g.DrawLine(entry, r.Left, r.Top, r.Right, r.Top);
                }
                if ((Vertical ? r.Height : r.Width) * zoom > 54 && (Vertical ? r.Width : r.Height) * zoom > 20)
                    labels.Add((new(r.Left + r.Width / 2, r.Top + r.Height / 2), $"{a.Width:F1} м"));
            }
        }
        if (Tracked != null)
        {
            using var selected = Stroke(Color.MediumPurple, .16f);
            g.DrawRectangle(selected, Rect(Tracked.Bounds));
        }
    }
    public static Color Signal(Reading state) => state switch
    {
        Reading.Safe => Color.MediumSeaGreen,
        Reading.Near => Color.Gold,
        Reading.Danger => Color.Tomato,
        _ => Color.Silver
    };
    // Пунктир со стрелкой на почти нулевой линии роняет GDI+ (ExternalException),
    // поэтому убираем слипшиеся точки и не рисуем совсем короткий остаток пути.
    static PointF[] Drawable(PointF[] source)
    {
        var result = new List<PointF>();
        foreach (var p in source)
            if (result.Count == 0 || Math.Abs(p.X - result[^1].X) + Math.Abs(p.Y - result[^1].Y) >= .05f)
                result.Add(p);
        float length = 0;
        for (int i = 1; i < result.Count; i++)
            length += Math.Abs(result[i].X - result[i - 1].X) + Math.Abs(result[i].Y - result[i - 1].Y);
        return length >= .3f ? [.. result] : [];
    }
    void Trajectories(Graphics g)
    {
        if (On("Траектории"))
        {
            foreach (var path in Data.Paths)
            {
                if (!On(path.Planned ? "План" : "Пройденный путь")) continue;
                Color c = path.Unsafe && On("Опасные участки") ? Color.Red : path.Reverse ? Color.Orange : Color.DeepSkyBlue;
                using var pen = Stroke(c, .095f, path.Planned);
                using var shade = new SolidBrush(Color.FromArgb(54, c));
                if (On("Область кузова") && path.Envelope.Length >= 3) g.FillPolygon(shade, path.Envelope);
                var points = Drawable(path.Points);
                if (points.Length < 2) continue;
                if (On("Стрелки")) pen.EndCap = LineCap.ArrowAnchor;
                g.DrawLines(pen, points);
                if (On("Точки манёвра")) foreach (var p in new[] { points[0], points[^1] })
                { using var marker = new SolidBrush(c); g.FillEllipse(marker, p.X - .11f, p.Y - .11f, .22f, .22f); }
            }
            if (!Data.Completed && On("Конечная позиция") && Data.Finish is Body end)
            {
                using var bmp = new Bitmap(320, 160);
                using (var fg = Graphics.FromImage(bmp))
                {
                    fg.SmoothingMode = SmoothingMode.AntiAlias;
                    fg.TranslateTransform(160, 80);
                    fg.ScaleTransform(300 / (float)end.Length, 140 / (float)end.Width);
                    Fleet.Draw(fg, end with { X = 0, Y = 0, Angle = 0 }, false, false);
                }
                using var attr = new System.Drawing.Imaging.ImageAttributes();
                attr.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = .46f });
                var st = g.Save();
                g.TranslateTransform((float)end.X, (float)end.Y);
                g.RotateTransform((float)end.Angle);
                g.ScaleTransform((float)end.Length / 300, (float)end.Width / 140);
                g.DrawImage(bmp, new Rectangle(-160, -80, 320, 160), 0, 0, 320, 160, GraphicsUnit.Pixel, attr);
                g.Restore(st);
            }
        }
    }
    void Layers(Graphics g, List<(PointF, string)> labels)
    {
        if (On("Геометрия"))
        {
            using var pen = Stroke(Color.OrangeRed, .055f);
            foreach (var poly in Data.Hulls) if (poly.Length >= 3) g.DrawPolygon(pen, poly);
        }
        if (!On("Сенсоры")) return;
        if (On("Секторы") && Data.Observed != null)
        {
            using var border = Stroke(Color.FromArgb(185, 166, 224, 255), .045f, true);
            using var fog = new SolidBrush(Color.FromArgb(19, 113, 193, 245));
            foreach (var window in Data.Observed)
            {
                g.FillRectangle(fog, Rect(window));
                g.DrawRectangle(border, Rect(window));
            }
        }
        foreach (var s in Data.Sensors.Where(s => On("sensor/" + s.Id)))
        {
            var c = Signal(s.State);
            using var pen = Stroke(c, .045f, true);
            using var brush = new SolidBrush(Color.FromArgb(62, c));
            using var dot = new SolidBrush(c);
            if (On("Секторы") && s.Field.Length >= 3) g.FillPolygon(brush, s.Field);
            if (On("Лучи"))
            {
                g.DrawLine(pen, s.Origin, s.Limit);
                pen.DashStyle = DashStyle.Solid;
                if (s.Hit.HasValue) g.DrawLine(pen, s.Origin, s.Hit.Value);
            }
            g.FillEllipse(dot, s.Origin.X - .09f, s.Origin.Y - .09f, .18f, .18f);
            if (On("Точки обнаружения") && s.Hit is PointF h) g.FillEllipse(dot, h.X - .12f, h.Y - .12f, .24f, .24f);
            if (On("Расстояния") && s.Metres.HasValue) labels.Add((s.Hit ?? s.Limit, $"{s.Metres:F2} м"));
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Data == null || Width < 2 || Height < 2) return;
        double t = FrameFraction;
        if (t >= 1) previous = null;
        Body driver = previous?.Driver.Blend(Data.Driver, t) ?? Data.Driver;
        if (Follow) center = driver.Center;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(Width / 2f, Height / 2f);
        g.ScaleTransform(zoom, zoom);
        if (Vertical) g.RotateTransform(-90);
        g.TranslateTransform(-center.X, -center.Y);
        var view = View;
        street.Draw(g, Scene, view, On("Декор"), On("Тени"));
        List<(PointF pos, string text)> labels = [];
        if (Draft == null && On("Парковочные места")) Places(g, labels);
        if (Draft == null) Trajectories(g);
        var visible = RectangleF.Inflate(view, 9, 9);
        foreach (var raw in Draft ?? Data.Others.Append(driver))
        {
            var b = previous != null && before.TryGetValue(raw.Id, out var prior) ? prior.Blend(raw, t) : raw;
            if (!visible.Contains(b.Center)) continue;
            if (b.Id == "Я" || b.Id == Selected)
            {
                var st = g.Save();
                g.TranslateTransform(b.Center.X, b.Center.Y);
                g.RotateTransform((float)b.Angle);
                float w = (float)b.Length + .4f, h = (float)b.Width + .4f;
                using var ring = Theme.Round(-w / 2, -h / 2, w, h, .44f);
                using var pen = Stroke(b.Id == Selected ? Color.Gold : Theme.C(0x84cdff), .08f);
                g.DrawPath(pen, ring);
                g.Restore(st);
            }
            Fleet.Draw(g, b, On("Тени"), Seconds % 1 < .5, b.Barrier ? null : Sprites.GetValueOrDefault(b.Model));
            List<string> parts = [];
            if (On("Подписи авто")) parts.Add(b.Id);
            if (On("Габариты")) parts.Add($"{b.Length:F2} × {b.Width:F2}");
            if (On("Координаты")) parts.Add(Vertical ? $"{b.Y:F1}, {Scene.Road.Length - b.X:F1}" : $"{b.X:F1}, {b.Y:F1}");
            if (parts.Count > 0) labels.Add((b.Center, string.Join(" · ", parts)));
        }
        if (Draft == null) Layers(g, labels);
        g.ResetTransform();
        List<Rectangle> used = [];
        using var bg = new SolidBrush(Color.FromArgb(210, Theme.Ink));
        foreach (var label in labels)
        {
            var p = Screen(label.pos);
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
            var sz = TextRenderer.MeasureText(g, label.text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            sz.Width += LogicalToDeviceUnits(6);
            sz.Height = Math.Max(Font.Height, sz.Height) + LogicalToDeviceUnits(6);
            var box = new Rectangle(Point.Round(new PointF(p.X - sz.Width / 2f, p.Y - sz.Height / 2f)), sz);
            if (!ClientRectangle.Contains(box) || used.Any(r => r.IntersectsWith(box))) continue;
            used.Add(box);
            using var path = Theme.Round(box.X, box.Y, box.Width, box.Height, 6);
            g.FillPath(bg, path);
            TextRenderer.DrawText(g, label.text, Font, box, Color.White, flags);
        }
        if (On("Мини-карта") && (view.Width < Scene.Road.Length || view.Height < Scene.Across))
        {
            float k = Math.Min(Math.Min(220, Width * .45f) / Scene.Road.Length, 64f / (float)Scene.Across);
            float w = k * Scene.Road.Length, h = k * (float)Scene.Across;
            g.TranslateTransform(16, Height - h - 16);
            using var panel = Theme.Round(-6, -6, w + 12, h + 12, 7);
            g.FillPath(bg, panel);
            g.ScaleTransform(k, k);
            g.SetClip(new RectangleF(0, 0, Scene.Road.Length, (float)Scene.Across));
            foreach (var b in Draft ?? Data.Others.Append(driver))
            {
                var st = g.Save();
                g.TranslateTransform(b.Center.X, b.Center.Y);
                g.RotateTransform((float)b.Angle);
                g.FillRectangle(b.Id == "Я" ? Brushes.DeepSkyBlue : Brushes.LightGray, -(float)b.Length / 2, -(float)b.Width / 2, (float)b.Length, (float)b.Width);
                g.Restore(st);
            }
            using var pen = Stroke(Color.White, 1.6f / k);
            g.DrawRectangle(pen, view);
            g.ResetClip(); g.ResetTransform();
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { street.Dispose(); hint.Dispose(); }
        base.Dispose(disposing);
    }
}
