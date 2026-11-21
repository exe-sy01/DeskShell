using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskShell.Terminal;

[Flags]
public enum CellFlags : ushort
{
    None = 0,
    Bold = 1,
    Faint = 2,
    Italic = 4,
    Underline = 8,
    Inverse = 16,
    Hidden = 32,
    Strike = 64,
    /// <summary>The first cell of a character two cells wide.</summary>
    Wide = 128,
    /// <summary>The second cell of a wide character (draws nothing itself).</summary>
    WideTail = 256,
    DoubleUnderline = 512,
    /// <summary>The attributes a pen carries (not the layout bits).</summary>
    Style = Bold | Faint | Italic | Underline | Inverse | Hidden | Strike | DoubleUnderline
}

/// <summary>
/// One character cell. Colours are 0 (the default), <see cref="CellColor.Indexed"/> + palette index, or
/// <see cref="CellColor.Rgb"/> + 0xRRGGBB. An all-zero cell is a blank with default colours.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 2)]
public struct Cell
{
    public int Rune;
    public int Fg;
    public int Bg;
    public CellFlags Flags;

    public readonly bool IsBlank => Rune == 0 && Bg == 0 && (Flags & (CellFlags.Inverse | CellFlags.Underline | CellFlags.DoubleUnderline | CellFlags.Strike)) == 0;
}

public static class CellColor
{
    public const int Indexed = 1 << 24, Rgb = 2 << 24, KindMask = 0xFF << 24;
}

/// <summary>One row of text. Screen rows are as wide as the screen; rows in the scrollback are trimmed to what they hold.</summary>
public sealed class Line(int cols)
{
    public Cell[] Cells = new Cell[cols];
    /// <summary>The text carries on in the next line (it was wrapped, not ended with a newline).</summary>
    public bool Wrapped;
    /// <summary>Goes up with every change, so the renderer only redraws rows that changed.</summary>
    public int Version;

    public Cell this[int x] => (uint)x < (uint)Cells.Length ? Cells[x] : default;

    public void EnsureWidth(int cols)
    {
        if (Cells.Length < cols) Array.Resize(ref Cells, cols);
    }

    /// <summary>Drops trailing blanks (for the scrollback, where most lines are short). Wrapped lines keep theirs, they're part of the text.</summary>
    public void Compact()
    {
        if (Wrapped) return;
        var end = Cells.Length;
        while (end > 0 && Cells[end - 1].IsBlank) end--;
        if (end < Cells.Length) Array.Resize(ref Cells, end);
    }

    /// <summary>Length without trailing blanks.</summary>
    public int ContentLength
    {
        get
        {
            var end = Cells.Length;
            while (end > 0 && Cells[end - 1].IsBlank) end--;
            return end;
        }
    }

    public string Text(int from = 0, int to = int.MaxValue)
    {
        to = Math.Min(to, Cells.Length);
        var sb = new StringBuilder(Math.Max(0, to - from));
        for (var x = Math.Max(0, from); x < to; x++)
        {
            var c = Cells[x];
            if ((c.Flags & CellFlags.WideTail) != 0) continue;
            if (c.Rune == 0) sb.Append(' ');
            else if (c.Rune < 0x10000) sb.Append((char)c.Rune);
            else sb.Append(char.ConvertFromUtf32(c.Rune));
        }
        return sb.ToString();
    }
}

/// <summary>A growable ring of lines: the scrollback followed by the screen.</summary>
public sealed class LineRing
{
    Line[] _items = new Line[64];
    int _start;
    public int Count { get; private set; }

    public Line this[int i]
    {
        get => _items[(_start + i) % _items.Length];
        set => _items[(_start + i) % _items.Length] = value;
    }

    public void Add(Line line)
    {
        if (Count == _items.Length)
        {
            var bigger = new Line[_items.Length * 2];
            for (var i = 0; i < Count; i++) bigger[i] = this[i];
            _items = bigger;
            _start = 0;
        }
        _items[(_start + Count) % _items.Length] = line;
        Count++;
    }

    public void RemoveFront(int n)
    {
        n = Math.Min(n, Count);
        for (var i = 0; i < n; i++) this[i] = null!;
        _start = (_start + n) % _items.Length;
        Count -= n;
    }

    public void RemoveBack(int n)
    {
        n = Math.Min(n, Count);
        for (var i = Count - n; i < Count; i++) this[i] = null!;
        Count -= n;
    }

