using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DeskShell;

public sealed record AppearanceProfile(ThemeSettings Theme, ClockFaceStyle Face, double DockHeight,
    string Glow, string[] Cards, List<string> Tabs, List<string> Controls, int[] Spans,
    bool Freeform, Dictionary<int, HomePosition> Positions)
{
    internal static AppearanceProfile Capture(Settings s) =>
        new(s.Theme, s.Notch.Face, s.DockHeight, s.Notch.GlowColor, s.Notch.HomeCards, s.Notch.Tabs, s.DockControls, s.Notch.HomeSpans,
            s.Notch.Freeform, s.Notch.Positions);

    internal void Apply(Settings s)
    {
        s.Theme = Theme;
        s.Notch.Face = Face;
        s.DockHeight = Math.Clamp(DockHeight, 40, 120);
        s.Notch.GlowColor = Glow;
        s.Notch.HomeCards = Cards;
        s.Notch.HomeSpans = Spans;
        s.Notch.Freeform = Freeform;
        s.Notch.Positions = Positions;
        s.Notch.Tabs = Tabs;
        s.DockControls = Controls;
    }
}

internal sealed partial class ControlCentre
{
    void Customise()
    {
        var draft = App.Settings.Clone();
        var profiles = Choose(draft.Looks.Keys.Order().ToArray(), -1);
        var name = Field("", 155);
        var editor = new StackPanel();
        var centre = Field(draft.CentreKey, 165);
        var park = Field(draft.ParkKey, 165);
        var privacy = Field(draft.PrivacyKey, 165);
        var translate = Field(draft.TranslateKey, 165);
        var errors = new HashSet<string>();
        void Save(bool asProfile)
        {
            var key = name.Text.Trim();
            if (errors.Count > 0) { Status("Check colour values for " + string.Join(", ", errors)); return; }
            if (asProfile && key.Length == 0) { Status("Name your preset first."); return; }
            var updated = App.Settings.Clone();
            AppearanceProfile.Capture(draft).Apply(updated);
            updated.CentreKey = centre.Text.Trim(); updated.ParkKey = park.Text.Trim();
            updated.PrivacyKey = privacy.Text.Trim(); updated.TranslateKey = translate.Text.Trim();
            if (updated.ShortcutProblem() is { } issue) { Status(issue); return; }
            if (asProfile) updated.Looks[key] = AppearanceProfile.Capture(draft);
            // Clone to keep saved profiles independent of live edits in the notch and dock.
            if (!App.Instance.ApplySettings(updated.Clone())) { Status("Could not save settings."); return; }
            Navigate(Tool.Style);
            Status(asProfile ? $"Saved and applied {key}." : "Changes applied.");
        }

        void Edit()
        {
            errors.Clear();
            editor.Children.Clear();
            var theme = draft.Theme;
            var notch = draft.Notch;
            var clock = Label(DateTime.Now.ToString("HH:mm"), 14, true);
            clock.HorizontalAlignment = HorizontalAlignment.Center;
            clock.Margin = default;
            var face = new Border { Child = clock, HorizontalAlignment = HorizontalAlignment.Center, BorderThickness = new Thickness(1) };
            var icons = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, VerticalAlignment = VerticalAlignment.Center };
            foreach (var glyph in new[] { "\uE80F", "\uE8B7", "\uE721", "\uE8D6", "\uE713" })
            {
                var icon = Label(glyph, 18, true);
                icon.FontFamily = new FontFamily("Segoe MDL2 Assets");
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icons.Children.Add(icon);
            }
            var dock = new Border { CornerRadius = new CornerRadius(13), Width = 240, Margin = new Thickness(0, 14, 0, 0),
                Child = icons };
            var preview = Card(face, dock);
            var swatches = new List<Action<ThemePalette>>();
            void Preview()
            {
                var p = ThemeManager.DisplayPalette(theme);
                ThemeManager.Preview(preview.Resources, p);
                foreach (var paint in swatches) paint(p);
                face.Width = notch.Face.Width; face.Height = notch.Face.Height;
                face.CornerRadius = new CornerRadius(notch.Face.Radius);
                clock.FontSize = notch.Face.FontSize;
                dock.Height = draft.DockHeight;
                face.Background = new SolidColorBrush(ThemeManager.TryParse(theme.IslandColour, out var f) ? f : p.Background);
                face.BorderBrush = new SolidColorBrush(ThemeManager.TryParse(notch.GlowColor, out var g) ? g : p.Accent);
                dock.Background = new SolidColorBrush(ThemeManager.TryParse(theme.DockColour, out var d) ? d : p.Background);
            }

            var palette = Choose(ThemeManager.PresetNames.Select(p => p.Label), Array.FindIndex(ThemeManager.PresetNames, p => p.Key == theme.Preset));
            palette.SelectionChanged += (_, _) =>
            {
                if (palette.SelectedIndex < 0) return;
                theme.Preset = ThemeManager.PresetNames[palette.SelectedIndex].Key;
                theme.Colors.Clear();
                theme.WindowsAccent = theme.MatchWindowsMode = false;
                Edit();
            };
            editor.Children.Add(Row(Label("Base palette"), palette, Btn("Reset preview", () => Navigate(Tool.Style))));
            editor.Children.Add(preview);
            var colours = Row();
            void Colour(string label, string initial, Action<string> set, string role = "background")
            {
                var field = Field(initial, 95);
                var dot = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1) };
                dot.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
                var picker = new Button { Style = (Style)FindResource("GhostButton"), Content = dot, Width = 30, Height = 32, ToolTip = "Pick " + label };
                picker.Click += (_, _) => SettingsWindow.PickColour(picker, field);
                swatches.Add(p => dot.Background = new SolidColorBrush(ThemeManager.TryParse(field.Text, out var c) ? c : p.Colour(role)));
                field.TextChanged += (_, _) =>
                {
                    var text = field.Text.Trim();
                    if (text != "" && !ThemeManager.TryParse(text, out _)) { errors.Add(label); Status("Invalid colour for " + label); return; }
                    errors.Remove(label);
                    Status("");
                    set(text);
                    Preview();
                };
                colours.Children.Add(new StackPanel { Children = { Label(label, 12), Row(picker, field) } });
            }
            foreach (var role in ThemeManager.Roles)
                Colour(role.Label, theme.Colors.GetValueOrDefault(role.Key, ""), hex =>
                {
                    if (hex.Length == 0) theme.Colors.Remove(role.Key);
                    else theme.Colors[role.Key] = hex;
                    theme.MatchWindowsMode = false;
                    if (role.Key == "accent") theme.WindowsAccent = false;
                }, role.Key);
            Colour("Dock", theme.DockColour, hex => theme.DockColour = hex);
            Colour("Notch", theme.IslandColour, hex => theme.IslandColour = hex);
            Colour("Glow", notch.GlowColor, hex => notch.GlowColor = hex.Length == 0 ? "#E040FB" : hex);
            editor.Children.Add(Card(Label("Colour overrides", 16, true), Label("Use #RRGGBB or #AARRGGBB. Leave blank to follow the palette."), colours));
            UIElement Range(string label, int min, int max, double value, Action<int> set)
            {
                var slider = new Slider { Width = 295, Minimum = min, Maximum = max, Value = value, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
                slider.SetResourceReference(StyleProperty, "FlatSlider");
                var amount = Label($"{value:0.#}");
                var title = Label(label); title.Width = 115;
                slider.ValueChanged += (_, _) => { set((int)slider.Value); amount.Text = $"{slider.Value:0}"; Preview(); };
                return Row(title, slider, amount);
            }
            editor.Children.Add(Card(Label("Geometry", 16, true),
                Range("Notch width", 112, 380, notch.Face.Width, v => notch.Face = notch.Face with { Width = v }),
                Range("Notch height", notch.Face.Date ? 40 : 28, 60, notch.Face.Height, v => notch.Face = notch.Face with { Height = v }),
                Range("Corners", 0, 30, notch.Face.Radius, v => notch.Face = notch.Face with { Radius = v }),
                Range("Clock text", 11, 24, notch.Face.FontSize, v => notch.Face = notch.Face with { FontSize = v }),
                Range("Dock height", 40, 120, draft.DockHeight, v => draft.DockHeight = v)));
            editor.Children.Add(HomeEditor(notch));
            Preview();
        }

        profiles.SelectionChanged += (_, _) =>
        {
            if (profiles.SelectedItem is not string id) return;
            name.Text = id;
            App.Settings.Clone().Looks[id].Apply(draft);
            Edit();
        };
        Add(Row(Btn("Apply changes", () => Save(false), true), Label("Preset name"), name, Btn("Save & apply preset", () => Save(true))),
            Row(Label("Load preset"), profiles, Btn("Delete preset", () =>
            {
                if (profiles.SelectedItem is not string id) return;
                var next = App.Settings.Clone();
                if (next.Looks.Remove(id) && App.Instance.ApplySettings(next)) Navigate(Tool.Style);
            })), editor, Card(Label("Global shortcuts", 16, true), Label("Clear a shortcut to disable it."),
                Row(Label("Centre"), centre, Label("Park"), park), Row(Label("Privacy"), privacy, Label("Translate"), translate)),
            Row(Btn("Apply changes", () => Save(false), true)));
        Edit();
    }

    static Border HomeEditor(NotchStyle notch)
    {
        string[] options = [.. NotchStyle.DefaultCards, "Planner", "Quick settings", .. Titles, "Empty", "Open file or app…"];
        string[] spans = ["1 × 1", "2 × 1", "3 × 1", "1 × 2", "2 × 2", "3 × 2"];
        if (notch.HomeCards is not { Length: 6 }) notch.HomeCards = [.. NotchStyle.DefaultCards];
        if (notch.HomeSpans is not { Length: 6 }) notch.HomeSpans = new int[6];
        var grid = new Grid();
        for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new());
        for (int i = 0; i < 2; i++) grid.RowDefinitions.Add(new() { Height = new GridLength(138) });
        string dragId = Guid.NewGuid().ToString("N");
        int origin = -1;
        var freeform = new CheckBox { IsChecked = notch.Freeform, Content = Label("Freeform placement", 14, true), VerticalContentAlignment = VerticalAlignment.Center };
        var surface = new Canvas { Width = 732, Height = 252, ClipToBounds = true };
        surface.SetResourceReference(Panel.BackgroundProperty, "BgBrush");
        var map = new Viewbox { Child = surface };
        var hint = Label("Drag a card to move it or its bottom-right corner to resize. Later slots appear on top.");
        void RenderSurface()
        {
            map.Visibility = hint.Visibility = notch.Freeform ? Visibility.Visible : Visibility.Collapsed;
            surface.Children.Clear();
            if (!notch.Freeform) return;
            foreach (var (slot, width, height) in notch.HomeLayout())
            {
                var title = notch.HomeCards[slot];
                if (title == "Empty") continue;
                var pos = notch.Position(slot, width, height);
                var move = new Thumb { Opacity = 0, Cursor = Cursors.SizeAll };
                var resize = new Thumb { Width = 21, Height = 21, Cursor = Cursors.SizeNWSE, VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0 };
                var caption = Label($"{slot + 1}    {Path.GetFileName(title)}", 15, true);
                caption.HorizontalAlignment = HorizontalAlignment.Center;
                var grip = Label("◢", 15);
                grip.HorizontalAlignment = HorizontalAlignment.Right;
                grip.VerticalAlignment = VerticalAlignment.Bottom;
                var tile = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                    Child = new Grid { Children = { caption, grip, move, resize } } };
                tile.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
                tile.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                surface.Children.Add(tile);
                void Layout()
                {
                    Canvas.SetLeft(tile, pos.X * surface.Width + 3);
                    Canvas.SetTop(tile, pos.Y * surface.Height + 3);
                    tile.Width = pos.Width * surface.Width - 6;
                    tile.Height = pos.Height * surface.Height - 6;
                }
                move.DragDelta += (_, e) =>
                {
                    notch.Positions[slot] = pos = (pos with { X = pos.X + e.HorizontalChange / surface.Width,
                        Y = pos.Y + e.VerticalChange / surface.Height }).Bound();
                    Layout();
                };
                resize.DragDelta += (_, e) =>
                {
                    notch.Positions[slot] = pos = (pos with { Width = Math.Min(1 - pos.X, pos.Width + e.HorizontalChange / surface.Width),
                        Height = Math.Min(1 - pos.Y, pos.Height + e.VerticalChange / surface.Height) }).Bound();
                    Layout();
                };
                Layout();
            }
        }
        freeform.Click += (_, _) => { notch.Freeform = freeform.IsChecked == true; RenderSurface(); };
        void Render()
        {
            grid.Children.Clear();
            RenderSurface();
            foreach (var (slot, width, height) in notch.HomeLayout())
            {
                var value = notch.HomeCards[slot];
                var app = Path.IsPathFullyQualified(value);
                string[] names = app ? [.. options, Path.GetFileName(value)] : options;
                var choice = Choose(names, app ? names.Length - 1 : Array.IndexOf(options, value), double.NaN);
                choice.ToolTip = value;
                choice.SelectionChanged += (_, _) =>
                {
                    if (choice.SelectedIndex < 0 || choice.SelectedIndex >= options.Length) return;
                    if (choice.SelectedIndex == options.Length - 1)
                    {
                        var pick = new OpenFileDialog { Title = "Choose a file, shortcut or application" };
                        if (pick.ShowDialog() == true) notch.HomeCards[slot] = pick.FileName;
                    }
                    else notch.HomeCards[slot] = (string)choice.SelectedItem;
                    Render();
                };
                var sizes = spans.Where((_, i) => i % 3 + slot % 3 < 3 && i / 3 + slot / 3 < 2).ToList();
                var size = Choose(sizes, sizes.IndexOf(spans[width - 1 + (height - 1) * 3]), double.NaN);
                size.SelectionChanged += (_, _) =>
                {
                    if (size.SelectedItem is not string selected) return;
                    notch.HomeSpans[slot] = Array.IndexOf(spans, selected);
                    Render();
                };
                var handle = Label($"⠿    Slot {slot + 1}", 12, true);
                handle.Cursor = Cursors.SizeAll;
                handle.MouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed || origin != -1) return;
                    origin = slot;
                    try { DragDrop.DoDragDrop(handle, new DataObject("DeskShell.Card", dragId), DragDropEffects.Move); }
                    finally { origin = -1; }
                };
                var tile = Card(handle, choice, size);
                tile.Padding = new Thickness(7, 2, 7, 2);
                tile.SetResourceReference(Border.BackgroundProperty, "BgBrush");
                tile.AllowDrop = true;
                tile.Drop += (_, e) =>
                {
                    if (origin < 0 || origin == slot || e.Data.GetData("DeskShell.Card") as string != dragId) return;
                    var cards = notch.HomeCards;
                    (cards[slot], cards[origin]) = (cards[origin], cards[slot]);
                    Render();
                };
                Grid.SetRow(tile, slot / 3); Grid.SetColumn(tile, slot % 3);
                Grid.SetColumnSpan(tile, width); Grid.SetRowSpan(tile, height);
                grid.Children.Add(tile);
            }
        }
        Render();
        return Card(Label("Notch home layout", 16, true),
            Label("Drag the slot headings to swap cards. Larger cards cover adjacent slots until you shrink them again."),
            grid, Row(freeform, Btn("Reset positions", () => { notch.Positions.Clear(); RenderSurface(); }), Btn("Reset slots", () =>
            {
                notch.HomeCards = [.. NotchStyle.DefaultCards]; notch.HomeSpans = new int[6]; notch.Positions.Clear(); Render();
            })), hint, map, Label("Presets also remember your notch tab and dock control order."));
    }
}
