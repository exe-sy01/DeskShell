using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskShell;

internal static class OnboardingSmoke
{
    internal static void Run(Action<bool, string> require)
    {
        var directory = Directory.CreateTempSubdirectory("DeskShellSetup-");
        var path = Path.Combine(directory.FullName, "settings.json");
        try
        {
            var palette = ThemeManager.Current;
            var original = App.Settings;
            var fresh = Settings.LoadFrom(path);
            require(!fresh.SetupCompleted && !File.Exists(path), "First launch prepares a draft without creating settings");
            var edited = fresh.Clone();
            edited.QuitHotkey = "Windows+E";
            require(edited.ShortcutProblem()?.Contains("File explorer") == true, "DeskShell's Win+E hook cannot swallow Quit");
            var cancelled = Open(path, false, window =>
            {
                Capture(window, "desktop");
                window.Taskbar.IsChecked = true;
                window.Pill.IsChecked = true;
                window.Close();
            });
            require(cancelled == null && !File.Exists(path), "Closing setup leaves a new profile unconfigured");

            fresh.DockPins.Add(new DockPin { Name = "Keep me", Target = "fixture" });
            fresh.Notch.Tabs = ["home", "notes", "windows"];
            fresh.Theme.Colors["accent"] = "#FFAACC";
            var legacy = JsonSerializer.SerializeToNode(fresh)!.AsObject();
            legacy.Remove("SetupCompleted");
            File.WriteAllText(path, legacy.ToJsonString());
            var before = File.ReadAllText(path);
            var completed = Open(path, false, window =>
            {
                require(window.Notch.IsChecked == true && window.Themes.Children.OfType<RadioButton>().First().IsChecked == true,
                    "Setup starts from the saved layout and custom colours");
                window.Pill.IsChecked = true;
                window.Taskbar.IsChecked = true;
                window.Themes.Children.OfType<RadioButton>().Single(r => AutomationProperties.GetName(r) == "Porcelain").IsChecked = true;
                require(ThemeManager.Current == palette && original == App.Settings, "Preview leaves the application theme and settings alone");
                Click(window.Next);
                window.Files.IsChecked = false;
                window.Search.IsChecked = false;
                Capture(window, "tools");
                Click(window.Next);
                require(!window.SearchKey.IsEnabled, "File search off disables the search shortcut");
                window.HomeKey.Text = "Alt+Space+K";
                Click(window.Next);
                require(window.KeysPage.IsVisible && window.Problem.Text.Length > 0, "A shortcut with two keys is rejected");
                window.HomeKey.Text = "Shift+Control+Alt+Q";
                Click(window.Next);
                require(window.KeysPage.IsVisible && window.Problem.Text.Contains("same shortcut"), "Reordered and aliased shortcut conflicts are caught");
                window.HomeKey.Text = "Alt+F";
                Capture(window, "shortcuts");
                Click(window.Next);
                Click(window.Back);
                require(window.HomeKey.Text == "Alt+F", "Back keeps edits");
                Click(window.Next);
                window.StartAtLogin.IsChecked = true;
                require(window.ReviewPage.IsVisible && window.LayoutSummary.Text.Contains("Classic island") &&
                    window.KeysSummary.Text.Contains("Alt+F") && File.ReadAllText(path) == before, "Review reflects the draft without saving it");
                Capture(window, "review");
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Click(window.Next);
                    require(window.IsVisible && window.Problem.Text.Length != 0 && !((Settings)window.DataContext).SetupCompleted,
                        "Failed replacement blocks activation and leaves setup open for retry");
                }
                require(File.ReadAllText(path) == before, "A failed save preserves the prior file");
                Click(window.Next);
            });
            require(completed?.SetupCompleted == true, "Only successful Enable passes the startup gate");
            var saved = App.PrepareSettings(path, false)!;
            require(saved.SetupCompleted && saved.StartWithWindows && !saved.UseNotch && saved.ShowWindowsTaskbar &&
                !saved.UseDeskShellFiles && !saved.FileSearch && saved.ActiveSearchHotkey == "" && saved.SearchHotkey == "Alt+F" &&
                saved.ShellHotkey == "Alt+F" && saved.Theme.Preset == "porcelain", "Completed profile skips setup and restores the selected settings");
            require(saved.DockPins.Single().Target == "fixture" && saved.Notch.Tabs.SequenceEqual(fresh.Notch.Tabs), "Pins and custom tab order survive setup");
            before = File.ReadAllText(path);
            require(Open(path, true, window => { window.Notch.IsChecked = true; window.Close(); }) == null &&
                File.ReadAllText(path) == before, "Cancelling --setup preserves a completed profile byte for byte");

            foreach (var broken in new[] { "{", "null", "{\"Theme\":null}" })
            {
                File.WriteAllText(path, broken);
                try { App.PrepareSettings(path, false); throw new InvalidOperationException("Invalid profile accepted"); }
                catch (JsonException) { require(File.ReadAllText(path) == broken, "Unreadable settings are preserved"); }
            }
        }
        finally { directory.Delete(true); }
    }

    static Settings? Open(string path, bool repeat, Action<OnboardingWindow> edit)
    {
        Exception? failure = null;
        var action = Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var window = Application.Current.Windows.OfType<OnboardingWindow>().Single();
            try { edit(window); }
            catch (Exception ex) { failure = ex; }
            finally { if (window.IsVisible) window.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        var result = App.PrepareSettings(path, repeat);
        if (failure != null) throw new InvalidOperationException("Onboarding interaction failed", failure);
        if (action.Status != DispatcherOperationStatus.Completed) throw new InvalidOperationException("Expected a setup dialog");
        return result;
    }

    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    static void Capture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("DESKSHELL_SETUP_SCREENSHOTS") is not { Length: > 0 } folder) return;
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(folder);
        using var output = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(output);
    }
}
