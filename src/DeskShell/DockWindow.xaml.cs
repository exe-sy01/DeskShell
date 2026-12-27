using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using DeskShell.Services;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.WindowsTasks;

namespace DeskShell;

/// <summary>
/// The slim dock at the bottom of a monitor: the shell button, pinned items, then open windows.
/// It keeps its strip of the screen free (see WorkAreaReserver) and hides itself while a
/// fullscreen app (a game) is running.
/// </summary>
public partial class DockWindow : AppBarWindow
{
    readonly ICollectionView? _windows;
    readonly DockAutoHide _autoHide;

    public DockWindow(ShellManager shell, AppBarScreen screen, double height)
        // AppBarMode.None: the dock floats instead of registering as an app bar; WorkAreaReserver
        // keeps its strip free. (Registering made Explorer's hidden taskbar flicker on startup.)
        : base(shell.AppBarManager, shell.ExplorerHelper, shell.FullScreenHelper, screen,
            App.Settings.Floating.Top ? AppBarEdge.Top : AppBarEdge.Bottom, AppBarMode.None,
            height + (App.Settings.Floating.Top ? App.IslandInset(screen) : 0))
    {
        InitializeComponent();
        var style = App.Settings.DockStyle;
        Resources["DockTitleVisibility"] = style.WindowTitles ? Visibility.Visible : Visibility.Collapsed;
        var system = new DockSystemPanel(App.Settings, () => Notch.TrayPage.Icons(shell));
        var layout = App.Settings.Floating;
        var inset = layout.Top ? App.IslandInset(screen) : 0;
        DockRow.Margin = new Thickness(6, inset, 6, 0);
        _autoHide = new DockAutoHide(this, system, screen.Bounds, WindowManagement.WmNative.ScaleFor(screen.HMonitor),
            height, style.RevealZone, layout.Top, inset, style.Overlap ? HasOverlap : null, () => _preview != null);
        if (App.DockAutoHidesOn(screen.HMonitor) || App.Fullscreen?.IsCovered(screen.HMonitor) == true) Opacity = 0;
        var host = style.SeparateSystem || layout.Enabled ? SystemPill : InlineSystem;
        host.Child = system;
        if (layout.Enabled) BuildIslands(layout);
        EnableDockInput(layout);
        void SizeDock()
        {
            // Limit scaling on narrow screens so even a full system strip leaves room for apps.
            var scale = Math.Min(Math.Clamp(height / 64, 0.72, 1.75), Math.Max(0.6, ActualWidth / 620));
            DockRow.LayoutTransform = new ScaleTransform(scale, scale);
            if (layout.Enabled) FitIslands(scale);
        }
        SizeChanged += (_, _) => SizeDock();
        SizeDock();
        // The right-hand pill reserves its space first. Centre apps on the monitor whenever they fit.
        if (style.SeparateSystem && !layout.Enabled)
        {
            void CentreApps(object sender, SizeChangedEventArgs args)
            {
                var right = SystemPill.DesiredSize.Width;
                var spare = DockRow.ActualWidth - Pill.ActualWidth - right;
                Pill.RenderTransform = new TranslateTransform(Math.Max(0, Math.Min(right, spare)) / 2, 0);
            }
            DockRow.SizeChanged += CentreApps;
            Pill.SizeChanged += CentreApps;
            SystemPill.SizeChanged += CentreApps;
        }
        system.SizeChanged += (_, _) => host.Visibility = system.ActualWidth > 0 ? Visibility.Visible : Visibility.Collapsed;
        host.Visibility = system.Children.OfType<Button>().Any(button => button.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;

        _windows = shell.Tasks.CreateGroupedWindowsCollection();
        if (_windows != null)
        {
            _windows.Filter = IncludeWindow;
            if (_windows is ICollectionViewLiveShaping live)
            {
                live.IsLiveFiltering = true;
                live.LiveFilteringProperties.Add(nameof(ApplicationWindow.ShowInTaskbar));
                live.LiveFilteringProperties.Add(nameof(ApplicationWindow.HMonitor));
            }
        }
        WindowList.ItemsSource = _windows;
        PinList.ItemsSource = DockPins.Items;
        PinList.PreviewMouseUp += NewWindowOnMiddleClick;
        WindowList.PreviewMouseUp += NewWindowOnMiddleClick;
        var windowChanges = _windows as INotifyCollectionChanged;
        void WindowsChanged(object? sender, NotifyCollectionChangedEventArgs args) => UpdatePinDivider();
        if (windowChanges != null) windowChanges.CollectionChanged += WindowsChanged;
        UpdatePinDivider();

        DockPins.Changed += OnPinsChanged;
        if (App.Fullscreen != null) App.Fullscreen.Changed += UpdateVisibility;
        Closed += (_, _) =>
        {
            _autoHide.Dispose();
            StopIslands();
            CancelMove();
            ClosePreview();
            DockPins.Changed -= OnPinsChanged;
            if (windowChanges != null) windowChanges.CollectionChanged -= WindowsChanged;
            if (App.Fullscreen != null) App.Fullscreen.Changed -= UpdateVisibility;
        };
        Loaded += (_, _) => UpdateVisibility();
        SourceInitialized += (_, _) => Native.MakeNonActivating(new WindowInteropHelper(this).Handle);
    }

    bool IncludeWindow(object item)
    {
        if (item is not ApplicationWindow window || !window.ShowInTaskbar) return false;
        // A pinned app's windows live on its pin.
        if (DockPins.IsPinned(window)) return false;
        // With a dock on every monitor, each dock lists the windows on its own monitor.
        return !App.Settings.DockOnAllMonitors || window.HMonitor == Screen.HMonitor;
    }

    void OnPinsChanged()
    {
        _windows?.Refresh();
        UpdatePinDivider();
    }

    /// <summary>The line between pins and windows only shows when there's something on both sides.</summary>
    void UpdatePinDivider() =>
        PinDivider.Visibility = DockPins.Items.Count > 0 && _windows is { IsEmpty: false } ? Visibility.Visible : Visibility.Collapsed;

    void ShellButton_Click(object sender, RoutedEventArgs e) => App.Instance.ToggleShell();

    void DockSettings_Click(object sender, RoutedEventArgs e) => App.Instance.ShowDockSettings();

    void Apps_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Account for the space the two arrows release when the last window fits again.
        var extra = PreviousApps.Visibility == Visibility.Visible ? PreviousApps.Width + NextApps.Width : 0;
        PreviousApps.Visibility = NextApps.Visibility = Apps.ScrollableWidth > extra + 0.5 ? Visibility.Visible : Visibility.Collapsed;
        PreviousApps.IsEnabled = Apps.HorizontalOffset > 0;
        NextApps.IsEnabled = Apps.HorizontalOffset < Apps.ScrollableWidth;
    }

