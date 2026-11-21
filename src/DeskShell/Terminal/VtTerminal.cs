using System.Text;

namespace DeskShell.Terminal;

/// <summary>
/// The terminal itself, without any UI: a VT/ANSI parser (the DEC state machine) driving a grid of
/// cells with scrollback, the alternate screen, scroll margins, colours and modes. The output thread
/// feeds it while holding <see cref="Gate"/>; the UI reads it under the same lock.
/// </summary>
public sealed class VtTerminal
{
    public readonly object Gate = new();

    // ---------- the screen ----------

    sealed class Buffer(bool alt)
    {
        public readonly LineRing Lines = new();
        public readonly bool IsAlt = alt;
        public int Rows;
        public int Top => Lines.Count - Rows;
    }

    struct SavedCursor
    {
        public int X, Y;
        public Cell Pen;
        public bool Origin, WrapPending, G0Graphics, G1Graphics, ShiftOut;
    }

    readonly Buffer _main = new(false), _alt = new(true);
    Buffer _buf;
    SavedCursor _savedMain, _savedAlt;

    public int Cols { get; private set; }
    public int Rows { get; private set; }
    public int ScrollbackLimit { get; set; } = 9000;

    int _x, _y;
    bool _wrapPending;
    Cell _pen;
    int _marginTop, _marginBottom;
    bool[] _tabs = [];
    bool _g0Graphics, _g1Graphics, _shiftOut;

    // ---------- modes the UI needs ----------

    public bool CursorKeysApp { get; private set; }
    public bool KeypadApp { get; private set; }
    public bool CursorVisible { get; private set; } = true;
    public bool BracketedPaste { get; private set; }
    public bool FocusEvents { get; private set; }
    /// <summary>0 = off, 1000 = clicks, 1002 = drags, 1003 = all motion.</summary>
    public int MouseMode { get; private set; }
    public bool MouseSgr { get; private set; }
    public bool AltScreen => _buf.IsAlt;
    bool _autoWrap = true, _origin, _insert, _newLineMode;

    /// <summary>DECSCUSR: 0/1/2 block, 3/4 underline, 5/6 bar (odd ones blink).</summary>
    public int CursorShape { get; private set; }
    public string Title { get; private set; } = "";
    /// <summary>The shell's folder when it tells us (OSC 7 or Windows Terminal's OSC 9;9).</summary>
    public string? WorkingDirectory { get; private set; }

    /// <summary>Answers to the shell's questions (cursor position, device attributes). Called with Gate held.</summary>
    public Action<string>? Respond;
    public event Action? TitleChanged;
    public event Action? Bell;

    /// <summary>Lines that have gone up into the scrollback in total (the view keeps its place with it).</summary>
    public long LinesScrolled { get; private set; }
    /// <summary>Lines dropped off the front of the scrollback in total; absolute line numbers subtract it.</summary>
    public long LinesDropped { get; private set; }
    /// <summary>Goes up when anything changes, so the UI knows to draw.</summary>
    public int Generation;

    public VtTerminal(int cols, int rows)
    {
        Cols = Math.Max(2, cols);
        Rows = Math.Max(1, rows);
        _buf = _main;
        foreach (var b in new[] { _main, _alt })
        {
            b.Rows = Rows;
            for (var i = 0; i < Rows; i++) b.Lines.Add(new Line(Cols));
        }
        _marginBottom = Rows - 1;
        ResetTabs();
    }

    // ---------- reading (for the UI, with Gate held) ----------

    /// <summary>How many lines are above the screen (none on the alternate screen).</summary>
    public int ScrollbackCount => _buf.Top;
    /// <summary>All lines of the buffer shown, scrollback first: <see cref="ScrollbackCount"/> + <see cref="Rows"/>.</summary>
    public int LineCount => _buf.Lines.Count;
    public Line LineAt(int index) => _buf.Lines[index];
    public int CursorX => Math.Min(_x, Cols - 1);
    public int CursorY => _y;

    // ---------- feeding ----------

    enum State { Ground, Escape, EscapeIntermediate, Csi, CsiIgnore, Osc, String }

    State _state;
    char _intermediate, _private;
    readonly int[] _params = new int[32];
    readonly bool[] _colon = new bool[32];
    int _paramCount;
    readonly StringBuilder _osc = new();
    bool _stringEsc;
    char _highSurrogate;

