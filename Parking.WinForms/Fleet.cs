namespace Parking.WinForms;

internal static class Fleet
{
    internal static readonly string[] Names = ["Мопед", "Мотоцикл", "Хэтчбек", "Седан", "Универсал", "Спорткар", "Кроссовер", "Внедорожник", "Минивэн", "Пикап", "Фургон", "Грузовик", "Микроавтобус"];
    internal static readonly (double L, double W)[] Sizes = [(1.8, .7), (2.2, .8), (3.7, 1.7), (4.6, 1.8), (4.8, 1.8), (4.4, 1.9), (4.5, 1.85), (4.9, 2), (5, 2), (5.4, 2), (5.5, 2.1), (6.5, 2.3), (6.8, 2.3)];
    internal static readonly int[] Colors = [0xf2eee6, 0xc54c41, 0x35465a, 0x93a4ad, 0xe89c31, 0x317875, 0x8597bc, 0x543e49];
    internal static Body FromMap(ParkedCar c)
    {
        var b = c.Bounds;
        var pose = c.Pose ?? new TrafficPose(b.X + b.Width / 2, b.Y + b.Height / 2, b.Width, b.Height);
        int n = c.Id.Aggregate(0, (h, v) => unchecked(h * 31 + v)) & int.MaxValue;
        int model = Array.IndexOf(Sizes, (pose.Length, pose.Width));
        if (model < 0) model = pose.Length switch { < 4.15 => 2, < 4.5 => n % 2 == 0 ? 5 : 6, < 4.8 => 3, < 5 => n % 2 == 0 ? 4 : 7, _ => 8 };
        return new(c.Id, model, Colors[n % Colors.Length], pose.X, pose.Y, pose.Length, pose.Width,
            Angle: pose.HeadingDegrees, Reverse: pose.Reverse, Wheels: pose.Wheels, Brake: pose.Brake);
    }

