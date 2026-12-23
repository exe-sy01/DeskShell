using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DeskShell.Notch;

public sealed partial class NotchWindow
{
    List<string>? _tabDraft;
    StackPanel _headerActions = null!;
    readonly StackPanel _editActions = new() { Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
    readonly Border _dropMarker = new() { Width = 2, Height = 24, CornerRadius = new CornerRadius(1),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        Background = UI.Accent, IsHitTestVisible = false, Visibility = Visibility.Hidden };
    Button[] _movable = [];
    int _source = -1, _target = -1;
    double _pressX;

    void BeginTabEdit()
    {
        _tabDraft = _style.Tabs.Prepend("home").Distinct().ToList();
        _leaveTimer.Stop();
        TakeFocus();
        _headerActions.Visibility = Visibility.Collapsed;
        _editActions.Visibility = Visibility.Visible;
        _headTitle.Text = "Drag tabs to reorder";
        BuildTabs();
        MarkTab();
        FocusEditableTab();
    }

    void FocusEditableTab(string? id = null)
    {
        var target = _tabs.Children.OfType<Button>().FirstOrDefault(b =>
            TabId(b) is not ("home" or "call") && (id == null || TabId(b) == id));
        Keyboard.Focus(target ?? (IInputElement)_tabs);
    }

    void EndTabEdit()
    {
        ClearDrag();
        _tabDraft = null;
        _headerActions.Visibility = Visibility.Visible;
        _editActions.Visibility = Visibility.Collapsed;
        _headTitle.Text = _page?.Title ?? "Home";
        BuildTabs();
        MarkTab();
    }

    void SaveTabEdit()
    {
        if (_tabDraft == null) return;
        if (_tabDraft.SequenceEqual(_style.Tabs)) { EndTabEdit(); return; }
        if (!App.Instance.UpdateNotchTabs(_tabDraft)) _headTitle.Text = "Couldn’t save the bar. Try Done again.";
    }

    static string TabId(Button button) => (string)((Border)button.Content).Tag;

    void WireTabDrag()
    {
        _tabs.Focusable = true;
        _tabs.PreviewKeyDown += (_, e) =>
        {
            if (_tabDraft != null && e.Key == Key.Enter)
            {
                SaveTabEdit();
                e.Handled = true;
                return;
            }
            if (_tabDraft == null || Keyboard.FocusedElement is not Button focused ||
                Keyboard.Modifiers != ModifierKeys.Alt || e.SystemKey is not (Key.Left or Key.Right)) return;
            var buttons = MovableTabs();
            var index = Array.IndexOf(buttons, focused);
            var dest = index + (e.SystemKey == Key.Left ? -1 : 1);
            if (index < 0 || dest < 0 || dest >= buttons.Length) return;
            MoveDraft(buttons, index, dest);
            BuildTabs();
            MarkTab();
            FocusEditableTab(TabId(focused));
            e.Handled = true;
        };
        _tabs.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_tabDraft == null) return;
            _movable = MovableTabs();
            _source = Array.FindIndex(_movable, b => b.IsMouseOver);
            if (_source < 0) return;
            _pressX = e.GetPosition(_tabs).X;
            Keyboard.Focus(_movable[_source]);
            _tabs.CaptureMouse();
            e.Handled = true;
        };
        _tabs.MouseMove += (_, e) =>
        {
            if (_source < 0 || !_tabs.IsMouseCaptured) return;
            var x = e.GetPosition(_tabs).X;
            if (_target < 0 && Math.Abs(x - _pressX) < SystemParameters.MinimumHorizontalDragDistance) return;
            var index = 0;
            for (var i = 0; i < _movable.Length; i++)
            {
                var slot = LayoutInformation.GetLayoutSlot(_movable[i]);
                if (i != _source && x >= slot.Left + slot.Width / 2) index++;
            }
            if (_target == index) return;
            _target = index;
            var dest = LayoutInformation.GetLayoutSlot(_movable[index]);
            _dropMarker.RenderTransform = new TranslateTransform(dest.Left, 0);
            _dropMarker.Visibility = Visibility.Visible;
            _movable[_source].Opacity = 0.38;
            for (var i = 0; i < _movable.Length; i++)
            {
                var offset = i > _source && i <= index ? -dest.Width : i >= index && i < _source ? dest.Width : 0;
                if (_movable[i].RenderTransform is not TranslateTransform shift)
                    _movable[i].RenderTransform = shift = new TranslateTransform();
                if (SystemParameters.ClientAreaAnimation)
                    shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(shift.X, offset, TimeSpan.FromMilliseconds(90)));
                else shift.X = offset;
            }
        };
        _tabs.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_source < 0 || _tabDraft == null) return;
            if (_target >= 0 && _target != _source)
            {
                MoveDraft(_movable, _source, _target);
            }
            var selected = TabId(_movable[_source]);
            ClearDrag();
            BuildTabs();
            MarkTab();
            FocusEditableTab(selected);
            e.Handled = true;
        };
        _tabs.LostMouseCapture += (_, _) => { if (_source >= 0) ClearDrag(); };
    }

    Button[] MovableTabs() => _tabs.Children.OfType<Button>().Where(b => TabId(b) is not ("home" or "call")).ToArray();

    void MoveDraft(Button[] buttons, int from, int to)
    {
        // Hidden or unrecognised tabs keep their positions in the stored order.
        var visible = buttons.Select(TabId).ToList();
        var draft = _tabDraft!;
        var slots = visible.Select(id => draft.IndexOf(id)).ToArray();
        var moved = visible[from];
        visible.RemoveAt(from);
        visible.Insert(to, moved);
        for (var i = 0; i < slots.Length; i++) draft[slots[i]] = visible[i];
    }

    void ClearDrag()
    {
        _source = _target = -1;
        if (_tabs.IsMouseCaptured) _tabs.ReleaseMouseCapture();
        _dropMarker.Visibility = Visibility.Hidden;
        foreach (var button in _movable) { button.Opacity = 1; button.RenderTransform = Transform.Identity; }
        _movable = [];
    }
}
