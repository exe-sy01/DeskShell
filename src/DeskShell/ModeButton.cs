using System.Windows.Automation;
using System.Windows.Controls;
using DeskShell.Services;

namespace DeskShell;

/// <summary>The dock and the notch both show the mode a click will switch to.</summary>
internal static class ModeButton
{
    static event Action<bool>? Changed;

    internal static void Attach(Button button, TextBlock icon)
    {
        void Update(bool dark)
        {
            var glyph = dark ? "\uE706" : "\uE708";
            if (icon.Text == glyph) return;
            icon.Text = glyph;
            var action = dark ? "Switch to light mode" : "Switch to dark mode";
            AutomationProperties.SetName(button, action);
            button.ToolTip = $"{action}\nRight-click for Dock settings";
        }

        Update(SystemToggles.IsDarkMode());
        button.Loaded += (_, _) =>
        {
            Changed += Update;
            Update(SystemToggles.IsDarkMode());
        };
        button.Unloaded += (_, _) => Changed -= Update;
        button.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            App.Instance.ShowDockSettings();
        };
    }

    internal static void Refresh(bool? dark = null) => Changed?.Invoke(dark ?? SystemToggles.IsDarkMode());

    internal static async Task<string?> ToggleAsync()
    {
        try { return await SystemToggles.SetDarkModeAsync(!SystemToggles.IsDarkMode()); }
        catch (Exception ex)
        {
            Log.Error("Could not change Windows mode", ex);
            return "Couldn’t change the Windows theme.";
        }
    }
}
