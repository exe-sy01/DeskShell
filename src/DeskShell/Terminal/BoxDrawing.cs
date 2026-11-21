using System.Windows;
using System.Windows.Media;

namespace DeskShell.Terminal;

/// <summary>
/// Box-drawing lines, block elements and powerline arrows drawn as shapes filling the whole cell,
/// so borders in TUIs (htop, mc, Claude Code's boxes) join up with no gaps whatever the line height.
/// </summary>
static class BoxDrawing
{
    // U+2500…U+257F: arms as 2 bits each (0 none, 1 light, 2 heavy, 3 double), left | right<<2 | up<<4 | down<<6.
    static readonly byte[] Arms = Build();

    static byte A(int l, int r, int u, int d) => (byte)(l | r << 2 | u << 4 | d << 6);

    static byte[] Build()
    {
        var a = new byte[128];
        void S(int code, int l, int r, int u, int d) => a[code - 0x2500] = A(l, r, u, d);
        S(0x2500, 1, 1, 0, 0); S(0x2501, 2, 2, 0, 0); S(0x2502, 0, 0, 1, 1); S(0x2503, 0, 0, 2, 2);
        S(0x2504, 1, 1, 0, 0); S(0x2505, 2, 2, 0, 0); S(0x2506, 0, 0, 1, 1); S(0x2507, 0, 0, 2, 2);
        S(0x2508, 1, 1, 0, 0); S(0x2509, 2, 2, 0, 0); S(0x250A, 0, 0, 1, 1); S(0x250B, 0, 0, 2, 2);
        S(0x250C, 0, 1, 0, 1); S(0x250D, 0, 2, 0, 1); S(0x250E, 0, 1, 0, 2); S(0x250F, 0, 2, 0, 2);
        S(0x2510, 1, 0, 0, 1); S(0x2511, 2, 0, 0, 1); S(0x2512, 1, 0, 0, 2); S(0x2513, 2, 0, 0, 2);
        S(0x2514, 0, 1, 1, 0); S(0x2515, 0, 2, 1, 0); S(0x2516, 0, 1, 2, 0); S(0x2517, 0, 2, 2, 0);
        S(0x2518, 1, 0, 1, 0); S(0x2519, 2, 0, 1, 0); S(0x251A, 1, 0, 2, 0); S(0x251B, 2, 0, 2, 0);
        S(0x251C, 0, 1, 1, 1); S(0x251D, 0, 2, 1, 1); S(0x251E, 0, 1, 2, 1); S(0x251F, 0, 1, 1, 2);
        S(0x2520, 0, 1, 2, 2); S(0x2521, 0, 2, 2, 1); S(0x2522, 0, 2, 1, 2); S(0x2523, 0, 2, 2, 2);
        S(0x2524, 1, 0, 1, 1); S(0x2525, 2, 0, 1, 1); S(0x2526, 1, 0, 2, 1); S(0x2527, 1, 0, 1, 2);
        S(0x2528, 1, 0, 2, 2); S(0x2529, 2, 0, 2, 1); S(0x252A, 2, 0, 1, 2); S(0x252B, 2, 0, 2, 2);
        S(0x252C, 1, 1, 0, 1); S(0x252D, 2, 1, 0, 1); S(0x252E, 1, 2, 0, 1); S(0x252F, 2, 2, 0, 1);
        S(0x2530, 1, 1, 0, 2); S(0x2531, 2, 1, 0, 2); S(0x2532, 1, 2, 0, 2); S(0x2533, 2, 2, 0, 2);
        S(0x2534, 1, 1, 1, 0); S(0x2535, 2, 1, 1, 0); S(0x2536, 1, 2, 1, 0); S(0x2537, 2, 2, 1, 0);
        S(0x2538, 1, 1, 2, 0); S(0x2539, 2, 1, 2, 0); S(0x253A, 1, 2, 2, 0); S(0x253B, 2, 2, 2, 0);
        S(0x253C, 1, 1, 1, 1); S(0x253D, 2, 1, 1, 1); S(0x253E, 1, 2, 1, 1); S(0x253F, 2, 2, 1, 1);
        S(0x2540, 1, 1, 2, 1); S(0x2541, 1, 1, 1, 2); S(0x2542, 1, 1, 2, 2); S(0x2543, 2, 1, 2, 1);
        S(0x2544, 1, 2, 2, 1); S(0x2545, 2, 1, 1, 2); S(0x2546, 1, 2, 1, 2); S(0x2547, 2, 2, 2, 1);
        S(0x2548, 2, 2, 1, 2); S(0x2549, 2, 1, 2, 2); S(0x254A, 1, 2, 2, 2); S(0x254B, 2, 2, 2, 2);
        S(0x254C, 1, 1, 0, 0); S(0x254D, 2, 2, 0, 0); S(0x254E, 0, 0, 1, 1); S(0x254F, 0, 0, 2, 2);
        S(0x2550, 3, 3, 0, 0); S(0x2551, 0, 0, 3, 3); S(0x2552, 0, 3, 0, 1); S(0x2553, 0, 1, 0, 3);
        S(0x2554, 0, 3, 0, 3); S(0x2555, 3, 0, 0, 1); S(0x2556, 1, 0, 0, 3); S(0x2557, 3, 0, 0, 3);
        S(0x2558, 0, 3, 1, 0); S(0x2559, 0, 1, 3, 0); S(0x255A, 0, 3, 3, 0); S(0x255B, 3, 0, 1, 0);
        S(0x255C, 1, 0, 3, 0); S(0x255D, 3, 0, 3, 0); S(0x255E, 0, 3, 1, 1); S(0x255F, 0, 1, 3, 3);
        S(0x2560, 0, 3, 3, 3); S(0x2561, 3, 0, 1, 1); S(0x2562, 1, 0, 3, 3); S(0x2563, 3, 0, 3, 3);
        S(0x2564, 3, 3, 0, 1); S(0x2565, 1, 1, 0, 3); S(0x2566, 3, 3, 0, 3); S(0x2567, 3, 3, 1, 0);
        S(0x2568, 1, 1, 3, 0); S(0x2569, 3, 3, 3, 0); S(0x256A, 3, 3, 1, 1); S(0x256B, 1, 1, 3, 3);
        S(0x256C, 3, 3, 3, 3);
        S(0x2574, 1, 0, 0, 0); S(0x2575, 0, 0, 1, 0); S(0x2576, 0, 1, 0, 0); S(0x2577, 0, 0, 0, 1);
        S(0x2578, 2, 0, 0, 0); S(0x2579, 0, 0, 2, 0); S(0x257A, 0, 2, 0, 0); S(0x257B, 0, 0, 0, 2);
        S(0x257C, 1, 2, 0, 0); S(0x257D, 0, 0, 1, 2); S(0x257E, 2, 1, 0, 0); S(0x257F, 0, 0, 2, 1);
        return a;
    }

