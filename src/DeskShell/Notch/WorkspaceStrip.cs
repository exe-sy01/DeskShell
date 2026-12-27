using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeskShell.Services;

namespace DeskShell.Notch;

internal sealed class WorkspaceStrip : Border
{
    const int Pitch = 29;
    readonly int _limit;
    readonly StackPanel _numbers = new() { Orientation = Orientation.Horizontal };
    readonly TranslateTransform _slide = new();
    readonly Border _highlight;
    Guid[] _ids = [];
    int _first = -1, _current = -1;

    internal WorkspaceStrip(int limit)
    {
        _limit = limit;
        CornerRadius = new CornerRadius(15);
        Margin = new Thickness(3, 0, 3, 0);
        Background = UI.Raised;
        Height = 30;
        _highlight = new Border { Width = Pitch, Height = 26, CornerRadius = new CornerRadius(13),
            HorizontalAlignment = HorizontalAlignment.Left, Background = UI.Accent, RenderTransform = _slide,
            IsHitTestVisible = false, Visibility = Visibility.Hidden };
        Child = new Grid { Margin = new Thickness(2, 0, 2, 0), Children = { _highlight, _numbers } };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) DesktopSwitcher.Listen(Update);
            else DesktopSwitcher.Unlisten(Update);
        };
        MouseWheel += (_, e) =>
        {
            DesktopSwitcher.Relative(-Math.Sign(e.Delta));
            e.Handled = true;
        };
        PreviewMouseRightButtonUp += (_, e) =>
        {
            var menu = new ContextMenu();
            for (int i = 0; i < _ids.Length; i++)
            {
                var id = _ids[i];
                var item = new MenuItem { Header = $"Workspace {i + 1}", IsChecked = i == _current };
                item.Click += (_, _) => DesktopSwitcher.Select(id);
                menu.Items.Add(item);
            }
            if (_ids.Length > 0) menu.Items.Add(new Separator());
            var create = new MenuItem { Header = "New Windows desktop" };
            create.Click += (_, _) => DesktopSwitcher.Create();
            menu.Items.Add(create);
            menu.IsOpen = true;
            e.Handled = true;
        };
    }

    void Update() => Display(DesktopSwitcher.Ids, DesktopSwitcher.Current);

    internal void Display(Guid[] ids, int current)
    {
        int first = Math.Clamp(current - _limit / 2, 0, Math.Max(0, ids.Length - _limit));
        bool rebuild = first != _first || !_ids.AsSpan().SequenceEqual(ids);
        if (rebuild)
        {
            _ids = ids;
            _first = first;
            _numbers.Children.Clear();
            if (ids.Length == 0)
            {
                _numbers.Children.Add(UI.Round("\uE76B", 28, () => DesktopSwitcher.Relative(-1), "Previous desktop"));
                _numbers.Children.Add(UI.Round("\uE76C", 28, () => DesktopSwitcher.Relative(1), "Next desktop"));
            }
            for (int i = first; i < Math.Min(ids.Length, first + _limit); i++)
            {
                var id = ids[i];
                var text = UI.Label((i + 1).ToString(), 13, true);
                text.HorizontalAlignment = HorizontalAlignment.Center;
                var area = new Border { Width = Pitch, Height = 26, Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(13), Child = text };
                var button = new Button { Content = area, Template = UI.Bare(), Cursor = Cursors.Hand,
                    Focusable = false, ToolTip = $"Workspace {i + 1} · Scroll to switch · Right-click for all desktops" };
                AutomationProperties.SetName(button, $"Workspace {i + 1}");
                button.Click += (_, _) => DesktopSwitcher.Select(id);
                button.MouseEnter += (_, _) => { if (_current < 0 || id != _ids[_current]) area.Background = UI.RaisedHover; };
                button.MouseLeave += (_, _) => area.Background = Brushes.Transparent;
                _numbers.Children.Add(button);
            }
        }
        if (ids.Length > 0)
        {
            for (int i = 0; i < _numbers.Children.Count; i++)
            {
                var button = (Button)_numbers.Children[i];
                var area = (Border)button.Content;
                bool active = i + first == current;
                area.Background = Brushes.Transparent;
                ((TextBlock)area.Child).Foreground = active ? ThemeManager.Brushes.OnAccent : UI.Text;
                AutomationProperties.SetItemStatus(button, active ? "Active" : "");
            }
        }
        _highlight.Visibility = current >= 0 ? Visibility.Visible : Visibility.Hidden;
        var target = (current - first) * Pitch;
        double from = _slide.X;
        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        _slide.X = target;
        if (current >= 0 && _current >= 0 && current != _current && DesktopSwitcher.Animate && IsVisible)
            _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(215))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        _current = current;
    }
}
