using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DeskShell.Terminal;

/// <summary>The colours a terminal draws with: the theme's background and text, and 16 ANSI colours to suit it.</summary>
public sealed class TerminalPalette
{
    public Color Foreground, Background, Cursor, Selection, Match;
    public readonly Color[] Ansi = new Color[256];
    public bool IsLight;

    public static TerminalPalette FromTheme()
    {
        var t = ThemeManager.Current;
        var p = new TerminalPalette { IsLight = t.IsLight, Background = t.Background, Cursor = t.Accent };
        p.Foreground = ThemePalette.Mix(t.Text, t.Background, 0.1);
        p.Selection = t.Accent with { A = 0x66 };
        p.Match = t.Accent with { A = 0x33 };
        uint[] dark = [0x3A3A3A, 0xF0525F, 0x8CD17D, 0xE5C07B, 0x5AA9F2, 0xC678DD, 0x4EC9C2, 0xD0D0D0,
                       0x707070, 0xFF6E78, 0xA6E08F, 0xF5D58F, 0x7DBDFF, 0xDE97F0, 0x6FE3DB, 0xFFFFFF];
        uint[] light = [0x383A42, 0xD0313E, 0x3E8F2E, 0xA86F00, 0x1F6FD1, 0xA63BC0, 0x0E8A85, 0x8A8A8A,
                        0x6E6E6E, 0xE45649, 0x50A14F, 0xC18401, 0x4078F2, 0xA626A4, 0x0184BC, 0x2B2B2B];
        var basic = t.IsLight ? light : dark;
        for (var i = 0; i < 16; i++) p.Ansi[i] = Color.FromRgb((byte)(basic[i] >> 16), (byte)(basic[i] >> 8), (byte)basic[i]);
        // 6×6×6 cube, then 24 greys
        byte[] steps = [0, 95, 135, 175, 215, 255];
        for (var i = 0; i < 216; i++) p.Ansi[16 + i] = Color.FromRgb(steps[i / 36], steps[i / 6 % 6], steps[i % 6]);
        for (var i = 0; i < 24; i++)
        {
            var v = (byte)(8 + i * 10);
            p.Ansi[232 + i] = Color.FromRgb(v, v, v);
        }
        return p;
    }
}

/// <summary>
/// Draws a <see cref="VtTerminal"/> (one DrawingVisual per row, GlyphRuns for the text, redrawn only
/// when a row changes) and turns keys, the mouse and the clipboard into input for its shell.
/// </summary>
public sealed class TerminalView : FrameworkElement
{
    static readonly Thickness Pad = new(12, 8, 6, 6);

    readonly VisualCollection _visuals;
    readonly List<DrawingVisual> _rows = new();
    readonly List<Stamp> _stamps = new();
    readonly DrawingVisual _cursor = new();
    readonly DispatcherTimer _blink, _fit;
    TerminalSession? _session;
    bool _started;

    // font
    double _fontSize = 14;
    GlyphTypeface _regular = null!, _italic = null!;
    /// <summary>Bold is drawn twice, a device pixel apart: WPF's bold simulation breaks variable fonts like Cascadia's.</summary>
    double _boldShift;
    Typeface _fallbackFace = null!;
    double _cellW, _cellH, _baseline, _ppd = 1;
    int _metricsGen;

    // colours
    TerminalPalette _palette = TerminalPalette.FromTheme();
    readonly Dictionary<uint, SolidColorBrush> _brushes = new();

    // view state
    int _offset; // lines scrolled up from the bottom
    long _lastScrolled;
    bool _lastAlt;
    int _frameRequested, _pendingOutput;
    bool _blinkOn = true;
    bool _subscribed;
    TimeSpan _lastFrameTime;
    long _lastDraw;

    // selection, in absolute line numbers (line index + lines dropped so far)
    (long Line, int Col)? _selAnchor, _selEnd;
    bool _selecting;
    int _selectMode; // 1 chars, 2 words, 3 lines

    // find
    string _find = "";

