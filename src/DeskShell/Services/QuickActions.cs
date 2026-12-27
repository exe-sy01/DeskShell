using System.Globalization;
using System.Windows;

namespace DeskShell.Services;

internal sealed record QuickAction(string Name, string Glyph, Action Run, string? Detail = null, bool AfterApps = false);

/// <summary>Both search boxes build local suggestions. Actions run only on selection.</summary>
internal static class QuickActions
{
    static readonly (string Name, string Page)[] Pages =
    [
        ("Display","display"), ("Sound","sound"), ("Volume mixer","apps-volume"), ("Bluetooth","bluetooth"),
        ("Wi-Fi","network-wifi"), ("Network","network"), ("Power","powersleep"), ("Storage","storagesense"),
        ("Installed apps","appsfeatures"), ("Startup apps","startupapps"), ("Notifications","notifications"),
        ("Personalisation","personalization"), ("Background","personalization-background"), ("Colours","colors"),
        ("Mouse","mousetouchpad"), ("Keyboard","easeofaccess-keyboard"), ("Clipboard","clipboard"),
        ("Windows Update","windowsupdate"), ("Privacy","privacy"), ("Accounts","yourinfo"), ("About this PC","about")
    ];

    static readonly Dictionary<string,(string Label, string Address)> Searches = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gh"] = ("GitHub", "https://github.com/search?q="),
        ["yt"] = ("YouTube", "https://www.youtube.com/results?search_query="),
        ["web"] = ("Web", "https://www.google.com/search?q="),
        ["wiki"] = ("Wikipedia", "https://en.wikipedia.org/wiki/Special:Search?search=")
    };

    internal static string? WebTarget(string prefix, string terms) =>
        Searches.TryGetValue(prefix, out var search) && terms.Length is > 0 and <= 2048
            ? search.Address + Uri.EscapeDataString(terms) : null;

    internal static IEnumerable<QuickAction> Find(string query, bool files)
    {
        query = query.Trim();
        if (query.Length is 0 or > 2100) yield break;
        var split = query.Split(' ', 2, StringSplitOptions.TrimEntries);
        string key = split[0].ToLowerInvariant(), rest = split.Length > 1 ? split[1] : "";
        if (key is "snip" or "screenshot" or "capture")
            yield return new("Take a screenshot", "\uE722", () => App.Instance.Snip(), "Drag, annotate or save");
        if (WebTarget(key, rest) is { } url)
        {
            yield return new($"Search {Searches[key].Label}", "\uE774", () => ToolsMenu.Run(url), rest);
            yield break;
        }
        if (files && (key is "file" or "files") && rest.Length != 0)
        {
            yield return new("Search files", "\uE8B7", () => App.Instance.OpenFileSearch(rest), rest);
            yield break;
        }
        if (key is "timer" or "focus")
        {
            if (rest.Length == 0 && FocusTimer.Current != FocusTimer.Phase.Ready)
            {
                yield return new(FocusTimer.Running ? "Pause" : "Resume", "\uE916", FocusTimer.Toggle, FocusTimer.Text);
                yield return new("Cancel timer", "\uE711", FocusTimer.Reset);
                yield break;
            }
            int duration = key == "focus" ? App.Settings.Notch.FocusMinutes : 10;
            if (rest.Length == 0 || int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out duration) && duration is >= 1 and <= 180)
            {
                bool focus = key == "focus";
                var replace = FocusTimer.Current != FocusTimer.Phase.Ready ? "Replace with " : "";
                yield return new($"{replace}{duration} min {(focus ? "focus" : "timer")}", "\uE916",
                    () => FocusTimer.StartMinutes(duration, focus), focus ? "Followed by a break" : "One countdown");
            }
            yield break;
        }
        if (Calculator.Evaluate(query) is { } result)
        {
            yield return new(result, "\uE8EF", () => Clipboard.SetDataObject(result, true), "Copy result");
            yield break;
        }
        bool settings = key is "settings" or "setting";
        string match = settings ? rest : query;
        if (!settings && query.Length < 3) yield break;
        if (settings && rest.Length == 0)
        {
            yield return new("DeskShell settings", "\uE713", App.Instance.ShowSettings);
            yield return new("Windows settings", "\uE713", () => ToolsMenu.WindowsSettings());
        }
        if (match.Length > 0 && "DeskShell settings".Contains(match, StringComparison.OrdinalIgnoreCase))
            yield return new("DeskShell settings", "\uE713", App.Instance.ShowSettings, AfterApps: !settings);
        foreach (var (label, page) in Pages.Where(p => p.Name.Contains(match, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Name.StartsWith(match, StringComparison.OrdinalIgnoreCase)).Take(settings ? Pages.Length : 3))
            yield return new(label, "\uE713", () => ToolsMenu.WindowsSettings(page), "Windows settings", AfterApps: !settings);
    }
}

// Small bounded decimal grammar. No scripts, process launches or evaluation of arbitrary input.
internal sealed class Calculator(string text)
{
    int _at;
    public static string? Evaluate(string input)
    {
        if (input.Length is 0 or > 180 || input[0] != '=' && input.IndexOfAny(['+', '-', '*', '/', '%', '×', '÷']) < 0) return null;
        var parser = new Calculator(input);
        parser.Take('=');
        try
        {
            var value = parser.Sum();
            parser.Space();
            return parser._at == input.Length ? value.ToString("0.############################", CultureInfo.InvariantCulture) : null;
        }
        catch (Exception e) when (e is FormatException or ArithmeticException) { return null; }
    }

    void Space() { while (_at < text.Length && char.IsWhiteSpace(text[_at])) _at++; }
    bool Take(char c)
    {
        Space();
        if (_at >= text.Length || text[_at] != c) return false;
        _at++;
        return true;
    }

    decimal Sum()
    {
        var value = Product();
        while (true)
            if (Take('+')) value += Product();
            else if (Take('-')) value -= Product();
            else return value;
    }

    decimal Product()
    {
        var value = Factor();
        while (true)
            if (Take('*') || Take('×')) value *= Factor();
            else if (Take('/') || Take('÷')) value /= Factor();
            else return value;
    }

    decimal Factor()
    {
        if (Take('-')) return -Factor();
        if (Take('+')) return Factor();
        decimal value;
        if (Take('('))
        {
            value = Sum();
            if (!Take(')')) throw new FormatException();
        }
        else
        {
            int start = _at;
            while (_at < text.Length && (char.IsAsciiDigit(text[_at]) || text[_at] == '.')) _at++;
            value = decimal.Parse(text.AsSpan(start, _at - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }
        return Take('%') ? value / 100 : value;
    }
}