    public static bool TryDraw(DrawingContext dc, int rune, double x, double y, double w, double h, Brush brush, double ppd)
    {
        if (rune is >= 0x2500 and <= 0x257F) return Lines(dc, rune, x, y, w, h, brush, ppd);
        if (rune is >= 0x2580 and <= 0x259F) return Blocks(dc, rune, x, y, w, h, brush);
        if (rune is >= 0xE0B0 and <= 0xE0B6 and not 0xE0B5) return Powerline(dc, rune, x, y, w, h, brush, ppd);
        return false;
    }

    static double Snap(double v, double ppd) => Math.Round(v * ppd) / ppd;

    static bool Lines(DrawingContext dc, int rune, double x, double y, double w, double h, Brush brush, double ppd)
    {
        var light = Math.Max(1, Math.Round(w * ppd / 8)) / ppd;
        var heavy = light * 2;
        var cx = Snap(x + w / 2 - light / 2, ppd);
        var cy = Snap(y + h / 2 - light / 2, ppd);

        if (rune is >= 0x256D and <= 0x2570)
        {
            // rounded corners
            var r = Math.Min(w, h) / 2;
            var mx = cx + light / 2;
            var my = cy + light / 2;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                var (sx, sy, ex, ey, dir) = rune switch
                {
                    0x256D => (mx, y + h, x + w, my, SweepDirection.Clockwise),
                    0x256E => (mx, y + h, x, my, SweepDirection.Counterclockwise),
                    0x256F => (mx, y, x, my, SweepDirection.Clockwise),
                    _ => (mx, y, x + w, my, SweepDirection.Counterclockwise)
                };
                var vy = sy > my ? my + r : my - r;
                var hx = ex > mx ? mx + r : mx - r;
                c.BeginFigure(new Point(sx, sy), false, false);
                c.LineTo(new Point(mx, vy), true, false);
                c.ArcTo(new Point(hx, my), new Size(r, r), 0, false, dir, true, false);
                c.LineTo(new Point(ex, ey), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, new Pen(brush, light) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat }, g);
            return true;
        }
        if (rune is >= 0x2571 and <= 0x2573)
        {
            var pen = new Pen(brush, light);
            if (rune != 0x2572) dc.DrawLine(pen, new Point(x + w, y), new Point(x, y + h));
            if (rune != 0x2571) dc.DrawLine(pen, new Point(x, y), new Point(x + w, y + h));
            return true;
        }

