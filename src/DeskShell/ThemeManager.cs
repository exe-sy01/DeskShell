using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DeskShell.WindowManagement;
using Windows.UI.ViewManagement;
using WinColor = Windows.UI.Color;

namespace DeskShell;

/// <summary>The colours of one theme, by role.</summary>
public sealed record ThemePalette(Color Background, Color Card, Color Raised, Color Edge, Color Text, Color TextDim, Color Accent)
{
    public bool IsLight => Luma(Background) > 0.5;
    /// <summary>Buttons and fields under the mouse.</summary>
    public Color RaisedHover => Mix(Raised, Text, 0.08);
    /// <summary>Barely-there text and tracks (empty bars, hints).</summary>
    public Color Faint => Mix(TextDim, Background, 0.45);
    /// <summary>Text drawn on the accent colour.</summary>
    public Color OnAccent =>
        Contrast(Colors.Black, Over(Accent, Card)) >= Contrast(Colors.White, Over(Accent, Card)) ? Colors.Black : Colors.White;

    public Color Colour(string role) => role switch
    {
        "background" => Background, "card" => Card, "raised" => Raised, "edge" => Edge,
        "text" => Text, "textDim" => TextDim, _ => Accent
    };

    public static Color Over(Color foreground, Color background) =>
        Mix(background, foreground with { A = 255 }, foreground.A / 255.0);

    public static double Contrast(Color first, Color second)
    {
        static double Channel(byte value)
        {
            var s = value / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        static double RelativeLuminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public static double Luma(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;

    public static Color Mix(Color a, Color b, double amountOfB) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * amountOfB), (byte)(a.R + (b.R - a.R) * amountOfB),
        (byte)(a.G + (b.G - a.G) * amountOfB), (byte)(a.B + (b.B - a.B) * amountOfB));
}

/// <summary>Frozen brushes for the current theme, for UI built in code.</summary>
public sealed class ThemeBrushes(ThemePalette p)
{
    static Brush B(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public Brush Background { get; } = B(p.Background);
    public Brush Card { get; } = B(p.Card);
    public Brush Raised { get; } = B(p.Raised);
    public Brush RaisedHover { get; } = B(p.RaisedHover);
    public Brush Edge { get; } = B(p.Edge);
    public Brush Text { get; } = B(p.Text);
    public Brush TextDim { get; } = B(p.TextDim);
    public Brush Faint { get; } = B(p.Faint);
    public Brush Accent { get; } = B(p.Accent);
    public Brush OnAccent { get; } = B(p.OnAccent);
}

/// <summary>
/// One theme for everything DeskShell draws. A preset (Black, Graphite, Light, or Windows' own
/// light/dark) gives every colour; your own colours in Settings → Theme override any of them. The
/// accent can follow Windows'. Colours are put into the resources of the app and of each window
/// (so {DynamicResource …} updates at once); code-built UI uses <see cref="Brushes"/> and is
/// rebuilt through <see cref="Changed"/>.
/// </summary>
public static class ThemeManager
{
    static UISettings? _ui;
    static readonly List<ResourceDictionary> _windows = new();
    static bool _applied;

    /// <summary>Where the theme settings come from (the file explorer's process reads them from the file).</summary>
    public static Func<ThemeSettings> Source { get; set; } = () => App.Settings.Theme;

    /// <summary>Raised on the UI thread after colours change.</summary>
    public static event Action? Changed;

    /// <summary>The names you can set your own colour for, in the order Settings shows them.</summary>
    public static readonly (string Key, string Label)[] Roles =
    [
        ("background", "Background"), ("card", "Cards"), ("raised", "Buttons and fields"), ("edge", "Edges"),
        ("text", "Text"), ("textDim", "Quiet text"), ("accent", "Accent")
    ];

    public static readonly (string Key, string Label)[] PresetNames =
    [
        ("midnight", "Midnight"), ("pine", "Pine"), ("ember", "Ember"), ("porcelain", "Porcelain"),
        ("black", "Black"), ("graphite", "Graphite"), ("light", "Light"), ("windows", "Windows")
    ];