    public static void Draw(Graphics g, Body b, bool shadow, bool blink, Image? sprite = null)
    {
        var state = g.Save();
        g.TranslateTransform((float)b.X, (float)b.Y);
        g.RotateTransform((float)b.Angle);
        g.ScaleTransform((float)b.Length / 100, (float)b.Width / 40);
        g.TranslateTransform(-50, -20);
        Color paint = Theme.C(b.Tint), dark = ControlPaint.Dark(paint, .44f), light = ControlPaint.Light(paint, .4f);
        Color black = Theme.C(0x192331), glass = Theme.C(0x364859), white = Color.WhiteSmoke;
        void Box(float x, float y, float w, float h, float r, Color color)
        {
            using var brush = new SolidBrush(color);
            using var path = Theme.Round(x, y, w, h, r);
            g.FillPath(brush, path);
        }
        void Poly(Color color, params PointF[] pts)
        {
            using var brush = new SolidBrush(color);
            g.FillPolygon(brush, pts);
        }
        void Shade(float x, float y, float w, float h, float r, Color top, Color mid, Color bottom)
        {
            using var brush = new LinearGradientBrush(new RectangleF(x, y - .2f, w, h + .4f), top, bottom, 90)
            {
                InterpolationColors = new ColorBlend { Colors = [top, mid, bottom], Positions = [0, .42f, 1] }
            };
            using var path = Theme.Round(x, y, w, h, r);
            g.FillPath(brush, path);
        }
        int m = b.Model;
        if (shadow) for (int i = 4; i >= 0; i--)
            Box(3 - i, (m < 2 ? 11 : 3) - i, 100 + 2 * i, (m < 2 ? 19 : 39) + 2 * i, 9, Color.FromArgb(25, 10, 19, 30));
        if (sprite != null) g.DrawImage(sprite, 0, 0, 100, 40);
        else if (b.Barrier)
        {
            Box(0, 0, 100, 40, 4, black);
            Box(2, 3, 96, 34, 2, Color.Orange);
            for (int i = 3; i < 88; i += 20) Poly(white, new(i, 36), new(i + 8, 36), new(i + 15, 4), new(i + 7, 4));
        }
        else if (m < 2)
        {
            Box(0, 15, 28, 10, 5, black);
            var front = g.Save();
            g.TranslateTransform(86, 20);
            g.RotateTransform((float)b.Wheels);
            Box(-13, -5, 27, 10, 5, black);
            g.Restore(front);
            Shade(10, 9, 71, 22, 10, dark, paint, dark);
            Box(15, 12, m == 0 ? 39 : 28, 16, 8, black);
            Box(68, 0, 4, 40, 2, black);
            Box(77, 14, 7, 12, 3, white);
            Box(9, 15, 4, 10, 2, Color.Red);
            if (m == 0) Box(59, 4, 7, 32, 3, light);
            else Shade(40, 8, 23, 24, 11, dark, light, dark);
            Poly(black, new(34, 17), new(42, 4), new(70, 1), new(70, 6), new(51, 11), new(51, 29), new(70, 34), new(70, 39), new(42, 36), new(34, 23));
            Shade(m == 0 ? 36 : 43, 10, 20, 20, 10, white, light, black);
        }
        else
        {
            foreach (int y in new[] { 2, 38 }) foreach (int x in new[] { 19, 81 })
            {
                var wheel = g.Save();
                g.TranslateTransform(x, y);
                if (x == 81)
                {
                    // Геометрия Аккермана: внутреннее колесо повёрнуто сильнее.
                    double tangent = Math.Tan(b.Wheels * Math.PI / 180);
                    double trackOffset = (y - 20) * b.Width / 40;
                    double angle = Math.Atan2(tangent, 1 - trackOffset * tangent / (.6 * b.Length));
                    // Рисунок нормирован на 100×40, компенсируем масштаб по осям.
                    g.ScaleTransform(1, (float)(b.Length * .4 / b.Width));
                    g.RotateTransform((float)(angle * 180 / Math.PI));
                }
                Box(-8, -2.6f, 16, 5.2f, 1, black);
                Box(-6, -1.6f, 12, .55f, .2f, Theme.C(0x536171));
                Box(-6, 1, 12, .55f, .2f, Theme.C(0x536171));
                g.Restore(wheel);
            }
            float radius = m switch { 5 => 16, 7 or 10 or 11 => 4, 2 or 6 => 11, _ => 8 };
            Shade(0, 1, 100, 38, radius, dark, paint, dark);
            Shade(1, 2, 98, 35, radius, light, paint, dark);
            float rear = m switch { 2 => 6, 3 => 16, 4 => 5, 5 => 14, 6 => 9, 7 => 8, 8 => 4, 9 => 43, 10 => 58, 11 => 69, _ => 3 };
            float nose = m switch { 2 => 81, 3 => 74, 4 => 75, 5 => 70, 6 => 77, 7 => 73, 8 => 86, 9 => 77, _ => 92 };
            float rake = m switch { 5 => 19, 11 => 6, 8 or 12 => 10, _ => 13 };
            float trunk = m switch { 3 => 13, 5 => 17, 10 or 11 => 1, _ => 6 };
            Poly(light, new(nose, 6), new(94, 8), new(96, 10), new(nose, 8));
            Poly(dark, new(nose, 34), new(94, 32), new(96, 30), new(nose, 32));
            Shade(rear, 3, nose - rear, 34, m == 5 ? 15 : 7, black, glass, black);
            if (trunk >= 6)
            {
                Poly(Theme.C(0x405669), new(rear + 1, 11), new(rear + trunk, 8), new(rear + trunk, 32), new(rear + 1, 29));
                for (int j = 12; j < 30; j += 3) Box(rear + 1, j, trunk - 1, .25f, 0, Color.FromArgb(72, white));
            }
            if (m == 3 || m == 5)
            {
                Box(5, 9, .5f, 22, 0, dark);
                Box(6, 10, .5f, 20, 0, light);
            }
            if (nose <= 81)
            {
                Poly(Color.FromArgb(40, white), new(nose + 1, 9), new(92, 11), new(95, 15), new(nose + 1, 12));
                Poly(Color.FromArgb(48, black), new(nose + 1, 30), new(92, 28), new(95, 26), new(nose + 1, 28));
                Box(94, 18, 1, 4, .5f, light);
            }
            Poly(Theme.C(0x526576), new(nose - rake, 8), new(nose - 4, 5), new(nose - 1, 12), new(nose - 1, 21), new(nose - rake, 28));
            Poly(Color.FromArgb(36, white), new(nose - rake, 14), new(nose - 2, 9), new(nose - 1, 12), new(nose - rake, 20));
            Box(nose - 2, 14, .6f, 12, 0, black);
            for (float i = nose - rake - 10; i > rear + trunk; i -= m == 12 ? 9 : 16) Box(i, 3, 1.6f, 34, 0, paint);
            Shade(rear + trunk, 7, nose - rear - trunk - rake, 26, 4, light, paint, dark);
            Box(rear + trunk + 2, 8, nose - rear - trunk - rake - 4, 1, 0, Color.FromArgb(110, white));
            foreach (int y in new[] { 0, 35 })
            {
                Box(nose - 8, y - 1, 4, 7, 2, black);
                Box(nose - 7, y, 3, 5, 1, light);
                if (m is 4 or 6 or 7 or 8) Box(rear + 9, y == 0 ? 7 : 31, nose - rear - 26, 1.7f, .7f, black);
                if (m == 5) Box(8, y + 1, 3, 5, 1, black);
                Box(nose - rake - 9, y == 0 ? 1.5f : 37, 4, .75f, .3f, light);
                if (m is 3 or 4 or 6 or 7 or 8) Box(rear + trunk, y == 0 ? 1.5f : 37, 4, .75f, .3f, light);
            }
            if (m == 5) Box(6, 3, 3, 34, 1, dark);
            if (m == 7) Shade(0, 11, 6, 18, 3, black, glass, black);
            if (m == 6 || m == 5) Box(40, 10, 15, 20, 3, glass);
            if (m == 9)
            {
                Box(3, 4, 38, 32, 2, black);
                for (int y = 7; y < 35; y += 4) Box(6, y, 31, 1, 0, glass);
            }
            if (m == 10 || m == 11)
            {
                float w = rear - 2;
                Shade(0, 0, w, 40, 2, white, m == 11 ? Theme.C(0xe4e7e8) : paint, dark);
                for (int y = 4; y < 39; y += 5) Box(4, y, w - 8, .8f, 0, Color.FromArgb(80, white));
                Box(2, 1, 1, 38, 0, glass);
            }
            if (m == 12) for (int x = 15; x < 72; x += 22) Shade(x, 12, 10, 16, 1, white, light, dark);
            Box(97, 12, 2, 16, 1, black);
            for (int j = 14; j <= 26; j += 2) Box(97, j, 2, .4f, 0, glass);
            Box(99, 16, 1, 8, 0, white);
            Box(0, 16, 2, 8, .5f, white);
            foreach (int y in new[] { 5, 28 })
            {
                Box(94, y, 4, 7, 2, Theme.C(0xe3f6ff));
                Box(95, y + 1, 2, 5, 1, Theme.C(0x98b5cb));
                Box(96, y + 1, 1, 5, .5f, white);
                Box(2, y, 3, 7, 1, b.Brake ? Color.Red : Theme.C(0x961f29));
                if (b.Brake) Box(-1, y, 7, 7, 3, Color.FromArgb(145, Color.Red));
                if (b.Reverse) Box(2, y + 2, 2, 3, 1, white);
                if (blink && (b.Signal == 2 || b.Signal == (y == 5 ? -1 : 1)))
                {
                    Box(1, y, 5, 6, 2, Color.Orange);
                    Box(94, y, 5, 6, 2, Color.Orange);
                }
            }
        }
        g.Restore(state);
    }
}
