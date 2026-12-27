using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DeskShell.Services;
using Microsoft.Win32;

namespace DeskShell.Notch;

public sealed partial class NotchWindow
{
    readonly TextBlock _camera = UI.Glyph("\uE722", 13, UI.Accent);
    readonly TextBlock _agenda = UI.Label("", 12, true, UI.Accent);
    readonly StackPanel _wave = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer _levels = new(DispatcherPriority.Background);
    readonly Border[] _bars = new Border[8];
    long _checkCamera, _checkVolume, _showVolume;
    bool _cameraOn;
    int? _lastVolume;

    void BindActivity()
    {
        _camera.Visibility = _wave.Visibility = Visibility.Collapsed;
        _camera.Margin = new(0,0,5,0);
        _camera.ToolTip = "Camera in use";
        _wave.ToolTip = "Audio output · scroll to change volume";
        for (int i = 0; i < _bars.Length; i++)
        {
            _bars[i] = new Border { Background = _accent, Width = 2, Height = 3, CornerRadius = new(1), Margin = new(0,0,2,0) };
            _wave.Children.Add(_bars[i]);
        }
        _levels.Interval = TimeSpan.FromSeconds(1);
        _levels.Tick += (_, _) => CheckActivity();
        IsVisibleChanged += (_, _) => { if (IsVisible) _levels.Start(); else _levels.Stop(); };
        Closed += (_, _) => { _levels.Stop(); Planner.Current.Changed -= AgendaChanged; };
        Planner.Current.Changed += AgendaChanged;
        PreviewMouseWheel += (_, e) =>
        {
            if (_bar?.IsMouseOver == true) return; // Each Shell control handles its own wheel input.
            if (_expanded || _inPop || !Face.Activity || App.SensitiveHidden || e.Delta == 0 || AudioService.GetVolume() is not int volume) return;
            int value = Math.Clamp(volume + 2 * Math.Sign(e.Delta), 0, 100);
            AudioService.SetVolume(value);
            _lastVolume = value;
            _showVolume = Environment.TickCount64 + 1700;
            UpdateSide();
            e.Handled = true;
        };
    }

    void AgendaChanged()
    {
        if (_page is HomePage && !App.SensitiveHidden)
        {
            var plans = Planner.Current.Agenda(DateTime.Now).ToList();
            int tasks = plans.Count(p => p.Todo);
            var next = plans.FirstOrDefault(p => !p.Todo);
            string count = tasks == 0 ? "" : tasks == 1 ? "1 task" : $"{tasks} tasks";
            _agenda.Text = string.Join("   ·   ", new[] { count, next == null ? "" : $"{next.When}  {next.Title}" }.Where(s => s != ""));
            _agenda.ToolTip = _agenda.Text;
        }
        else _agenda.Text = "";
        if (IsVisible) UpdateSide();
    }

    void CheckActivity()
    {
        if (!IsVisible || App.SensitiveHidden) return;
        long now = Environment.TickCount64;
        if (_code != null && now >= _codeUntil) EndPop();
        if (!Face.Activity) return;
        bool compact = !_expanded && !_inPop;
        bool meter = compact && _canWave && _style.Breathing && SystemParameters.ClientAreaAnimation;
        var interval = TimeSpan.FromMilliseconds(meter ? 100 : 1000);
        if (_levels.Interval != interval) _levels.Interval = interval;
        if (now >= _checkCamera)
        {
            _checkCamera = now + 5000;
            _ = ReadCamera();
        }
        if (compact && now >= _checkVolume)
        {
            _checkVolume = now + 1000;
            var volume = AudioService.GetVolume();
            if (_lastVolume != null && volume != null && _lastVolume != volume) _showVolume = now + 1700;
            _lastVolume = volume;
            if (_showVolume > 0)
            {
                if (now >= _showVolume) _showVolume = 0;
                UpdateSide();
            }
        }
        if (meter && _canWave && AudioService.Peak() is float peak)
        {
            for (int i = 1; i < _bars.Length; i++) _bars[i-1].Height = _bars[i].Height;
            _bars[^1].Height = 3 + 17 * Math.Sqrt(peak);
            _wave.Visibility = Visibility.Visible;
            _side.Text = "";
        }
        else if (_wave.Visibility == Visibility.Visible) UpdateSide();
    }

    async Task ReadCamera()
    {
        bool active = await Task.Run(() =>
        {
            // Best effort. Some drivers and desktop apps do not report camera use to Windows.
            static bool Active(RegistryKey? key, int depth)
            {
                if (key == null) return false;
                if (key.GetValue("LastUsedTimeStart") is long start && start > 0 &&
                    key.GetValue("LastUsedTimeStop") is long stop && stop == 0) return true;
                if (depth > 0)
                    foreach (string name in key.GetSubKeyNames())
                    {
                        using var app = key.OpenSubKey(name);
                        if (Active(app, depth - 1)) return true;
                    }
                return false;
            }
            try
            {
                using var webcam = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam");
                return Active(webcam, 2);
            }
            catch { return false; }
        });
        if (_cameraOn == active) return;
        _cameraOn = active;
        if (IsVisible) UpdateSide();
    }
}