        var arms = Arms[rune - 0x2500];
        if (arms == 0) return false;
        int l = arms & 3, rr = arms >> 2 & 3, u = arms >> 4 & 3, d = arms >> 6 & 3;
        var gap = light; // between the two strokes of a double line

        void Horizontal(double from, double to, int kind)
        {
            if (kind == 0) return;
            if (kind == 3)
            {
                dc.DrawRectangle(brush, null, new Rect(from, cy - gap, Math.Max(0, to - from), light));
                dc.DrawRectangle(brush, null, new Rect(from, cy + gap, Math.Max(0, to - from), light));
                return;
            }
            var t = kind == 2 ? heavy : light;
            dc.DrawRectangle(brush, null, new Rect(from, Snap(y + h / 2 - t / 2, ppd), Math.Max(0, to - from), t));
        }

        void Vertical(double from, double to, int kind)
        {
            if (kind == 0) return;
            if (kind == 3)
            {
                dc.DrawRectangle(brush, null, new Rect(cx - gap, from, light, Math.Max(0, to - from)));
                dc.DrawRectangle(brush, null, new Rect(cx + gap, from, light, Math.Max(0, to - from)));
                return;
            }
            var t = kind == 2 ? heavy : light;
            dc.DrawRectangle(brush, null, new Rect(Snap(x + w / 2 - t / 2, ppd), from, t, Math.Max(0, to - from)));
        }