    static readonly Dictionary<string, ThemePalette> Presets = new()
    {
        ["midnight"] = new(Hex(0xFF101522), Hex(0xFF171F2E), Hex(0xFF232F43), Hex(0xFF2C394F), Hex(0xFFF0F4FC), Hex(0xFFACBBD3), Hex(0xFF9DB5FF)),
        ["pine"] = new(Hex(0xFF101B18), Hex(0xFF16241F), Hex(0xFF23352D), Hex(0xFF30483D), Hex(0xFFE8F3EC), Hex(0xFFACC4B6), Hex(0xFF8DDFAB)),
        ["ember"] = new(Hex(0xFF211718), Hex(0xFF2E2021), Hex(0xFF3C2B2C), Hex(0xFF543B3B), Hex(0xFFFFF0EA), Hex(0xFFD2B3AB), Hex(0xFFFFAA86)),
        ["porcelain"] = new(Hex(0xFFF0F1F7), Hex(0xFFFAFAFF), Hex(0xFFE4E7F2), Hex(0xFFCDD3E3), Hex(0xFF21263C), Hex(0xFF525D78), Hex(0xFF4459A5)),
        ["black"] = new(Hex(0xFF000000), Hex(0xFF141414), Hex(0xFF242424), Hex(0x1CFFFFFF), Hex(0xFFFFFFFF), Hex(0xFF9A9A9A), Hex(0xFFFF6A1F)),
        ["graphite"] = new(Hex(0xFF1C1C1E), Hex(0xFF2A2A2D), Hex(0xFF3A3A3E), Hex(0x22FFFFFF), Hex(0xFFF2F2F2), Hex(0xFFA0A0A5), Hex(0xFF0A84FF)),
        ["light"] = new(Hex(0xFFF4F4F6), Hex(0xFFFFFFFF), Hex(0xFFE7E7EB), Hex(0x1A000000), Hex(0xFF1B1B1B), Hex(0xFF68686E), Hex(0xFF0A64D8)),
        // Windows 11's own Fluent greys (what Files uses)
        ["windows-dark"] = new(Hex(0xFF202020), Hex(0xFF2C2C2C), Hex(0xFF3A3A3A), Hex(0x14FFFFFF), Hex(0xFFFFFFFF), Hex(0xFFC5C5C5), Hex(0xFF60CDFF)),
        ["windows-light"] = new(Hex(0xFFF3F3F3), Hex(0xFFF9F9F9), Hex(0xFFE5E5E5), Hex(0x0F000000), Hex(0xFF1B1B1B), Hex(0xFF5E5E5E), Hex(0xFF005FB8))
    };

    public static ThemePalette Current { get; private set; } = Presets[ThemeSettings.DefaultPreset];
    public static ThemeBrushes Brushes { get; private set; } = new(Current);
    public static bool IsDark => !Current.IsLight;

    public static void Start()
    {
        // UISettings reports both accent and light/dark changes. (Not SystemEvents: its handlers run
        // synchronously on the UI thread, which deadlocked quitting when DeskShell itself broadcast
        // a settings change.)
        try
        {
            _ui = new UISettings();
            _ui.ColorValuesChanged += (_, _) => Application.Current.Dispatcher.InvokeAsync(Refresh);
        }
        catch (Exception ex)
        {
            Log.Error("Can't follow Windows' theme and accent colour", ex);
        }
        Refresh(true);
    }

    /// <summary>Every DeskShell window registers its resources here so it gets the theme.</summary>
    public static void Use(ResourceDictionary resources)
    {
        if (!_windows.Contains(resources)) _windows.Add(resources);
        Put(resources, Current);
    }

    /// <summary>A closed window's resources no longer need updating (and shouldn't be kept alive).</summary>
    public static void Release(ResourceDictionary resources) => _windows.Remove(resources);

    internal static ThemePalette AppPalette(string? key) =>
        key != null && Presets.TryGetValue(key, out var palette) ? palette : Current;

    internal static void ApplyAppPalette(Window window, string? key)
    {
        var palette = AppPalette(key);
        Put(window.Resources, palette);
        ApplyFrame(new WindowInteropHelper(window).Handle, palette);
    }

    internal static void FollowAppPalette(Window window, Func<string?> key)
    {
        void Update() => ApplyAppPalette(window, key());
        Changed += Update;
        window.SourceInitialized += (_, _) => ApplyFrame(new WindowInteropHelper(window).Handle, AppPalette(key()));
        window.Closed += (_, _) => Changed -= Update;
    }

    /// <summary>Native captions are outside WPF's resource tree. Update them on the same palette change.</summary>
    internal static void FollowFrame(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            void Update() => ApplyFrame(handle, Current);
            Update();
            Changed += Update;
            window.Closed += (_, _) => Changed -= Update;
        };
    }

    internal static void ApplyFrame(IntPtr handle, ThemePalette palette)
    {
        if (handle == IntPtr.Zero) return;
        var dark = palette.IsLight ? 0 : 1;
        WmNative.DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        var bg = palette.Background;
        var caption = (uint)(bg.R | bg.G << 8 | bg.B << 16);
        WmNative.DwmSetWindowAttribute(handle, 35, ref caption, sizeof(uint));
    }

    /// <summary>Applies the saved theme again (after Save in settings, or Windows' colours changing).</summary>
    static string _dock = "", _island = "";
    public static void Refresh() => Refresh(false);
    internal static void Refresh(bool force)
    {
        // Windows mode may change even when a fixed DeskShell palette stays the same.
        ModeButton.Refresh();
        var theme = Source();
        var palette = DisplayPalette(theme);
        if (!force && _applied && palette == Current && _dock == theme.DockColour && _island == theme.IslandColour) return;
        _dock = theme.DockColour;
        _island = theme.IslandColour;
        Apply(palette);
        Changed?.Invoke();
    }