    public TerminalView()
    {
        _visuals = new VisualCollection(this);
        _visuals.Add(_cursor);
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Cursor = Cursors.IBeam;
        SnapsToDevicePixels = true;
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
        TextOptions.SetTextHintingMode(this, TextHintingMode.Fixed);
        InputMethod.SetIsInputMethodEnabled(this, true);
        _blink = new DispatcherTimer(TimeSpan.FromMilliseconds(530), DispatcherPriority.Background, (_, _) =>
        {
            _blinkOn = !_blinkOn;
            RequestFrame();
        }, Dispatcher) { IsEnabled = false };
        // While a window is being dragged bigger or smaller, the shell is told the size when it settles
        // (re-flowing a long scrollback at every step would lag).
        _fit = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (_, _) =>
        {
            _fit!.Stop();
            FitGrid();
        }, Dispatcher) { IsEnabled = false };
        LoadFont();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) return;
            FitGrid();
            InvalidateAll();
        };
        Unloaded += (_, _) => Unsubscribe();
    }

    public TerminalSession? Session => _session;

    /// <summary>Zoom: Ctrl+plus/minus and Ctrl+wheel.</summary>
    public double FontSize
    {
        get => _fontSize;
        set
        {
            value = Math.Clamp(Math.Round(value * 2) / 2, 7, 40);
            if (value == _fontSize) return;
            _fontSize = value;
            LoadFont();
            FitGrid();
            InvalidateAll();
            ZoomChanged?.Invoke();
        }
    }

    public event Action? ZoomChanged;
    /// <summary>The scrollback or the view's place in it changed (for the scrollbar).</summary>
    public event Action? ScrollChanged;

    public int ScrollbackCount { get; private set; }
    public int Offset => _offset;
    public int VisibleRows => _rows.Count;

    /// <summary>Shows <paramref name="session"/>; it starts once the view knows its size, so the shell starts at the right size.</summary>
    public void Attach(TerminalSession session)
    {
        _session = session;
        session.Output += OnOutput;
        session.Term.Bell += () => { };
        if (ActualWidth > 0) FitGrid();
    }

    public void ApplyTheme()
    {
        _palette = TerminalPalette.FromTheme();
        _brushes.Clear();
        InvalidateAll();
    }

    // ---------- font and grid ----------

    void LoadFont()
    {
        _ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var family = new FontFamily("Cascadia Mono");
        if (!new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var regular))
        {
            family = new FontFamily("Consolas");
            new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out regular);
        }
        _regular = regular!;
        _italic = Simulated(StyleSimulations.ItalicSimulation, family, FontStyles.Italic, FontWeights.Normal);
        _boldShift = Math.Max(1, Math.Round(_fontSize / 16 * _ppd)) / _ppd;
        // characters the font lacks (emoji, CJK, symbols) come from Windows' font fallback
        _fallbackFace = new Typeface(new FontFamily(family.Source + ", Segoe UI Emoji, Segoe UI Symbol, Segoe Fluent Icons, Microsoft YaHei UI, Yu Gothic UI, Malgun Gothic"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        var zero = _regular.CharacterToGlyphMap.TryGetValue('0', out var g) ? _regular.AdvanceWidths[g] : 0.6;
        _cellW = Math.Max(1, Math.Round(zero * _fontSize * _ppd)) / _ppd;
        var height = _regular.Height * _fontSize;
        _cellH = Math.Ceiling(height * 1.08 * _ppd) / _ppd;
        _baseline = Math.Round((_regular.Baseline * _fontSize + (_cellH - height) / 2) * _ppd) / _ppd;
        _metricsGen++;
    }

    GlyphTypeface Simulated(StyleSimulations simulation, FontFamily family, FontStyle style, FontWeight weight)
    {
        if (new Typeface(family, style, weight, FontStretches.Normal).TryGetGlyphTypeface(out var real) && real.StyleSimulations == StyleSimulations.None
            && real.FontUri != _regular.FontUri)
            return real;
        try
        {
            return new GlyphTypeface(_regular.FontUri, simulation);
        }
        catch
        {
            return _regular;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        LoadFont();
        FitGrid();
        InvalidateAll();
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width,
        double.IsInfinity(availableSize.Height) ? 500 : availableSize.Height);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (!_started)
        {
            FitGrid();
            return;
        }
        _fit.Stop();
        _fit.Start();
    }

    /// <summary>The grid that fits the view: tells the shell (which re-flows) and starts it the first time.</summary>
    void FitGrid()
    {
        if (_session == null || ActualWidth < 1 || ActualHeight < 1 || !IsVisible && _started) return;
        var cols = Math.Max(10, (int)((ActualWidth - Pad.Left - Pad.Right) / _cellW));
        var rows = Math.Max(3, (int)((ActualHeight - Pad.Top - Pad.Bottom) / _cellH));
        bool same;
        lock (_session.Term.Gate) same = cols == _session.Term.Cols && rows == _session.Term.Rows;
        if (same && _started) return;
        _session.Resize(cols, rows);
        if (!_started)
        {
            _started = true;
            _session.Start();
        }
        ClearSelection();
        InvalidateAll();
    }

    // ---------- drawing ----------

    struct Stamp
    {
        public Line? Line;
        public int Version, SelFrom, SelTo, Gen, FindHash;
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override void OnRender(DrawingContext dc)
    {
        // the gutter around the grid, in the terminal's background
        dc.DrawRectangle(Brush(_palette.Background), null, new Rect(RenderSize));
    }

    void OnOutput()
    {
        Interlocked.Exchange(ref _pendingOutput, 1);
        if (Interlocked.Exchange(ref _frameRequested, 1) == 0) Dispatcher.BeginInvoke(RequestFrame, DispatcherPriority.Normal);
    }

    void RequestFrame()
    {
        if (_subscribed) return;
        _subscribed = true;
        CompositionTarget.Rendering += OnRendering;
    }

    void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    void OnRendering(object? sender, EventArgs e)
    {
        // At most one draw per screen refresh (~60 a second), however fast output arrives: WPF
        // raises Rendering more than once a frame, and every chunk of output asks for a frame.
        var time = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        if (time == _lastFrameTime) return;
        _lastFrameTime = time;
        var now = Environment.TickCount64;
        if (now - _lastDraw < 15) return;
        _lastDraw = now;
        Unsubscribe();
        Interlocked.Exchange(ref _frameRequested, 0);
        if (!IsVisible) return;
        if (Interlocked.Exchange(ref _pendingOutput, 0) == 1) _blinkOn = true;
        Draw();
    }

    /// <summary>Everything is drawn again on the next frame (theme, zoom, resize).</summary>
    public void InvalidateAll()
    {
        for (var i = 0; i < _stamps.Count; i++) _stamps[i] = default;
        _metricsGen++;
        InvalidateVisual();
        RequestFrame();
    }

#if DEBUG || SELFTEST
    internal static double MaxDrawMs, MaxLockWaitMs;
    internal static int Draws;
#endif

    void Draw()
    {
        if (_session == null) return;
        var term = _session.Term;
#if DEBUG || SELFTEST
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
#endif
        lock (term.Gate)
        {
#if DEBUG || SELFTEST
            MaxLockWaitMs = Math.Max(MaxLockWaitMs, watch.Elapsed.TotalMilliseconds);
#endif
            // keep the view on the same text while scrolled back, as output pushes lines up
            var scrolled = term.LinesScrolled;
            if (_offset > 0) _offset += (int)(scrolled - _lastScrolled);
            _lastScrolled = scrolled;
            if (term.AltScreen != _lastAlt)
            {
                _lastAlt = term.AltScreen;
                _offset = 0;
                ClearSelection();
            }
            _offset = Math.Clamp(_offset, 0, term.ScrollbackCount);
            ScrollbackCount = term.ScrollbackCount;

            var rows = term.Rows;
            while (_rows.Count < rows)
            {
                var v = new DrawingVisual();
                _rows.Add(v);
                _stamps.Add(default);
                _visuals.Insert(_visuals.Count - 1, v);
            }
            while (_rows.Count > rows)
            {
                _visuals.Remove(_rows[^1]);
                _rows.RemoveAt(_rows.Count - 1);
                _stamps.RemoveAt(_stamps.Count - 1);
            }

            var top = term.ScrollbackCount - _offset;
            var (selStart, selEnd) = OrderedSelection();
            var findHash = _find.Length == 0 ? 0 : _find.GetHashCode();
            var dropped = term.AltScreen ? 0 : term.LinesDropped;
            for (var r = 0; r < rows; r++)
            {
                var index = top + r;
                var line = index < term.LineCount ? term.LineAt(index) : null;
                var abs = dropped + index;
                int selFrom = -1, selTo = -1;
                if (selStart.HasValue && abs >= selStart.Value.Line && abs <= selEnd!.Value.Line)
                {
                    selFrom = abs == selStart.Value.Line ? selStart.Value.Col : 0;
                    selTo = abs == selEnd.Value.Line ? selEnd.Value.Col : int.MaxValue;
                }
                var stamp = new Stamp { Line = line, Version = line?.Version ?? 0, SelFrom = selFrom, SelTo = selTo, Gen = _metricsGen, FindHash = findHash };
                var old = _stamps[r];
                if (old.Line == stamp.Line && old.Version == stamp.Version && old.SelFrom == selFrom && old.SelTo == selTo && old.Gen == stamp.Gen && old.FindHash == findHash)
                    continue;
                _stamps[r] = stamp;
                var visual = _rows[r];
                visual.Offset = new Vector(Pad.Left, Pad.Top + r * _cellH);
                using var dc = visual.RenderOpen();
                DrawRow(dc, line, term.Cols, selFrom, selTo);
            }
            DrawCursor(term, top);
        }
        ScrollChanged?.Invoke();
#if DEBUG || SELFTEST
        }
        finally
        {
            MaxDrawMs = Math.Max(MaxDrawMs, watch.Elapsed.TotalMilliseconds);
            Draws++;
        }
#endif
    }

    Brush Brush(Color c)
    {
        var key = (uint)(c.A << 24 | c.R << 16 | c.G << 8 | c.B);
        if (!_brushes.TryGetValue(key, out var brush))
        {
            if (_brushes.Count > 512) _brushes.Clear();
            brush = new SolidColorBrush(c);
            brush.Freeze();
            _brushes[key] = brush;
        }
        return brush;
    }

    Color Resolve(int color, bool foreground, bool bold)
    {
        switch (color & CellColor.KindMask)
        {
            case CellColor.Indexed:
                var i = color & 0xFF;
                if (foreground && bold && i < 8) i += 8;
                return _palette.Ansi[i];
            case CellColor.Rgb:
                return Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color);
            default:
                return foreground ? _palette.Foreground : _palette.Background;
        }
    }

    (Color Fg, Color Bg) CellColors(in Cell c)
    {
        var bold = (c.Flags & CellFlags.Bold) != 0;
        var fg = Resolve(c.Fg, true, bold);
        var bg = Resolve(c.Bg, false, false);
        if ((c.Flags & CellFlags.Inverse) != 0) (fg, bg) = (bg, fg);
        if ((c.Flags & CellFlags.Faint) != 0) fg = ThemePalette.Mix(fg, bg, 0.45);
        if ((c.Flags & CellFlags.Hidden) != 0) fg = bg;
        return (fg, bg);
    }

    void DrawRow(DrawingContext dc, Line? line, int cols, int selFrom, int selTo)
    {
        var width = cols * _cellW;
        dc.DrawRectangle(Brush(_palette.Background), null, new Rect(0, 0, width + Pad.Right, _cellH));
        if (line == null) return;

        // backgrounds, in runs of one colour
        var runStart = 0;
        var runColor = _palette.Background;
        for (var x = 0; x <= cols; x++)
        {
            var color = x < cols ? CellColors(line[x]).Bg : _palette.Background;
            if (x < cols && color == runColor) continue;
            if (runColor != _palette.Background && x > runStart)
                dc.DrawRectangle(Brush(runColor), null, new Rect(runStart * _cellW, 0, (x - runStart) * _cellW, _cellH));
            runStart = x;
            runColor = color;
        }

        // find matches, then the selection
        if (_find.Length > 0)
        {
            var text = SearchText(line, cols);
            for (var at = text.IndexOf(_find, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(_find, at + 1, StringComparison.OrdinalIgnoreCase))
                dc.DrawRectangle(Brush(_palette.Match), null, new Rect(at * _cellW, 0, _find.Length * _cellW, _cellH));
        }
        if (selFrom >= 0)
        {
            var to = Math.Min(selTo, cols - 1);
            if (to >= selFrom) dc.DrawRectangle(Brush(_palette.Selection), null, new Rect(selFrom * _cellW, 0, (to - selFrom + 1) * _cellW, _cellH));
        }

        // text, in runs of one look
        var glyphs = new List<ushort>(cols);
        var advances = new List<double>(cols);
        var start = 0;
        var next = 0;
        GlyphTypeface? face = null;
        var runFg = default(Color);
        var runBold = false;

        void Flush(DrawingContext d)
        {
            if (glyphs.Count == 0) return;
            var glyphArray = glyphs.ToArray();
            var advanceArray = advances.ToArray();
            var run = new GlyphRun(face!, 0, false, _fontSize, (float)_ppd, glyphArray, new Point(start * _cellW, _baseline), advanceArray,
                null, null, null, null, null, null);
            d.DrawGlyphRun(Brush(runFg), run);
            if (runBold)
            {
                var again = new GlyphRun(face!, 0, false, _fontSize, (float)_ppd, glyphArray, new Point(start * _cellW + _boldShift, _baseline), advanceArray,
                    null, null, null, null, null, null);
                d.DrawGlyphRun(Brush(runFg), again);
            }
            glyphs.Clear();
            advances.Clear();
        }

        for (var x = 0; x < cols; x++)
        {
            var c = line[x];
            if ((c.Flags & CellFlags.WideTail) != 0) continue;
            var (fg, _) = CellColors(c);
            var span = (c.Flags & CellFlags.Wide) != 0 ? 2 : 1;
            if ((c.Flags & (CellFlags.Underline | CellFlags.DoubleUnderline | CellFlags.Strike)) != 0) DrawLines(dc, c.Flags, fg, x, span);
            if (c.Rune is 0 or ' ' || (c.Flags & CellFlags.Hidden) != 0)
            {
                Flush(dc);
                continue;
            }
            if (BoxDrawing.TryDraw(dc, c.Rune, x * _cellW, 0, _cellW * span, _cellH, Brush(fg), _ppd))
            {
                Flush(dc);
                continue;
            }
            var bold = (c.Flags & CellFlags.Bold) != 0;
            var italic = (c.Flags & CellFlags.Italic) != 0;
            var f = italic ? _italic : _regular;
            if (!f.CharacterToGlyphMap.TryGetValue(c.Rune, out var glyph))
            {
                Flush(dc);
                DrawFallback(dc, c.Rune, x, span, fg);
                continue;
            }
            if (glyphs.Count > 0 && (face != f || runFg != fg || runBold != bold || x != next)) Flush(dc);
            if (glyphs.Count == 0)
            {
                start = x;
                face = f;
                runFg = fg;
                runBold = bold;
            }
            glyphs.Add(glyph);
            advances.Add(span * _cellW);
            next = x + span;
        }
        Flush(dc);
    }

    void DrawLines(DrawingContext dc, CellFlags flags, Color fg, int x, int span)
    {
        var thickness = Math.Max(1, Math.Round(_fontSize / 14 * _ppd)) / _ppd;
        var left = x * _cellW;
        var w = span * _cellW;
        var brush = Brush(fg);
        if ((flags & CellFlags.Underline) != 0) dc.DrawRectangle(brush, null, new Rect(left, Math.Min(_cellH - thickness, _baseline + 2 * thickness), w, thickness));
        if ((flags & CellFlags.DoubleUnderline) != 0)
        {
            dc.DrawRectangle(brush, null, new Rect(left, Math.Min(_cellH - 3 * thickness, _baseline + thickness), w, thickness));
            dc.DrawRectangle(brush, null, new Rect(left, Math.Min(_cellH - thickness, _baseline + 3 * thickness), w, thickness));
        }
        if ((flags & CellFlags.Strike) != 0) dc.DrawRectangle(brush, null, new Rect(left, Math.Round(_baseline * 0.62 * _ppd) / _ppd, w, thickness));
    }

    void DrawFallback(DrawingContext dc, int rune, int x, int span, Color fg)
    {
        var text = new FormattedText(char.ConvertFromUtf32(rune), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _fallbackFace, _fontSize, Brush(fg), _ppd);
        // shrink anything wider than its cells
        var scale = Math.Min(1, span * _cellW / Math.Max(1, text.WidthIncludingTrailingWhitespace));
        if (scale < 1) text.SetFontSize(_fontSize * scale);
        dc.DrawText(text, new Point(x * _cellW + (span * _cellW - text.WidthIncludingTrailingWhitespace) / 2, _baseline - text.Baseline));
    }

    void DrawCursor(VtTerminal term, int top)
    {
        using var dc = _cursor.RenderOpen();
        var row = term.ScrollbackCount + term.CursorY - top;
        if (!term.CursorVisible || row < 0 || row >= term.Rows || _session!.HasExited) return;
        var focused = IsKeyboardFocusWithin && Window.GetWindow(this)?.IsActive == true;
        if (focused && !_blinkOn) return;
        var x = term.CursorX;
        var line = term.LineAt(term.ScrollbackCount + term.CursorY);
        var cell = line[x];
        var span = (cell.Flags & CellFlags.Wide) != 0 ? 2 : 1;
        var rect = new Rect(Pad.Left + x * _cellW, Pad.Top + row * _cellH, span * _cellW, _cellH);
        var brush = Brush(_palette.Cursor);
        var thin = Math.Max(2, Math.Round(2 * _ppd)) / _ppd;
        if (!focused)
        {
            dc.DrawRectangle(null, new Pen(brush, 1 / _ppd), new Rect(rect.X + 0.5 / _ppd, rect.Y + 0.5 / _ppd, rect.Width - 1 / _ppd, rect.Height - 1 / _ppd));
            return;
        }
        switch (term.CursorShape)
        {
            case 3:
            case 4:
                dc.DrawRectangle(brush, null, new Rect(rect.X, rect.Bottom - thin, rect.Width, thin));
                break;
            case 5:
            case 6:
                dc.DrawRectangle(brush, null, new Rect(rect.X, rect.Y, thin, rect.Height));
                break;
            default:
                dc.DrawRectangle(brush, null, rect);
                if (cell.Rune is not (0 or ' ') && _regular.CharacterToGlyphMap.TryGetValue(cell.Rune, out var glyph))
                {
                    var run = new GlyphRun(_regular, 0, false, _fontSize, (float)_ppd, [glyph], new Point(rect.X, rect.Y + _baseline), [span * _cellW],
                        null, null, null, null, null, null);
                    dc.DrawGlyphRun(Brush(_palette.Background), run);
                }
                break;
        }
    }

    // ---------- focus and blinking ----------

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        _blinkOn = true;
        _blink.Start();
        if (_session?.Term.FocusEvents == true) _session.Send("\x1b[I");
        RequestFrame();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _blink.Stop();
        if (_session?.Term.FocusEvents == true) _session.Send("\x1b[O");
        RequestFrame();
    }

    /// <summary>The window was (de)activated: the cursor shows it.</summary>
    public void WindowActivationChanged(bool active)
    {
        if (active && IsKeyboardFocusWithin) _blink.Start();
        else _blink.Stop();
        _blinkOn = true;
        RequestFrame();
    }

    // ---------- scrolling ----------

    public void ScrollTo(int offset)
    {
        var clamped = Math.Clamp(offset, 0, ScrollbackCount);
        if (clamped == _offset) return;
        _offset = clamped;
        RequestFrame();
    }

    public void ScrollBy(int lines) => ScrollTo(_offset + lines);

    // ---------- keyboard ----------

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _session == null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var ctrl = mods.HasFlag(ModifierKeys.Control);
        var shift = mods.HasFlag(ModifierKeys.Shift);
        var alt = mods.HasFlag(ModifierKeys.Alt);

        // Windows' own: close the window, the window menu
        if (alt && !ctrl && key is Key.F4 or Key.Space) return;

        // DeskShell's own keys
        if (ctrl && !alt)
        {
            switch (key)
            {
                case Key.C when shift || HasSelection:
                    Copy();
                    e.Handled = true;
                    return;
                case Key.V:
                    Paste();
                    e.Handled = true;
                    return;
                case Key.OemPlus or Key.Add:
                    FontSize += 1;
                    e.Handled = true;
                    return;
                case Key.OemMinus or Key.Subtract:
                    FontSize -= 1;
                    e.Handled = true;
                    return;
                case Key.D0 or Key.NumPad0:
                    FontSize = 14;
                    e.Handled = true;
                    return;
            }
        }
        if (shift && !ctrl && !alt)
        {
            switch (key)
            {
                case Key.PageUp:
                    ScrollBy(Math.Max(1, _rows.Count - 1));
                    e.Handled = true;
                    return;
                case Key.PageDown:
                    ScrollBy(-Math.Max(1, _rows.Count - 1));
                    e.Handled = true;
                    return;
            }
        }
        if (ctrl && shift && key is Key.Home or Key.End)
        {
            ScrollTo(key == Key.Home ? ScrollbackCount : 0);
            e.Handled = true;
            return;
        }

        var sequence = Encode(key, ctrl, shift, alt);
        if (sequence == null) return;
        e.Handled = true;
        SendInput(sequence);
    }

    string? Encode(Key key, bool ctrl, bool shift, bool alt)
    {
        var term = _session!.Term;
        var m = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);

        string Cursor(char final) => m == 1 ? (term.CursorKeysApp ? "\x1bO" : "\x1b[") + final : $"\x1b[1;{m}{final}";
        string Tilde(int code) => m == 1 ? $"\x1b[{code}~" : $"\x1b[{code};{m}~";
        string Function(char final) => m == 1 ? "\x1bO" + final : $"\x1b[1;{m}{final}";

        switch (key)
        {
            case Key.Up: return Cursor('A');
            case Key.Down: return Cursor('B');
            case Key.Right: return Cursor('C');
            case Key.Left: return Cursor('D');
            case Key.Home: return Cursor('H');
            case Key.End: return Cursor('F');
            case Key.Insert: return Tilde(2);
            case Key.Delete: return Tilde(3);
            case Key.PageUp: return Tilde(5);
            case Key.PageDown: return Tilde(6);
            case Key.F1: return Function('P');
            case Key.F2: return Function('Q');
            case Key.F3: return Function('R');
            case Key.F4: return Function('S');
            case Key.F5: return Tilde(15);
            case Key.F6: return Tilde(17);
            case Key.F7: return Tilde(18);
            case Key.F8: return Tilde(19);
            case Key.F9: return Tilde(20);
            case Key.F10: return Tilde(21);
            case Key.F11: return Tilde(23);
            case Key.F12: return Tilde(24);
            case Key.Enter: return alt ? "\x1b\r" : "\r";
            case Key.Escape: return "\x1b";
            case Key.Tab when !ctrl: return shift ? "\x1b[Z" : "\t";
            case Key.Back: return ctrl ? "\x08" : alt ? "\x1b\x7f" : "\x7f";
        }

        // Ctrl+key: control characters. Ctrl+Alt together is AltGr on many layouts, so that's left
        // to type its character.
        if (!ctrl || alt) return null;
        if (key is >= Key.A and <= Key.Z) return ((char)(key - Key.A + 1)).ToString();
        return key switch
        {
            Key.Space or Key.D2 => "\0",
            Key.OemOpenBrackets => "\x1b",
            Key.Oem5 => "\x1c",
            Key.OemCloseBrackets => "\x1d",
            Key.D6 => "\x1e",
            Key.Oem2 => "\x1f",
            _ => null
        };
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (_session == null) return;
        if (!string.IsNullOrEmpty(e.Text)) SendInput(e.Text);
        else if (!string.IsNullOrEmpty(e.SystemText)) SendInput("\x1b" + e.SystemText);
        else if (!string.IsNullOrEmpty(e.ControlText)) SendInput(e.ControlText);
        e.Handled = true;
    }

    /// <summary>Typing goes to the shell, back at the bottom of the scrollback.</summary>
    void SendInput(string text)
    {
        if (_session == null) return;
        ClearSelection();
        ScrollTo(0);
        _blinkOn = true;
        _session.Send(text);
        RequestFrame();
    }

    // ---------- clipboard ----------

    public bool HasSelection => _selAnchor.HasValue && _selEnd.HasValue && _selAnchor != _selEnd;

    public void Copy()
    {
        var text = SelectedText();
        ClearSelection();
        if (string.IsNullOrEmpty(text)) return;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                Thread.Sleep(30); // someone else has the clipboard open
            }
        }
    }

    public void Paste()
    {
        string text;
        try
        {
            if (!Clipboard.ContainsText()) return;
            text = Clipboard.GetText();
        }
        catch (Exception ex)
        {
            Log.Error("Terminal: couldn't read the clipboard", ex);
            return;
        }
        PasteText(text);
    }

    void PasteText(string text)
    {
        if (text.Length == 0 || _session == null) return;
        // Enter is \r to a terminal
        text = text.Replace("\r\n", "\r").Replace('\n', '\r');
        if (_session.Term.BracketedPaste) text = "\x1b[200~" + text.Replace("\x1b", "") + "\x1b[201~";
        SendInput(text);
    }

    // ---------- selection ----------

    public void ClearSelection()
    {
        if (_selAnchor == null && _selEnd == null) return;
        _selAnchor = _selEnd = null;
        RequestFrame();
    }

    ((long Line, int Col)? Start, (long Line, int Col)? End) OrderedSelection()
    {
        if (_selAnchor is not { } a || _selEnd is not { } b || a == b) return (null, null);
        return (a.Line < b.Line || a.Line == b.Line && a.Col <= b.Col) ? (a, b) : (b, a);
    }

    /// <summary>The cell under a point, as an absolute line number and column (column may be cols for "past the end").</summary>
    (long Line, int Col) CellAt(Point p, bool clampToLine = true)
    {
        var term = _session!.Term;
        var col = (int)Math.Floor((p.X - Pad.Left) / _cellW);
        col = Math.Clamp(col, 0, term.Cols - 1);
        var row = (int)Math.Floor((p.Y - Pad.Top) / _cellH);
        if (clampToLine) row = Math.Clamp(row, 0, term.Rows - 1);
        var index = term.ScrollbackCount - _offset + row;
        index = Math.Clamp(index, 0, term.LineCount - 1);
        return ((term.AltScreen ? 0 : term.LinesDropped) + index, col);
    }

    Line? LineByAbsolute(long abs)
    {
        var term = _session!.Term;
        var index = abs - (term.AltScreen ? 0 : term.LinesDropped);
        return index >= 0 && index < term.LineCount ? term.LineAt((int)index) : null;
    }

    static bool IsWordChar(in Cell c) => (c.Flags & CellFlags.WideTail) != 0 ||
                                          c.Rune != 0 && c.Rune != ' ' && "()[]{}<>\"'`|,;│".IndexOf((char)Math.Min(c.Rune, 0xFFFF)) < 0;

    void ExtendToWords(ref (long Line, int Col) start, ref (long Line, int Col) end)
    {
        var term = _session!.Term;
        var a = LineByAbsolute(start.Line);
        if (a != null && IsWordChar(a[start.Col]))
            while (start.Col > 0 && IsWordChar(a[start.Col - 1])) start.Col--;
        var b = LineByAbsolute(end.Line);
        if (b != null && IsWordChar(b[end.Col]))
            while (end.Col < term.Cols - 1 && IsWordChar(b[end.Col + 1])) end.Col++;
    }

    void UpdateSelection((long Line, int Col) to)
    {
        if (_selAnchor is not { } anchor) return;
        var start = anchor;
        var end = to;
        if (end.Line < start.Line || end.Line == start.Line && end.Col < start.Col) (start, end) = (end, start);
        if (_selectMode == 2) ExtendToWords(ref start, ref end);
        if (_selectMode == 3)
        {
            start.Col = 0;
            end.Col = _session!.Term.Cols - 1;
        }
        // keep the anchor where the drag began, the end where it is now
        if (anchor.Line < to.Line || anchor.Line == to.Line && anchor.Col <= to.Col)
        {
            _selAnchor = _selectMode == 1 ? anchor : start;
            _selEnd = end;
        }
        else
        {
            _selAnchor = _selectMode == 1 ? anchor : end;
            _selEnd = start;
        }
        RequestFrame();
    }

    string SelectedText()
    {
        if (_session == null) return "";
        lock (_session.Term.Gate)
        {
            var (s, e) = OrderedSelection();
            if (s is not { } start || e is not { } end) return "";
            var sb = new System.Text.StringBuilder();
            for (var abs = start.Line; abs <= end.Line; abs++)
            {
                var line = LineByAbsolute(abs);
                if (line == null) continue;
                var from = abs == start.Line ? start.Col : 0;
                var to = abs == end.Line ? end.Col + 1 : int.MaxValue;
                var text = line.Text(from, to);
                if (abs < end.Line && line.Wrapped)
                {
                    sb.Append(text);
                }
                else
                {
                    sb.Append(text.TrimEnd());
                    if (abs < end.Line) sb.Append("\r\n");
                }
            }
            return sb.ToString();
        }
    }

    // ---------- mouse ----------

    bool MouseGoesToApp => _session?.Term.MouseMode > 0 && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

    void SendMouse(int button, Point p, bool release, bool motion = false)
    {
        var term = _session!.Term;
        var col = Math.Clamp((int)((p.X - Pad.Left) / _cellW), 0, term.Cols - 1) + 1;
        var row = Math.Clamp((int)((p.Y - Pad.Top) / _cellH), 0, term.Rows - 1) + 1;
        var mods = Keyboard.Modifiers;
        var code = button + (mods.HasFlag(ModifierKeys.Shift) ? 4 : 0) + (mods.HasFlag(ModifierKeys.Alt) ? 8 : 0) + (mods.HasFlag(ModifierKeys.Control) ? 16 : 0) + (motion ? 32 : 0);
        if (term.MouseSgr) _session.Send($"\x1b[<{code};{col};{row}{(release ? 'm' : 'M')}");
        else if (col < 223 && row < 223) _session.Send($"\x1b[M{(char)(32 + (release ? 3 : code))}{(char)(32 + col)}{(char)(32 + row)}");
    }

    static int ButtonCode(MouseButton b) => b switch { MouseButton.Left => 0, MouseButton.Middle => 1, MouseButton.Right => 2, _ => 0 };

    int _lastMotionCell = -1;

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (_session == null) return;
        var p = e.GetPosition(this);
        if (MouseGoesToApp)
        {
            SendMouse(ButtonCode(e.ChangedButton), p, false);
            CaptureMouse();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton == MouseButton.Right)
        {
            if (HasSelection) Copy();
            else Paste();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        lock (_session.Term.Gate)
        {
            var cell = CellAt(p);
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _selAnchor != null)
            {
                UpdateSelection(cell);
            }
            else
            {
                _selectMode = Math.Clamp(e.ClickCount, 1, 3);
                _selAnchor = cell;
                _selEnd = cell;
                if (_selectMode > 1) UpdateSelection(cell);
            }
        }
        _selecting = true;
        CaptureMouse();
        RequestFrame();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_session == null) return;
        var p = e.GetPosition(this);
        if (MouseGoesToApp)
        {
            var term = _session.Term;
            var pressed = e.LeftButton == MouseButtonState.Pressed ? 0 : e.MiddleButton == MouseButtonState.Pressed ? 1 : e.RightButton == MouseButtonState.Pressed ? 2 : -1;
            if (term.MouseMode == 1003 || term.MouseMode == 1002 && pressed >= 0)
            {
                var cellKey = (int)((p.Y - Pad.Top) / _cellH) * 10000 + (int)((p.X - Pad.Left) / _cellW);
                if (cellKey != _lastMotionCell)
                {
                    _lastMotionCell = cellKey;
                    SendMouse(pressed < 0 ? 3 : pressed, p, false, motion: true);
                }
            }
            return;
        }
        if (!_selecting || e.LeftButton != MouseButtonState.Pressed) return;
        // dragging above or below scrolls
        if (p.Y < 0) ScrollBy(1);
        else if (p.Y > ActualHeight) ScrollBy(-1);
        lock (_session.Term.Gate) UpdateSelection(CellAt(p));
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_session == null) return;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (MouseGoesToApp)
        {
            SendMouse(ButtonCode(e.ChangedButton), e.GetPosition(this), true);
            e.Handled = true;
            return;
        }
        if (e.ChangedButton == MouseButton.Left && _selecting)
        {
            _selecting = false;
            if (!HasSelection) ClearSelection();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_session == null) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            FontSize += e.Delta > 0 ? 1 : -1;
            e.Handled = true;
            return;
        }
        var notches = Math.Max(1, Math.Abs(e.Delta) / 120);
        if (MouseGoesToApp)
        {
            for (var i = 0; i < notches; i++) SendMouse(e.Delta > 0 ? 64 : 65, e.GetPosition(this), false);
        }
        else if (_session.Term.AltScreen)
        {
            // full-screen apps without the mouse (less, man): the wheel moves like the arrow keys
            for (var i = 0; i < notches * 3; i++) _session.Send(e.Delta > 0 ? (_session.Term.CursorKeysApp ? "\x1bOA" : "\x1b[A") : (_session.Term.CursorKeysApp ? "\x1bOB" : "\x1b[B"));
        }
        else
        {
            ScrollBy((e.Delta > 0 ? 3 : -3) * notches);
        }
        e.Handled = true;
    }