    /// <summary>Takes output from the shell. Call with <see cref="Gate"/> held.</summary>
    public void Feed(ReadOnlySpan<char> text)
    {
        Generation++;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (_state == State.Ground)
            {
                // the common case: a run of plain ASCII
                if (c >= 0x20 && c < 0x7F && !_g0Graphics && !_shiftOut && !_insert)
                {
                    PrintAscii(c);
                    continue;
                }
                if (c is >= (char)0x7F and <= (char)0x9F) continue; // DEL and C1 controls draw nothing
                if (c >= 0x20)
                {
                    if (char.IsHighSurrogate(c))
                    {
                        _highSurrogate = c;
                        continue;
                    }
                    if (char.IsLowSurrogate(c))
                    {
                        if (_highSurrogate != 0) Print(char.ConvertToUtf32(_highSurrogate, c));
                        _highSurrogate = '\0';
                        continue;
                    }
                    _highSurrogate = '\0';
                    Print(c);
                    continue;
                }
            }
            Step(c);
        }
    }

    void Step(char c)
    {
        // These work in any state (except inside strings, where ESC and BEL end them).
        if (_state is not (State.Osc or State.String))
        {
            if (c == 0x1B)
            {
                _state = State.Escape;
                _intermediate = '\0';
                return;
            }
            if (c is (char)0x18 or (char)0x1A)
            {
                _state = State.Ground;
                return;
            }
            if (c < 0x20)
            {
                Control(c);
                return;
            }
        }

        switch (_state)
        {
            case State.Escape:
                if (c is >= ' ' and <= '/')
                {
                    _intermediate = c;
                    _state = State.EscapeIntermediate;
                    return;
                }
                _state = State.Ground;
                EscDispatch(c);
                return;
            case State.EscapeIntermediate:
                if (c is >= ' ' and <= '/') return;
                _state = State.Ground;
                EscDispatch(c);
                return;
            case State.Csi:
                CsiChar(c);
                return;
            case State.CsiIgnore:
                if (c is >= '@' and <= '~') _state = State.Ground;
                return;
            case State.Osc:
            case State.String:
                StringChar(c);
                return;
        }
    }

    void Control(char c)
    {
        switch (c)
        {
            case '\a': Bell?.Invoke(); break;
            case '\b':
                if (_x > 0) _x = Math.Min(_x, Cols - 1) - 1;
                _wrapPending = false;
                break;
            case '\t': TabForward(1); break;
            case '\n':
            case '\v':
            case '\f':
                LineFeed();
                if (_newLineMode) _x = 0;
                break;
            case '\r':
                _x = 0;
                _wrapPending = false;
                break;
            case (char)0x0E: _shiftOut = true; break;
            case (char)0x0F: _shiftOut = false; break;
        }
    }

    void EscDispatch(char c)
    {
        if (_intermediate is '(' or ')')
        {
            var graphics = c == '0';
            if (_intermediate == '(') _g0Graphics = graphics;
            else _g1Graphics = graphics;
            return;
        }
        if (_intermediate != '\0') return; // ESC # 8 and friends
        switch (c)
        {
            case '[':
                _state = State.Csi;
                _paramCount = 0;
                _private = '\0';
                _intermediate = '\0';
                _params[0] = -1;
                _colon[0] = false;
                break;
            case ']':
                _state = State.Osc;
                _osc.Clear();
                _stringEsc = false;
                break;
            case 'P':
            case 'X':
            case '^':
            case '_':
                _state = State.String; // DCS, SOS, PM, APC: read to the end and ignore
                _osc.Clear();
                _stringEsc = false;
                break;
            case '7': SaveCursor(); break;
            case '8': RestoreCursor(); break;
            case 'D': LineFeed(); break;
            case 'E':
                LineFeed();
                _x = 0;
                break;
            case 'M': ReverseIndex(); break;
            case 'H':
                if (_x < Cols) _tabs[_x] = true;
                break;
            case 'c': FullReset(); break;
            case '=': KeypadApp = true; break;
            case '>': KeypadApp = false; break;
        }
    }

    void CsiChar(char c)
    {
        if (c is >= '0' and <= '9')
        {
            if (_paramCount == 0) _paramCount = 1;
            ref var p = ref _params[_paramCount - 1];
            p = p < 0 ? c - '0' : Math.Min(p * 10 + (c - '0'), 65535);
            return;
        }
        if (c is ';' or ':')
        {
            if (_paramCount == 0) _paramCount = 1;
            if (_paramCount < _params.Length)
            {
                _params[_paramCount] = -1;
                _colon[_paramCount] = c == ':';
                _paramCount++;
            }
            return;
        }
        if (c is '?' or '>' or '<' or '=')
        {
            _private = c;
            return;
        }
        if (c is >= ' ' and <= '/')
        {
            _intermediate = c;
            return;
        }
        if (c is >= '@' and <= '~')
        {
            _state = State.Ground;
            try
            {
                CsiDispatch(c);
            }
            catch (Exception ex)
            {
                Log.Error($"Terminal: CSI {c} failed", ex);
            }
            return;
        }
        _state = State.CsiIgnore;
    }

    void StringChar(char c)
    {
        if (_stringEsc)
        {
            _stringEsc = false;
            EndString();
            if (c != '\\')
            {
                // ESC followed by something else: the string ended and a new sequence starts.
                _state = State.Escape;
                _intermediate = '\0';
                Step(c);
            }
            return;
        }
        if (c == 0x1B)
        {
            _stringEsc = true;
            return;
        }
        if (c == '\a' && _state == State.Osc)
        {
            EndString();
            return;
        }
        if (c is (char)0x18 or (char)0x1A)
        {
            _state = State.Ground;
            return;
        }
        if (_osc.Length < 8192) _osc.Append(c);
    }

    void EndString()
    {
        var wasOsc = _state == State.Osc;
        _state = State.Ground;
        if (!wasOsc) return;
        var text = _osc.ToString();
        var semi = text.IndexOf(';');
        var command = semi < 0 ? text : text[..semi];
        var arg = semi < 0 ? "" : text[(semi + 1)..];
        switch (command)
        {
            case "0":
            case "2":
                if (arg == Title) break;
                Title = arg;
                TitleChanged?.Invoke();
                break;
            case "7":
                // file://host/C:/path
                if (Uri.TryCreate(arg, UriKind.Absolute, out var uri) && uri.IsFile) WorkingDirectory = uri.LocalPath;
                break;
            case "9" when arg.StartsWith("9;"):
                WorkingDirectory = arg[2..].Trim('"');
                break;
        }
    }

    // ---------- CSI ----------

    int P(int i, int fallback) => i < _paramCount && _params[i] > 0 ? _params[i] : fallback;
    int P0(int i) => i < _paramCount && _params[i] > 0 ? _params[i] : 0;

    void CsiDispatch(char c)
    {
        if (_private == '?')
        {
            switch (c)
            {
                case 'h': for (var i = 0; i < Math.Max(1, _paramCount); i++) DecMode(P0(i), true); break;
                case 'l': for (var i = 0; i < Math.Max(1, _paramCount); i++) DecMode(P0(i), false); break;
            }
            return;
        }
        if (_private == '>')
        {
            if (c == 'c') Respond?.Invoke("\x1b[>0;10;1c");
            return;
        }
        if (_private != '\0') return;

        if (_intermediate == ' ')
        {
            if (c == 'q')
            {
                CursorShape = P0(0);
                Generation++;
            }
            return;
        }
        if (_intermediate == '!')
        {
            if (c == 'p') SoftReset();
            return;
        }
        if (_intermediate != '\0') return;

        switch (c)
        {
            case '@': InsertChars(P(0, 1)); break;
            case 'A': MoveTo(_x, Math.Max(_y - P(0, 1), _y >= _marginTop ? _marginTop : 0)); break;
            case 'B': MoveTo(_x, Math.Min(_y + P(0, 1), _y <= _marginBottom ? _marginBottom : Rows - 1)); break;
            case 'C': MoveTo(_x + P(0, 1), _y); break;
            case 'D': MoveTo(Math.Min(_x, Cols - 1) - P(0, 1), _y); break;
            case 'E': MoveTo(0, Math.Min(_y + P(0, 1), _marginBottom)); break;
            case 'F': MoveTo(0, Math.Max(_y - P(0, 1), _marginTop)); break;
            case 'G':
            case '`': MoveTo(P(0, 1) - 1, _y); break;
            case 'a': MoveTo(_x + P(0, 1), _y); break;
            case 'H':
            case 'f': MoveToOrigin(P(1, 1) - 1, P(0, 1) - 1); break;
            case 'd': MoveToOrigin(_x, P(0, 1) - 1); break;
            case 'e': MoveTo(_x, _y + P(0, 1)); break;
            case 'I': TabForward(P(0, 1)); break;
            case 'Z': TabBack(P(0, 1)); break;
            case 'J': EraseDisplay(P0(0)); break;
            case 'K': EraseLine(P0(0)); break;
            case 'L': InsertLines(P(0, 1)); break;
            case 'M': DeleteLines(P(0, 1)); break;
            case 'P': DeleteChars(P(0, 1)); break;
            case 'X': EraseChars(P(0, 1)); break;
            case 'S': ScrollUp(_marginTop, _marginBottom, P(0, 1)); break;
            case 'T': ScrollDown(_marginTop, _marginBottom, P(0, 1)); break;
            case 'b': RepeatLast(P(0, 1)); break;
            case 'c':
                if (P0(0) == 0) Respond?.Invoke("\x1b[?61;6;7;22;23;24;28;32;42c");
                break;
            case 'g':
                if (P0(0) == 0 && _x < Cols) _tabs[_x] = false;
                else if (P0(0) == 3) Array.Clear(_tabs);
                break;
            case 'h':
            case 'l':
                for (var i = 0; i < Math.Max(1, _paramCount); i++)
                {
                    if (P0(i) == 4) _insert = c == 'h';
                    else if (P0(i) == 20) _newLineMode = c == 'h';
                }
                break;
            case 'm': Sgr(); break;
            case 'n':
                if (P0(0) == 5) Respond?.Invoke("\x1b[0n");
                else if (P0(0) == 6) Respond?.Invoke($"\x1b[{(_origin ? _y - _marginTop : _y) + 1};{Math.Min(_x, Cols - 1) + 1}R");
                break;
            case 'r':
                var top = P(0, 1) - 1;
                var bottom = P(1, Rows) - 1;
                if (top < bottom && bottom < Rows)
                {
                    _marginTop = top;
                    _marginBottom = bottom;
                    MoveToOrigin(0, 0);
                }
                break;
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;
        }
    }

    void DecMode(int mode, bool on)
    {
        switch (mode)
        {
            case 1: CursorKeysApp = on; break;
            case 6:
                _origin = on;
                MoveToOrigin(0, 0);
                break;
            case 7: _autoWrap = on; break;
            case 25:
                CursorVisible = on;
                break;
            case 47:
            case 1047:
                SwitchScreen(on, saveCursor: false);
                break;
            case 1049:
                SwitchScreen(on, saveCursor: true);
                break;
            case 1000:
            case 1002:
            case 1003:
                MouseMode = on ? mode : 0;
                break;
            case 1006: MouseSgr = on; break;
            case 1004: FocusEvents = on; break;
            case 2004: BracketedPaste = on; break;
        }
    }

    void Sgr()
    {
        if (_paramCount == 0)
        {
            _pen = default;
            return;
        }
        for (var i = 0; i < _paramCount; i++)
        {
            var p = P0(i);
            switch (p)
            {
                case 0: _pen = default; break;
                case 1: _pen.Flags |= CellFlags.Bold; break;
                case 2: _pen.Flags |= CellFlags.Faint; break;
                case 3: _pen.Flags |= CellFlags.Italic; break;
                case 4:
                    // 4:0 none, 4:1 single, 4:2 double, 4:3 curly…
                    if (i + 1 < _paramCount && _colon[i + 1])
                    {
                        var style = P0(++i);
                        _pen.Flags &= ~(CellFlags.Underline | CellFlags.DoubleUnderline);
                        if (style == 2) _pen.Flags |= CellFlags.DoubleUnderline;
                        else if (style != 0) _pen.Flags |= CellFlags.Underline;
                    }
                    else
                    {
                        _pen.Flags |= CellFlags.Underline;
                    }
                    break;
                case 7: _pen.Flags |= CellFlags.Inverse; break;
                case 8: _pen.Flags |= CellFlags.Hidden; break;
                case 9: _pen.Flags |= CellFlags.Strike; break;
                case 21: _pen.Flags |= CellFlags.DoubleUnderline; break;
                case 22: _pen.Flags &= ~(CellFlags.Bold | CellFlags.Faint); break;
                case 23: _pen.Flags &= ~CellFlags.Italic; break;
                case 24: _pen.Flags &= ~(CellFlags.Underline | CellFlags.DoubleUnderline); break;
                case 27: _pen.Flags &= ~CellFlags.Inverse; break;
                case 28: _pen.Flags &= ~CellFlags.Hidden; break;
                case 29: _pen.Flags &= ~CellFlags.Strike; break;
                case >= 30 and <= 37: _pen.Fg = CellColor.Indexed | (p - 30); break;
                case 38: _pen.Fg = ExtendedColor(ref i); break;
                case 39: _pen.Fg = 0; break;
                case >= 40 and <= 47: _pen.Bg = CellColor.Indexed | (p - 40); break;
                case 48: _pen.Bg = ExtendedColor(ref i); break;
                case 49: _pen.Bg = 0; break;
                case 58: ExtendedColor(ref i); break; // underline colour: read past it
                case >= 90 and <= 97: _pen.Fg = CellColor.Indexed | (p - 90 + 8); break;
                case >= 100 and <= 107: _pen.Bg = CellColor.Indexed | (p - 100 + 8); break;
            }
        }
    }

    /// <summary>38;5;n, 38;2;r;g;b and their colon forms (38:5:n, 38:2::r:g:b).</summary>
    int ExtendedColor(ref int i)
    {
        if (i + 1 < _paramCount && _colon[i + 1])
        {
            var end = i + 1;
            while (end < _paramCount && _colon[end]) end++;
            var count = end - (i + 1);
            var first = i + 1;
            i = end - 1;
            if (count >= 2 && P0(first) == 5) return CellColor.Indexed | (P0(first + 1) & 0xFF);
            if (P0(first) == 2)
            {
                if (count >= 5) return Rgb(P0(first + 2), P0(first + 3), P0(first + 4));
                if (count == 4) return Rgb(P0(first + 1), P0(first + 2), P0(first + 3));
            }
            return 0;
        }
        var mode = P0(i + 1);
        if (mode == 5)
        {
            var index = P0(i + 2);
            i += 2;
            return CellColor.Indexed | (index & 0xFF);
        }
        if (mode == 2)
        {
            var color = Rgb(P0(i + 2), P0(i + 3), P0(i + 4));
            i += 4;
            return color;
        }
        i += 1;
        return 0;
    }

    static int Rgb(int r, int g, int b) => CellColor.Rgb | (Math.Min(r, 255) << 16) | (Math.Min(g, 255) << 8) | Math.Min(b, 255);

    // ---------- printing ----------

    int _lastRune = ' ';

    Line Row(int y)
    {
        var line = _buf.Lines[_buf.Top + y];
        if (line.Cells.Length < Cols) line.EnsureWidth(Cols);
        return line;
    }

    void PrintAscii(char c)
    {
        if (_wrapPending) WrapNow();
        var line = Row(_y);
        var x = _x;
        ref var cell = ref line.Cells[x];
        if ((cell.Flags & (CellFlags.Wide | CellFlags.WideTail)) != 0) ClearWide(line, x);
        cell.Rune = c;
        cell.Fg = _pen.Fg;
        cell.Bg = _pen.Bg;
        cell.Flags = _pen.Flags;
        line.Version++;
        _lastRune = c;
        if (x + 1 >= Cols)
        {
            if (_autoWrap) _wrapPending = true;
        }
        else
        {
            _x = x + 1;
        }
    }

    void Print(int rune)
    {
        if ((_shiftOut ? _g1Graphics : _g0Graphics) && rune is >= 0x5F and <= 0x7E) rune = DecGraphics[rune - 0x5F];
        var width = CharWidth.Of(rune);
        if (width == 0) return; // combining marks and joiners aren't drawn on their own
        if (_wrapPending) WrapNow();
        if (width == 2 && _x == Cols - 1)
        {
            if (!_autoWrap) return;
            // doesn't fit at the end of the line: wrap first
            var end = Row(_y);
            ClearWide(end, _x);
            end.Cells[_x] = new Cell { Bg = _pen.Bg };
            WrapNow();
        }
        if (_insert) InsertChars(width);
        var line = Row(_y);
        var x = _x;
        if ((line.Cells[x].Flags & (CellFlags.Wide | CellFlags.WideTail)) != 0) ClearWide(line, x);
        if (width == 2 && (line.Cells[x + 1].Flags & (CellFlags.Wide | CellFlags.WideTail)) != 0) ClearWide(line, x + 1);
        line.Cells[x] = new Cell { Rune = rune, Fg = _pen.Fg, Bg = _pen.Bg, Flags = _pen.Flags | (width == 2 ? CellFlags.Wide : 0) };
        if (width == 2) line.Cells[x + 1] = new Cell { Fg = _pen.Fg, Bg = _pen.Bg, Flags = _pen.Flags | CellFlags.WideTail };
        line.Version++;
        _lastRune = rune;
        if (x + width >= Cols)
        {
            _x = Cols - 1;
            if (_autoWrap) _wrapPending = true;
        }
        else
        {
            _x = x + width;
        }
    }

    /// <summary>Overwriting half of a wide character blanks the other half.</summary>
    void ClearWide(Line line, int x)
    {
        var c = line.Cells[x];
        if ((c.Flags & CellFlags.WideTail) != 0 && x > 0) line.Cells[x - 1] = new Cell { Bg = line.Cells[x - 1].Bg };
        if ((c.Flags & CellFlags.Wide) != 0 && x + 1 < line.Cells.Length) line.Cells[x + 1] = new Cell { Bg = line.Cells[x + 1].Bg };
        line.Cells[x].Flags &= ~(CellFlags.Wide | CellFlags.WideTail);
    }

    void WrapNow()
    {
        _wrapPending = false;
        Row(_y).Wrapped = true;
        LineFeed();
        _x = 0;
    }

    void RepeatLast(int n)
    {
        for (var i = 0; i < Math.Min(n, 4096); i++)
        {
            if (_lastRune < 0x80 && !_insert && !_g0Graphics && !_shiftOut) PrintAscii((char)_lastRune);
            else Print(_lastRune);
        }
    }

    static readonly int[] DecGraphics =
    [
        ' ', '◆', '▒', '␉', '␌', '␍', '␊', '°', '±', '␤', '␋', '┘', '┐', '┌', '└', '┼', '⎺', '⎻', '─', '⎼', '⎽', '├', '┤', '┴', '┬', '│', '≤', '≥', 'π', '≠', '£', '·'
    ];

    // ---------- moving ----------

    void MoveTo(int x, int y)
    {
        _x = Math.Clamp(x, 0, Cols - 1);
        _y = Math.Clamp(y, 0, Rows - 1);
        _wrapPending = false;
    }

    void MoveToOrigin(int x, int y)
    {
        if (_origin) MoveTo(x, Math.Clamp(y + _marginTop, _marginTop, _marginBottom));
        else MoveTo(x, y);
    }

    void LineFeed()
    {
        _wrapPending = false;
        if (_y == _marginBottom) ScrollUp(_marginTop, _marginBottom, 1);
        else if (_y < Rows - 1) _y++;
    }

    void ReverseIndex()
    {
        _wrapPending = false;
        if (_y == _marginTop) ScrollDown(_marginTop, _marginBottom, 1);
        else if (_y > 0) _y--;
    }

    void TabForward(int n)
    {
        var x = Math.Min(_x, Cols - 1);
        for (; n > 0; n--)
        {
            x++;
            while (x < Cols - 1 && !_tabs[x]) x++;
            if (x >= Cols - 1)
            {
                x = Cols - 1;
                break;
            }
        }
        _x = x;
        _wrapPending = false;
    }

    void TabBack(int n)
    {
        var x = Math.Min(_x, Cols - 1);
        for (; n > 0 && x > 0; n--)
        {
            x--;
            while (x > 0 && !_tabs[x]) x--;
        }
        _x = x;
        _wrapPending = false;
    }

    void ResetTabs()
    {
        _tabs = new bool[Cols];
        for (var x = 8; x < Cols; x += 8) _tabs[x] = true;
    }

    void SaveCursor()
    {
        var saved = new SavedCursor { X = _x, Y = _y, Pen = _pen, Origin = _origin, WrapPending = _wrapPending, G0Graphics = _g0Graphics, G1Graphics = _g1Graphics, ShiftOut = _shiftOut };
        if (_buf.IsAlt) _savedAlt = saved;
        else _savedMain = saved;
    }

    void RestoreCursor()
    {
        var s = _buf.IsAlt ? _savedAlt : _savedMain;
        _x = Math.Clamp(s.X, 0, Cols - 1);
        _y = Math.Clamp(s.Y, 0, Rows - 1);
        _pen = s.Pen;
        _origin = s.Origin;
        _wrapPending = s.WrapPending && _x == Cols - 1;
        _g0Graphics = s.G0Graphics;
        _g1Graphics = s.G1Graphics;
        _shiftOut = s.ShiftOut;
    }

    // ---------- scrolling and erasing ----------

    Line Blank() => new(Cols) { Cells = BlankCells(Cols) };

    Cell[] BlankCells(int n)
    {
        var cells = new Cell[n];
        if (_pen.Bg != 0) Array.Fill(cells, new Cell { Bg = _pen.Bg });
        return cells;
    }

    void ScrollUp(int top, int bottom, int n)
    {
        n = Math.Min(n, bottom - top + 1);
        if (n <= 0) return;
        if (top == 0 && bottom == Rows - 1 && !_buf.IsAlt)
        {
            // The whole screen: the top lines go into the scrollback.
            for (var i = 0; i < n; i++)
            {
                _buf.Lines[_buf.Top].Compact();
                _buf.Lines.Add(Blank());
            }
            LinesScrolled += n;
            var excess = _buf.Lines.Count - Rows - ScrollbackLimit;
            if (excess > 0)
            {
                _buf.Lines.RemoveFront(excess);
                LinesDropped += excess;
            }
            return;
        }
        var t = _buf.Top;
        for (var y = top; y <= bottom - n; y++) _buf.Lines[t + y] = _buf.Lines[t + y + n];
        for (var y = bottom - n + 1; y <= bottom; y++) _buf.Lines[t + y] = Blank();
    }

    void ScrollDown(int top, int bottom, int n)
    {
        n = Math.Min(n, bottom - top + 1);
        if (n <= 0) return;
        var t = _buf.Top;
        for (var y = bottom; y >= top + n; y--) _buf.Lines[t + y] = _buf.Lines[t + y - n];
        for (var y = top; y < top + n; y++) _buf.Lines[t + y] = Blank();
    }

    void InsertLines(int n)
    {
        if (_y < _marginTop || _y > _marginBottom) return;
        ScrollDown(_y, _marginBottom, n);
        _x = 0;
        _wrapPending = false;
    }

    void DeleteLines(int n)
    {
        if (_y < _marginTop || _y > _marginBottom) return;
        // never into the scrollback, even when the region is the whole screen
        var t = _buf.Top;
        n = Math.Min(n, _marginBottom - _y + 1);
        for (var y = _y; y <= _marginBottom - n; y++) _buf.Lines[t + y] = _buf.Lines[t + y + n];
        for (var y = _marginBottom - n + 1; y <= _marginBottom; y++) _buf.Lines[t + y] = Blank();
        _x = 0;
        _wrapPending = false;
    }

    void EraseCells(Line line, int from, int to)
    {
        from = Math.Max(0, from);
        to = Math.Min(to, line.Cells.Length);
        if (from >= to) return;
        if (from > 0 && (line.Cells[from].Flags & CellFlags.WideTail) != 0) line.Cells[from - 1] = new Cell { Bg = _pen.Bg };
        if (to < line.Cells.Length && (line.Cells[to].Flags & CellFlags.WideTail) != 0) line.Cells[to] = new Cell { Bg = _pen.Bg };
        var blank = new Cell { Bg = _pen.Bg };
        for (var x = from; x < to; x++) line.Cells[x] = blank;
        line.Version++;
    }

    void EraseLine(int mode)
    {
        var line = Row(_y);
        switch (mode)
        {
            case 0:
                EraseCells(line, Math.Min(_x, Cols - 1), Cols);
                line.Wrapped = false;
                break;
            case 1: EraseCells(line, 0, Math.Min(_x, Cols - 1) + 1); break;
            case 2:
                EraseCells(line, 0, Cols);
                line.Wrapped = false;
                break;
        }
        _wrapPending = false;
    }

    void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (var y = _y + 1; y < Rows; y++) ClearRow(y);
                break;
            case 1:
                EraseLine(1);
                for (var y = 0; y < _y; y++) ClearRow(y);
                break;
            case 2:
                for (var y = 0; y < Rows; y++) ClearRow(y);
                break;
            case 3:
                // the scrollback
                if (!_buf.IsAlt && _buf.Top > 0)
                {
                    var n = _buf.Top;
                    _buf.Lines.RemoveFront(n);
                    LinesDropped += n;
                }
                break;
        }
        _wrapPending = false;
    }

    void ClearRow(int y)
    {
        var line = Row(y);
        EraseCells(line, 0, line.Cells.Length);
        line.Wrapped = false;
    }

    void EraseChars(int n)
    {
        var x = Math.Min(_x, Cols - 1);
        EraseCells(Row(_y), x, x + n);
        _wrapPending = false;
    }

    void InsertChars(int n)
    {
        var line = Row(_y);
        var x = Math.Min(_x, Cols - 1);
        n = Math.Min(n, Cols - x);
        Array.Copy(line.Cells, x, line.Cells, x + n, Cols - x - n);
        EraseCells(line, x, x + n);
        _wrapPending = false;
    }

    void DeleteChars(int n)
    {
        var line = Row(_y);
        var x = Math.Min(_x, Cols - 1);
        n = Math.Min(n, Cols - x);
        Array.Copy(line.Cells, x + n, line.Cells, x, Cols - x - n);
        EraseCells(line, Cols - n, Cols);
        _wrapPending = false;
    }

    // ---------- screens and resets ----------

    void SwitchScreen(bool alt, bool saveCursor)
    {
        if (alt == _buf.IsAlt) return;
        if (alt)
        {
            if (saveCursor) SaveCursor();
            _buf = _alt;
            for (var y = 0; y < Rows; y++) _alt.Lines[y] = Blank();
        }
        else
        {
            _buf = _main;
            if (saveCursor) RestoreCursor();
        }
        _wrapPending = false;
        Generation++;
    }

    void SoftReset()
    {
        _pen = default;
        _origin = false;
        _autoWrap = true;
        _insert = false;
        CursorVisible = true;
        CursorKeysApp = false;
        KeypadApp = false;
        _marginTop = 0;
        _marginBottom = Rows - 1;
        _g0Graphics = _g1Graphics = _shiftOut = false;
        _savedMain = _savedAlt = default;
    }

    void FullReset()
    {
        SoftReset();
        _buf = _main;
        for (var y = 0; y < Rows; y++) ClearRow(y);
        _x = _y = 0;
        _wrapPending = false;
        MouseMode = 0;
        MouseSgr = false;
        BracketedPaste = false;
        FocusEvents = false;
        CursorShape = 0;
        ResetTabs();
    }

    // ---------- resizing ----------

    /// <summary>
    /// A new size. The main screen and scrollback re-flow: lines that were wrapped are joined and
    /// wrapped again at the new width, and the cursor stays on the same character.
    /// </summary>
    public void Resize(int cols, int rows)
    {
        cols = Math.Max(2, cols);
        rows = Math.Max(1, rows);
        if (cols == Cols && rows == Rows) return;
        Generation++;

        var onAlt = _buf.IsAlt;
        // The main screen's cursor: the live one, or the one saved when the alternate screen opened.
        int cx = onAlt ? _savedMain.X : _x, cy = onAlt ? _savedMain.Y : _y;
        var (nx, ny) = Reflow(_main, cols, rows, cx, cy);
        if (onAlt)
        {
            _savedMain.X = nx;
            _savedMain.Y = ny;
        }
        else
        {
            _x = nx;
            _y = ny;
        }

        // The alternate screen is simply cut or padded: its app redraws it at the new size.
        var alt = _alt.Lines;
        while (alt.Count > rows) alt.RemoveFront(1);
        while (alt.Count < rows) alt.Add(new Line(cols));
        for (var i = 0; i < alt.Count; i++)
        {
            var line = alt[i];
            if (line.Cells.Length != cols) Array.Resize(ref line.Cells, cols);
            line.Wrapped = false;
            line.Version++;
        }
        _alt.Rows = rows;
        if (onAlt)
        {
            _x = Math.Min(_x, cols - 1);
            _y = Math.Min(_y, rows - 1);
        }

        Cols = cols;
        Rows = rows;
        _marginTop = 0;
        _marginBottom = rows - 1;
        _wrapPending = false;
        ResetTabs();
    }

    (int X, int Y) Reflow(Buffer b, int cols, int rows, int cursorX, int cursorY)
    {
        var lines = b.Lines;
        var oldTop = b.Top;
        var cursorLine = oldTop + Math.Clamp(cursorY, 0, b.Rows - 1);

        // Lines below the cursor that are blank are dropped (the shell will draw again as needed).
        var last = lines.Count - 1;
        while (last > cursorLine && lines[last].ContentLength == 0) last--;

        var result = new List<Line>(last + 1);
        int newCursorLine = 0, newCursorX = 0, newScreenTop = -1;
        var logical = new List<Cell>(cols * 2);
        var i = 0;
        while (i <= last)
        {
            // one logical line: this line and the ones it wraps into
            logical.Clear();
            var start = i;
            var cursorOffset = -1;
            var screenTopOffset = -1;
            while (true)
            {
                var line = lines[i];
                if (i == oldTop) screenTopOffset = logical.Count;
                var length = line.Wrapped ? line.Cells.Length : line.ContentLength;
                if (i == cursorLine)
                {
                    cursorOffset = logical.Count + cursorX;
                    length = Math.Max(length, Math.Min(cursorX, line.Cells.Length));
                }
                for (var x = 0; x < length; x++) logical.Add(line[x]);
                if (!line.Wrapped || i == last) break;
                i++;
            }
            i++;

            // wrap it at the new width, never splitting a wide character
            var firstNew = result.Count;
            var pos = 0;
            do
            {
                var take = Math.Min(cols, logical.Count - pos);
                if (take == cols && pos + take < logical.Count && (logical[pos + take].Flags & CellFlags.WideTail) != 0) take--;
                var line = new Line(0) { Cells = new Cell[take] };
                for (var x = 0; x < take; x++) line.Cells[x] = logical[pos + x];
                pos += take;
                line.Wrapped = pos < logical.Count;
                result.Add(line);
            } while (pos < logical.Count);

            int Locate(int offset, out int x)
            {
                var index = firstNew;
                var o = offset;
                while (index < result.Count - 1 && o >= result[index].Cells.Length && result[index].Wrapped)
                {
                    o -= result[index].Cells.Length;
                    index++;
                }
                x = Math.Min(o, cols - 1);
                return index;
            }

            if (cursorOffset >= 0) newCursorLine = Locate(cursorOffset, out newCursorX);
            if (screenTopOffset >= 0) newScreenTop = Locate(screenTopOffset, out _);
            _ = start;
        }
        if (result.Count == 0) result.Add(new Line(cols));

        // The screen starts where it did, unless the cursor would then be below it.
        if (newScreenTop < 0) newScreenTop = Math.Max(0, result.Count - rows);
        var top = Math.Max(newScreenTop, newCursorLine - (rows - 1));
        top = Math.Max(0, Math.Min(top, newCursorLine));
        while (result.Count < top + rows) result.Add(new Line(cols));

        lines.Clear();
        foreach (var line in result)
        {
            if (line.Cells.Length < cols) line.EnsureWidth(cols);
            lines.Add(line);
        }
        // anything below the screen (only when content was below the cursor) is cut
        var below = lines.Count - (top + rows);
        if (below > 0) lines.RemoveBack(below);
        // scrollback lines stay compact
        for (var k = 0; k < top; k++) lines[k].Compact();
        b.Rows = rows;
        var excess = lines.Count - rows - ScrollbackLimit;
        if (excess > 0)
        {
            lines.RemoveFront(excess);
            LinesDropped += excess;
        }
        return (newCursorX, newCursorLine - top);
    }
}