    /// <summary>Shows a draft inside its preview element.</summary>
    public static void Preview(ResourceDictionary resources, ThemePalette palette) => Put(resources, palette);

    public static bool UsesWindowsAccent(ThemeSettings theme) =>
        theme.WindowsAccent || (theme.Preset == "windows" && !theme.Colors.ContainsKey("accent"));

    public static ThemePalette Preset(string key)
    {
        if (key == "windows") key = Services.SystemToggles.IsDarkMode() ? "windows-dark" : "windows-light";
        return Presets.GetValueOrDefault(key ?? "", Presets["black"]);
    }

    /// <summary>The colours a theme comes to (preset, then your own colours, then Windows' accent if chosen).</summary>
    public static ThemePalette Resolve(ThemeSettings theme)
    {
        var p = Preset(theme.Preset);
        Color Own(string role, Color fallback) =>
            theme.Colors.TryGetValue(role, out var hex) && TryParse(hex, out var c) ? c : fallback;
        p = new ThemePalette(Own("background", p.Background), Own("card", p.Card), Own("raised", p.Raised), Own("edge", p.Edge),
            Own("text", p.Text), Own("textDim", p.TextDim), Own("accent", p.Accent));
        if (UsesWindowsAccent(theme))
            p = p with { Accent = WindowsAccent(p.IsLight) ?? p.Accent };
        return p;
    }

    // Keep Appearance editing the original palette, even when showing its opposite.
    internal static ThemePalette DisplayPalette(ThemeSettings theme, bool? dark = null)
    {
        var palette = Resolve(theme);
        if (!theme.MatchWindowsMode) return palette;
        var useDark = dark ?? Services.SystemToggles.IsDarkMode();
        if (palette.IsLight != useDark) return palette;
        var other = Preset(useDark ? "black" : "light");
        return UsesWindowsAccent(theme) ? other with { Accent = WindowsAccent(other.IsLight) ?? other.Accent } : other;
    }

    public static bool TryParse(string? hex, out Color color)
    {
        color = default;
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return false;
            color = (Color)ColorConverter.ConvertFromString(hex.Trim());
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string ToHex(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    static Color? WindowsAccent(bool light)
    {
        try { return ToWpf((_ui ?? new UISettings()).GetColorValue(light ? UIColorType.AccentDark1 : UIColorType.AccentLight2)); }
        catch { return null; }
    }

    static void Apply(ThemePalette p)
    {
        Current = p;
        Brushes = new ThemeBrushes(p);
        if (Application.Current != null) Put(Application.Current.Resources, p);
        foreach (var resources in _windows) Put(resources, p);
        _applied = true;
    }

    /// <summary>The palette under every resource name DeskShell's XAML uses.</summary>
    static void Put(ResourceDictionary resources, ThemePalette p)
    {
        void Set(string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }

        resources["AccentColor"] = p.Accent;
        Set("AccentBrush", p.Accent);
        Set("OnAccentBrush", p.OnAccent);
        Set("BgBrush", p.Background);
        Set("CardBrush", p.Card);
        Set("MenuBrush", p.Card);
        Set("TileBrush", p.Card);
        Set("TileHoverBrush", p.Raised);
        Set("SelectionBrush", ThemePalette.Mix(p.Background, ThemePalette.Over(p.Accent, p.Background), 0.18));
        Set("TilePressedBrush", ThemePalette.Mix(p.Raised, p.Background, 0.5));
        Set("EdgeBrush", p.Edge);
        Set("StrongEdgeBrush", p.TextDim with { A = 0x8C });
        Set("TextBrush", p.Text);
        Set("TextDimBrush", p.TextDim);
        Set("DockBrush", TryParse(_dock, out var dock) ? dock : p.Background with { A = 0xEB });
        Set("DimBrush", Hex(0x4D000000));
        Set("ZoneBrush", p.Background with { A = 0x40 });
        Set("ZoneActiveBrush", p.Accent with { A = 0x55 });
        Set("FieldBrush", p.Raised);
        Set("FieldFocusedBrush", p.Card);
        Set("ThumbOuterBrush", p.Raised);
        Set("FlashBrush", Hex(0x66F7A325));
        Set("DangerBrush", p.IsLight ? Hex(0xFFC42B1C) : Hex(0xFFFF948B));
        Set("OnDangerBrush", p.IsLight ? Colors.White : Colors.Black);
        Set("IslandBrush", TryParse(_island, out var island) ? island : p.Background);
        Set("IslandEdgeBrush", p.Edge);
        Set("RaisedBrush", p.Raised);
        Set("RaisedHoverBrush", p.RaisedHover);
        Set("FaintBrush", p.Faint);
    }

    static Color ToWpf(WinColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    static Color Hex(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}