        // each arm runs from the edge to the centre, overlapping it so corners close
        var vExtent = Math.Max(u == 3 || d == 3 ? gap + light : 0, (u == 2 || d == 2 ? heavy : light) / 2 + light);
        var hExtent = Math.Max(l == 3 || rr == 3 ? gap + light : 0, (l == 2 || rr == 2 ? heavy : light) / 2 + light);
        Horizontal(x, cx + light / 2 + (u | d) switch { 0 => light / 2, _ => vExtent }, l);
        Horizontal(cx + light / 2 - (u | d) switch { 0 => light / 2, _ => vExtent }, x + w, rr);
        Vertical(y, cy + light / 2 + (l | rr) switch { 0 => light / 2, _ => hExtent }, u);
        Vertical(cy + light / 2 - (l | rr) switch { 0 => light / 2, _ => hExtent }, y + h, d);
        return true;
    }

    static bool Blocks(DrawingContext dc, int rune, double x, double y, double w, double h, Brush brush)
    {
        void Fill(double fx, double fy, double fw, double fh) => dc.DrawRectangle(brush, null, new Rect(x + fx * w, y + fy * h, fw * w, fh * h));

        switch (rune)
        {
            case 0x2580: Fill(0, 0, 1, 0.5); break;
            case >= 0x2581 and <= 0x2588:
                var eighths = rune - 0x2580;
                Fill(0, 1 - eighths / 8.0, 1, eighths / 8.0);
                break;
            case >= 0x2589 and <= 0x258F:
                Fill(0, 0, (0x2590 - rune) / 8.0, 1);
                break;
            case 0x2590: Fill(0.5, 0, 0.5, 1); break;
            case 0x2591:
            case 0x2592:
            case 0x2593:
                dc.PushOpacity((rune - 0x2590) * 0.25);
                Fill(0, 0, 1, 1);
                dc.Pop();
                break;
            case 0x2594: Fill(0, 0, 1, 1 / 8.0); break;
            case 0x2595: Fill(7 / 8.0, 0, 1 / 8.0, 1); break;
            default:
                // quadrants: upper-left, upper-right, lower-left, lower-right
                var q = rune switch
                {
                    0x2596 => 0b0010, 0x2597 => 0b0001, 0x2598 => 0b1000, 0x2599 => 0b1011, 0x259A => 0b1001,
                    0x259B => 0b1110, 0x259C => 0b1101, 0x259D => 0b0100, 0x259E => 0b0110, _ => 0b0111
                };
                if ((q & 8) != 0) Fill(0, 0, 0.5, 0.5);
                if ((q & 4) != 0) Fill(0.5, 0, 0.5, 0.5);
                if ((q & 2) != 0) Fill(0, 0.5, 0.5, 0.5);
                if ((q & 1) != 0) Fill(0.5, 0.5, 0.5, 0.5);
                break;
        }
        return true;
    }

    static bool Powerline(DrawingContext dc, int rune, double x, double y, double w, double h, Brush brush, double ppd)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            switch (rune)
            {
                case 0xE0B0: // solid arrow right
                    c.BeginFigure(new Point(x, y), true, true);
                    c.LineTo(new Point(x + w, y + h / 2), false, false);
                    c.LineTo(new Point(x, y + h), false, false);
                    break;
                case 0xE0B2: // solid arrow left
                    c.BeginFigure(new Point(x + w, y), true, true);
                    c.LineTo(new Point(x, y + h / 2), false, false);
                    c.LineTo(new Point(x + w, y + h), false, false);
                    break;
                case 0xE0B1: // thin arrow right
                    c.BeginFigure(new Point(x, y), false, false);
                    c.LineTo(new Point(x + w, y + h / 2), true, false);
                    c.LineTo(new Point(x, y + h), true, false);
                    break;
                case 0xE0B3: // thin arrow left
                    c.BeginFigure(new Point(x + w, y), false, false);
                    c.LineTo(new Point(x, y + h / 2), true, false);
                    c.LineTo(new Point(x + w, y + h), true, false);
                    break;
                case 0xE0B4: // round right
                    c.BeginFigure(new Point(x, y), true, true);
                    c.ArcTo(new Point(x, y + h), new Size(w, h / 2), 0, false, SweepDirection.Clockwise, false, false);
                    break;
                case 0xE0B6: // round left
                    c.BeginFigure(new Point(x + w, y), true, true);
                    c.ArcTo(new Point(x + w, y + h), new Size(w, h / 2), 0, false, SweepDirection.Counterclockwise, false, false);
                    break;
            }
        }
        g.Freeze();
        if (rune is 0xE0B1 or 0xE0B3) dc.DrawGeometry(null, new Pen(brush, Math.Max(1, Math.Round(ppd)) / ppd), g);
        else dc.DrawGeometry(brush, null, g);
        return true;
    }
}