#if DEBUG || SELFTEST
    internal void SelectForTest(int row, int col, int endRow, int endCol)
    {
        var dropped = _session!.Term.AltScreen ? 0 : _session.Term.LinesDropped;
        _selAnchor = (dropped + row, col);
        _selEnd = (dropped + endRow, endCol);
        _selectMode = 1;
    }

    internal string SelectedTextForTest() => SelectedText();

    internal void PasteForTest(string text) => PasteText(text);
#endif

    // ---------- find ----------

    /// <summary>The text a row is searched in: one character per column, so matches map straight to cells.</summary>
    static string SearchText(Line line, int cols)
    {
        var chars = new char[cols];
        for (var x = 0; x < cols; x++)
        {
            var c = line[x];
            chars[x] = (c.Flags & CellFlags.WideTail) != 0 ? '​' : c.Rune is 0 ? ' ' : c.Rune < 0x10000 ? (char)c.Rune : '�';
        }
        return new string(chars);
    }

    /// <summary>Highlights <paramref name="text"/> everywhere; returns how many there are.</summary>
    public int SetFind(string text)
    {
        _find = text;
        RequestFrame();
        if (text.Length == 0 || _session == null) return 0;
        var term = _session.Term;
        lock (term.Gate)
        {
            var count = 0;
            for (var i = 0; i < term.LineCount; i++)
            {
                var row = SearchText(term.LineAt(i), term.Cols);
                for (var at = row.IndexOf(text, StringComparison.OrdinalIgnoreCase); at >= 0; at = row.IndexOf(text, at + 1, StringComparison.OrdinalIgnoreCase)) count++;
            }
            return count;
        }
    }

    /// <summary>Selects the next (or previous) match after the selection and scrolls to it. False if there's none.</summary>
    public bool FindNext(bool backwards)
    {
        if (_find.Length == 0 || _session == null) return false;
        var term = _session.Term;
        lock (term.Gate)
        {
            var dropped = term.AltScreen ? 0 : term.LinesDropped;
            var (selStart, _) = OrderedSelection();
            var count = term.LineCount;
            // start from the current match, or the bottom of the view
            var from = selStart is { } s ? (int)(s.Line - dropped) : backwards ? term.ScrollbackCount - _offset + term.Rows - 1 : term.ScrollbackCount - _offset;
            var fromCol = selStart?.Col ?? (backwards ? term.Cols : -1);
            for (var step = 0; step <= count; step++)
            {
                var index = ((backwards ? from - step : from + step) % count + count) % count;
                var row = SearchText(term.LineAt(index), term.Cols);
                int at;
                if (backwards)
                {
                    var limit = step == 0 ? fromCol - 1 : row.Length - 1;
                    at = limit < 0 ? -1 : row.LastIndexOf(_find, Math.Min(limit, row.Length - 1), StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    var begin = step == 0 ? fromCol + 1 : 0;
                    at = begin >= row.Length ? -1 : row.IndexOf(_find, Math.Max(0, begin), StringComparison.OrdinalIgnoreCase);
                }
                if (at < 0) continue;
                _selAnchor = (dropped + index, at);
                _selEnd = (dropped + index, at + _find.Length - 1);
                // into view, a few lines from the edge
                var viewTop = term.ScrollbackCount - _offset;
                if (index < viewTop || index >= viewTop + term.Rows)
                    _offset = Math.Clamp(term.ScrollbackCount - (index - term.Rows / 2), 0, term.ScrollbackCount);
                RequestFrame();
                return true;
            }
            return false;
        }
    }
}