    public void Clear()
    {
        Array.Clear(_items);
        _start = 0;
        Count = 0;
    }
}

/// <summary>How wide characters are on the grid (wcwidth): 0 for combining marks, 2 for CJK and emoji.</summary>
public static class CharWidth
{
    static readonly int[] Wide =
    [
        0x1100, 0x115F, 0x231A, 0x231B, 0x2329, 0x232A, 0x23E9, 0x23EC, 0x23F0, 0x23F0, 0x23F3, 0x23F3, 0x25FD, 0x25FE,
        0x2614, 0x2615, 0x2648, 0x2653, 0x267F, 0x267F, 0x2693, 0x2693, 0x26A1, 0x26A1, 0x26AA, 0x26AB, 0x26BD, 0x26BE,
        0x26C4, 0x26C5, 0x26CE, 0x26CE, 0x26D4, 0x26D4, 0x26EA, 0x26EA, 0x26F2, 0x26F3, 0x26F5, 0x26F5, 0x26FA, 0x26FA,
        0x26FD, 0x26FD, 0x2705, 0x2705, 0x270A, 0x270B, 0x2728, 0x2728, 0x274C, 0x274C, 0x274E, 0x274E, 0x2753, 0x2755,
        0x2757, 0x2757, 0x2795, 0x2797, 0x27B0, 0x27B0, 0x27BF, 0x27BF, 0x2B1B, 0x2B1C, 0x2B50, 0x2B50, 0x2B55, 0x2B55,
        0x2E80, 0x303E, 0x3041, 0x33FF, 0x3400, 0x4DBF, 0x4E00, 0x9FFF, 0xA000, 0xA4CF, 0xA960, 0xA97F, 0xAC00, 0xD7A3,
        0xF900, 0xFAFF, 0xFE10, 0xFE19, 0xFE30, 0xFE6F, 0xFF00, 0xFF60, 0xFFE0, 0xFFE6,
        0x1F004, 0x1F004, 0x1F0CF, 0x1F0CF, 0x1F18E, 0x1F18E, 0x1F191, 0x1F19A, 0x1F200, 0x1F202, 0x1F210, 0x1F23B,
        0x1F240, 0x1F248, 0x1F250, 0x1F251, 0x1F260, 0x1F265, 0x1F300, 0x1F320, 0x1F32D, 0x1F335, 0x1F337, 0x1F37C,
        0x1F37E, 0x1F393, 0x1F3A0, 0x1F3CA, 0x1F3CF, 0x1F3D3, 0x1F3E0, 0x1F3F0, 0x1F3F4, 0x1F3F4, 0x1F3F8, 0x1F43E,
        0x1F440, 0x1F440, 0x1F442, 0x1F4FC, 0x1F4FF, 0x1F53D, 0x1F54B, 0x1F54E, 0x1F550, 0x1F567, 0x1F57A, 0x1F57A,
        0x1F595, 0x1F596, 0x1F5A4, 0x1F5A4, 0x1F5FB, 0x1F64F, 0x1F680, 0x1F6C5, 0x1F6CC, 0x1F6CC, 0x1F6D0, 0x1F6D2,
        0x1F6D5, 0x1F6D7, 0x1F6DC, 0x1F6DF, 0x1F6EB, 0x1F6EC, 0x1F6F4, 0x1F6FC, 0x1F7E0, 0x1F7EB, 0x1F7F0, 0x1F7F0,
        0x1F90C, 0x1F93A, 0x1F93C, 0x1F945, 0x1F947, 0x1F9FF, 0x1FA70, 0x1FAFF, 0x20000, 0x2FFFD, 0x30000, 0x3FFFD
    ];

    public static int Of(int rune)
    {
        if (rune < 0x300) return 1;
        if (rune is 0x200B or 0x200C or 0x200D or 0x2060 or 0xFEFF || rune is >= 0xFE00 and <= 0xFE0F || rune is >= 0xE0100 and <= 0xE01EF) return 0;
        var category = CharUnicodeInfo.GetUnicodeCategory(rune);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) return 0;
        if (rune < 0x1100) return 1;
        // binary search over [start, end] pairs
        int lo = 0, hi = Wide.Length / 2 - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            if (rune < Wide[mid * 2]) hi = mid - 1;
            else if (rune > Wide[mid * 2 + 1]) lo = mid + 1;
            else return 2;
        }
        return 1;
    }
}