    void ScrollApps_Click(object sender, RoutedEventArgs e) =>
        Apps.ScrollToHorizontalOffset(Apps.HorizontalOffset + (sender == NextApps ? 1 : -1) * Math.Max(44, Apps.ViewportWidth * 0.75));

    void Apps_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Apps.ScrollableWidth <= 0) return;
        Apps.ScrollToHorizontalOffset(Apps.HorizontalOffset - Math.Sign(e.Delta) * 88);
        e.Handled = true;
    }

    // ---------- pinned items ----------

    internal void ActivateSlot(int index, bool launch)
    {
        if (index < 0) return;
        if (index < DockPins.Items.Count)
        {
            var pin = DockPins.Items[index];
            if (launch) DockPins.Launch(pin.Pin);
            else DockPins.Activate(pin);
        }
        else if (_windows?.OfType<ApplicationWindow>().ElementAtOrDefault(index - DockPins.Items.Count) is { } window)
        {
            if (launch) DockPins.NewWindow(window);
            else TaskCommands.Activate.Execute(window);
        }
    }

    static void NewWindowOnMiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || e.OriginalSource is not FrameworkElement element) return;
        if (element.DataContext is DockPinItem item) DockPins.Launch(item.Pin);
        else if (element.DataContext is ApplicationWindow window) DockPins.NewWindow(window);
        else return;
        e.Handled = true;
    }

    static DockPinItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as DockPinItem;

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) DockPins.Activate(item);
    }

    void Pin_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } || ItemOf(sender) is not { } item)
        {
            e.Handled = true;
            return;
        }

        PinMenu.Fill(menu, item);
    }

    // ---------- drag files, folders or shortcuts onto the dock to pin them ----------

    void Pill_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    void Pill_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            DockPins.PinPaths(paths);
        e.Handled = true;
    }

    internal void UpdateVisibility()
    {
        var covered = App.Fullscreen?.IsCovered(Screen.HMonitor) == true;
        if (covered || App.Private) { CancelMove(); ClosePreview(); }
        _autoHide.Update(covered, App.DockAutoHidesOn(Screen.HMonitor));
    }
}
