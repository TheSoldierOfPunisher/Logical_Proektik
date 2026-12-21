namespace Parking.WinForms;

internal sealed class Street : IDisposable
{
    Bitmap? tile;
    (double, double, int, bool, bool) key;
    public void Draw(Graphics g, Scenario s, RectangleF visible, bool decor, bool shadows)
    {
        var o = s.Road;
        var next = (o.Width, o.LaneWidth, o.Rows, decor, shadows);
        float h = (float)s.Across;
        if (tile == null || key != next)
        {
            tile?.Dispose();
            key = next;
            tile = new Bitmap(960, (int)((h + 24) * 40));
            using var brush = Graphics.FromImage(tile);
            brush.SmoothingMode = SmoothingMode.AntiAlias;
            brush.ScaleTransform(40, 40);
            brush.TranslateTransform(0, 12);
            Build(brush, o, h, decor, shadows);
        }
        g.Clear(Theme.C(0x9ebd84));
        using var texture = new TextureBrush(tile, WrapMode.Tile);
        texture.TranslateTransform(0, -12);
        texture.ScaleTransform(.025f, .025f);
        g.FillRectangle(texture, visible.Left - 1, -12, visible.Width + 2, h + 24);
        using var paint = new SolidBrush(Color.FromArgb(188, 244, 244, 229));
        for (float y = .25f; y < o.Width - .2; y += .75f) g.FillRectangle(paint, o.Length - 3.6f, y, 3, .39f);
        using var edge = new Pen(Color.FromArgb(170, Color.White), .08f) { DashPattern = [4, 4] };
        foreach (float x in new[] { 0, o.Length }) g.DrawLine(edge, x, 0, x, h);
    }
    static void Build(Graphics g, RoadOptions o, float h, bool decor, bool shadows)
    {
        var random = new Random(132);
        void Rect(int c, float x, float y, float w, float height)
        {
            using var b = new SolidBrush(Theme.C(c));
            g.FillRectangle(b, x, y, w, height);
        }
        void Disk(int c, float x, float y, float r)
        {
            using var b = new SolidBrush(Theme.C(c));
            g.FillEllipse(b, x - r, y - r, 2 * r, 2 * r);
        }
        void Shadow(float x, float y, float w, float height, bool oval = false)
        {
            if (!shadows) return;
            using var b = new SolidBrush(Color.FromArgb(56, 24, 35, 38));
            if (oval) g.FillEllipse(b, x + .32f, y + .36f, w, height);
            else g.FillRectangle(b, x + .24f, y + .29f, w, height);
        }
        float road = (float)o.Width;
        g.Clear(Theme.C(0x9ebd84));
        Rect(0x555e65, 0, 0, 24, h);
        Rect(0x626c74, 0, road, 24, h - road);
        using (var speck = new SolidBrush(Color.FromArgb(27, Color.White)))
        using (var grain = new SolidBrush(Color.FromArgb(33, Color.Black)))
            for (int i = 0; i < 22000; i++) g.FillRectangle(i % 2 == 0 ? speck : grain, random.NextSingle() * 24, random.NextSingle() * h, .034f, .028f);
        if (TravelLanes.TwoWay(o.Width))
            for (int i = 0; i < 24; i += 4) Rect(0xecebdd, i, road / 2 - .055f, 2, .11f);
        for (int r = 0; r < o.Rows; r++)
        {
            float y = road + (float)o.LaneWidth * r;
            for (int x = 0; x < 24; x++) Rect(0xd5dad7, x, y, .63f, .07f);
        }
        foreach (bool bottom in new[] { false, true })
        {
            float y = bottom ? h : 0;
            float Y(float d) => y + (bottom ? d : -d);
            Rect(0xb9b9ae, 0, bottom ? h : -4, 24, 4);
            for (int i = 0; i < 24; i++) for (int j = 0; j < 4; j++)
                Rect(random.Next(2) == 0 ? 0xdad7ce : 0xd5d3ca, i, Y(j + (bottom ? 0 : 1)), .98f, .98f);
            Rect(0x41494d, 0, bottom ? h - .13f : 0, 24, .13f);
            for (int i = 0; i < 24; i++) Rect(0xf1eddd, i, bottom ? h : -.22f, .97f, .22f);
            if (!decor) continue;
            float roof = bottom ? h + 5.9f : -12;
            Shadow(1, roof, 14, 6);
            Rect(0x948e83, 1, roof, 14, 6);
            Rect(0xe9e5d7, 1.1f, roof + .1f, 13.8f, 5.8f);
            Rect(0xb8b6ae, 1.35f, roof + .35f, 13.3f, 5.3f);
            for (int i = 2; i < 14; i += 4)
            {
                Shadow(i, roof + 2, 2, 1.6f);
                Rect(0xe5e4dc, i, roof + 2, 2, 1.6f);
                Disk(0x888f8c, i + 1, roof + 2.8f, .62f);
                Disk(0xbac0bc, i + 1, roof + 2.8f, .36f);
            }
            for (int i = 0; i < 24; i++)
            {
                float hedge = Y(4.7f);
                Rect(0x648756, i, hedge - .38f, 1, .76f);
                for (int n = 0; n < 12; n++)
                    Disk(n % 3 == 0 ? 0x739650 : 0x84a861, i + random.NextSingle(), hedge + random.NextSingle() * .6f - .38f, .17f);
            }
            for (float i = 9; i <= 13; i += 1)
            {
                Disk(0x424e56, i, Y(.46f), .11f);
                Disk(0xe9e4d7, i, Y(.46f), .065f);
            }
            Rect(0x69757a, 0, Y(.45f), 2, .09f);
            for (int j = 0; j < 3; j++) Disk(0x515e61, j, Y(.45f), .1f);
            Shadow(12.8f, Y(3), 2, .62f);
            for (int j = 0; j < 4; j++) Rect(0xa9754c, 12.8f, Y(3) + j * .16f, 2, .13f);
            foreach (float x in new[] { 4, 17, 22 })
            {
                float cy = Y(x == 22 ? 4.7f : 2.1f);
                float r = x == 22 ? 1.42f : 1.75f;
                Shadow(x - r, cy - r, 2 * r, 2 * r, true);
                Disk(0x426e4a, x, cy, r * .9f);
                for (int i = 0; i < 100; i++)
                {
                    float a = random.NextSingle() * 6.28f, d = random.NextSingle() * r * .81f;
                    float dx = d * MathF.Cos(a), dy = d * MathF.Sin(a);
                    Disk(dx + dy > .45 ? 0x4a794b : i % 3 == 0 ? 0x82aa56 : 0x699649, x + dx, cy + dy, .14f + random.NextSingle() * .29f);
                }
            }
            Disk(0x424e56, 19, Y(.52f), .19f);
            Rect(0x56656e, 19, Y(.52f), 1, .09f);
            Rect(0xfff6d2, 19.65f, Y(.52f) - .09f, .53f, .25f);
            if (bottom)
            {
                Rect(0xffffff, 6.4f, h + .46f, .92f, .95f);
                Rect(0x2466bd, 6.45f, h + .51f, .82f, .85f);
                Theme.ParkingMark(g, new RectangleF(6.45f, h + .51f, .82f, .85f), .64f);
            }
        }
    }
    public void Dispose() => tile?.Dispose();
}
