using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DeskShell.Viewer;

public partial class ViewerWindow : Window
{
    readonly string[] _initial;
    readonly Favourites _favourites;
    HashSet<string> _stars = new(StringComparer.OrdinalIgnoreCase);
    Entry[] _all = [], _visible = [];
    Entry? _active;
    int _columns = 4;
    bool _updating, _strip = true, _fullscreen;
    string _collection = "";
    WindowState _previous;
    readonly DispatcherTimer _notice = new() { Interval = TimeSpan.FromSeconds(2.7) };
    readonly DispatcherTimer _slides = new() { Interval = TimeSpan.FromSeconds(4) };
    CancellationTokenSource _catalog = new(), _load = new(), _reference = new();
    Picture? _image;
    bool _compared;
    static Visibility ShowIf(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    static void Mark(Button button, bool active)
    {
        if (active) button.SetResourceReference(BackgroundProperty, "SelectionBrush");
        else button.ClearValue(BackgroundProperty);
    }

    ViewerLayout _layout = new();

    internal ViewerWindow(string[] paths, string? favouritesFile = null, ViewerLayout? layout = null)
    {
        _initial = paths;
        _favourites = new(favouritesFile ?? Path.Combine(Settings.Folder, "viewer-favourites.json"));
        InitializeComponent();
        ThemeManager.FollowAppPalette(this, () => _layout.Palette);
        _updating = true;
        Filter.ItemsSource = new[] { "All media", "Photos", "Videos", "Favourites" };
        Sort.ItemsSource = new[] { "Name A–Z", "Name Z–A", "Newest", "Oldest" };
        Filter.SelectedIndex = Sort.SelectedIndex = 0;
        _updating = false;
        Search.ToolTip = "Find by filename (Ctrl+F)";
        System.Windows.Automation.AutomationProperties.SetName(Search, "Filter by filename");
        WelcomeNote.Text = "Ctrl+O  ·  Open files       Ctrl+Shift+O  ·  Open a folder";
        try { _stars = _favourites.Read(); }
        catch (Exception) { WelcomeNote.Text = "Unable to read the favourites list."; }
        SetupEditor();
        SetupPlayback();
        ApplyLayout(layout ?? new());
        Empty();
        StateChanged += (_, _) =>
        {
            Root.Margin = WindowState == WindowState.Maximized && !_fullscreen ? new Thickness(8) : default;
            Maximise.Tag = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };
        MainImage.Moved += v => { if (_compared) Reference.SetView(v); UpdateScale(); };
        Reference.Moved += v => { MainImage.SetView(v); UpdateScale(); };
        MainImage.SizeChanged += (_, _) => UpdateScale();
        _notice.Tick += (_, _) => { _notice.Stop(); Banner.Visibility = Visibility.Collapsed; };
        _slides.Tick += (_, _) => { if (_movie == null) Navigate(1); };
        Loaded += (_, _) => { if (_initial.Length != 0) OpenPaths(_initial); };
        Closing += (_, e) => e.Cancel = !CanLeave();
        Closed += (_, _) =>
        {
            _catalog.Cancel();
            _slides.Stop();
            _notice.Stop();
            ReleaseMedia();
        };
    }

    static CancellationToken Restart(ref CancellationTokenSource source)
    {
        source.Cancel();
        source.Dispose();
        source = new();
        return source.Token;
    }

    void Empty()
    {
        Welcome.Visibility = Visibility.Visible;
        GalleryPane.Visibility = Workspace.Visibility = Controls.Visibility = Strip.Visibility = Visibility.Collapsed;
        Heart.Visibility = Details.Visibility = GalleryButton.Visibility = Visibility.Collapsed;
        TitleLabel.Text = "";
    }

    void Flash(string text, bool persistent = false)
    {
        _notice.Stop();
        Message.Text = text;
        Banner.Visibility = ShowIf(text.Length > 0);
        if (!persistent) _notice.Start();
    }

    void Fail(string message)
    {
        Flash("");
        _slides.Stop();
        Slideshow.Tag = "\uE786";
        FailureText.Text = message;
        Failure.Visibility = Visibility.Visible;
        ImageTools.Visibility = MovieBar.Visibility = Visibility.Collapsed;
    }

    void OpenClick(object sender, RoutedEventArgs e)
    {
        var pick = new OpenFileDialog { Title = "Open photos or videos", Multiselect = true,
            Filter = "Photos and videos|" + ViewerHost.Filter([.. ViewerHost.Pictures, .. ViewerHost.Movies]) };
        if (pick.ShowDialog(this) == true) OpenPaths(pick.FileNames);
    }
    void FolderClick(object sender, RoutedEventArgs e)
    {
        var pick = new OpenFolderDialog { Title = "Choose a media folder" };
        if (pick.ShowDialog(this) == true) OpenPaths([pick.FolderName]);
    }
    void DropFiles(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) OpenPaths(paths);
    }
    void OpenFavourites(object sender, RoutedEventArgs e)
    {
        try
        {
            _stars = _favourites.Read();
            OpenPaths(_stars.ToArray(), true);
        }
        catch (Exception ex) { Error(ex.Message); }
    }
    void Error(string message)
    {
        if (Welcome.IsVisible) WelcomeNote.Text = message;
        else MessageBox.Show(this, message, "DeskShell Viewer", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    internal async void OpenPaths(string[] paths, bool favourites = false)
    {
        if (!CanLeave()) return;
        var token = Restart(ref _catalog);
        try
        {
            var files = await Task.Run(() => ViewerHost.Collect(paths, token, favourites), token);
            if (token.IsCancellationRequested) return;
            if (files.Length == 0)
            {
                Error(favourites ? "Choose the heart on a photo or video to add it to Favourites." : "No supported photos or videos found.");
                return;
            }
            string? first = favourites ? null : Path.GetFullPath(paths[0]);
            var selected = files.FirstOrDefault(i => i.Path.Equals(first, StringComparison.OrdinalIgnoreCase));
            bool folder = !favourites && paths.Length == 1 && selected == null;
            ReleaseMedia();
            _history.Clear();
            _active = null;
            _collection = favourites ? "Favourites" : paths.Length > 1 ? "Selection" :
                new DirectoryInfo(folder ? paths[0] : Path.GetDirectoryName(files[0].Path)!).Name;
            _all = files;
            _updating = true;
            Filter.SelectedIndex = 0;
            Sort.SelectedIndex = Math.Clamp(_layout.Sort, 0, 3);
            Search.Clear();
            _updating = false;
            FilterList();
            Welcome.Visibility = Visibility.Collapsed;
            GalleryButton.Visibility = Visibility.Visible;
            if (folder || favourites) ShowGallery();
            else
            {
                SelectEntry(selected ?? _visible[0]);
                if (_layout.AutoCompare && paths.Length == 2 && files.Length == 2 && _visible.All(p => !p.Video))
                    CompareWith(_visible.First(i => i != _active).Path);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Error(ex.Message); }
    }

    void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (!_updating && _all.Length != 0) FilterList();
    }

    void FilterList()
    {
        var query = Search.Text.Trim();
        IEnumerable<Entry> items = _all.Where(i => i.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        items = Filter.SelectedIndex switch
        {
            1 => items.Where(i => !i.Video), 2 => items.Where(i => i.Video),
            3 => items.Where(i => _stars.Contains(i.Path)), _ => items
        };
        _visible = Sort.SelectedIndex switch
        {
            1 => items.Reverse().ToArray(),
            2 => items.OrderByDescending(i => i.Modified).ToArray(),
            3 => items.OrderBy(i => i.Modified).ToArray(),
            _ => items.ToArray()
        };
        if (_active != null && !_visible.Contains(_active)) _active = null;
        _updating = true;
        Strip.ItemsSource = _visible;
        _updating = false;
        ArrangeGallery();
        FolderTitle.Text = _collection;
        FileCount.Text = $"{_visible.Length:N0} of {_all.Length:N0} items";
    }

    void GallerySize(object sender, SizeChangedEventArgs e) => ResizeGallery();

    void ResizeGallery()
    {
        int columns = Math.Max(2, (int)(Gallery.ActualWidth / Math.Clamp(_layout.TileWidth, 130, 340)));
        if (_columns != columns) { _columns = columns; ArrangeGallery(); }
    }
    void ArrangeGallery()
    {
        Gallery.Tag = _columns;
        Gallery.ItemsSource = _visible.Chunk(_columns).ToArray();
    }
    void ShowGallery()
    {
        if (_fullscreen) ToggleFull();
        StopSlides();
        ReleaseMedia();
        Heart.Visibility = Details.Visibility = Workspace.Visibility = Controls.Visibility = Strip.Visibility = Visibility.Collapsed;
        GalleryPane.Visibility = Visibility.Visible;
        TitleLabel.Text = "";
        GalleryButton.Content = _active != null ? "Back" : "Gallery";
        Mark(GalleryButton, true);
        if (Filter.SelectedIndex == 3) FilterList();
        if (_active != null && Gallery.Items.Count > 0) Gallery.ScrollIntoView(Gallery.Items[Array.IndexOf(_visible, _active) / _columns]);
    }
    void GalleryClick(object sender, RoutedEventArgs e)
    {
        if (GalleryPane.IsVisible) { if (_active != null) SelectEntry(_active); }
        else if (_all.Length > 0) ShowGallery();
    }

    void TileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Entry item }) SelectEntry(item);
    }
    void StripChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && Strip.SelectedItem is Entry entry && entry != _active) SelectEntry(entry);
    }
    void StripWheel(object sender, MouseWheelEventArgs e)
    {
        if (VisualTreeHelper.GetChildrenCount(Strip) > 0 && FindScroll(Strip) is { } scroll)
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    static ScrollViewer? FindScroll(DependencyObject element)
    {
        if (element is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (FindScroll(VisualTreeHelper.GetChild(element, i)) is { } child) return child;
        return null;
    }

    void ReleaseMedia(bool keepReference = false)
    {
        Restart(ref _load);
        Restart(ref _render);
        StopMovie();
        _animation.Stop();
        _image = null;
        MainImage.Mode();
        MainImage.Picture = null;
        if (!keepReference) CloseReference();
        PanelClose(this, new());
    }

    internal async void SelectEntry(Entry entry)
    {
        bool keep = _compared && !entry.Video;
        ReleaseMedia(keep);
        var token = _load.Token;
        _active = entry;
        _updating = true;
        Strip.SelectedItem = entry;
        _updating = false;
        GalleryPane.Visibility = Welcome.Visibility = Failure.Visibility = Visibility.Collapsed;
        Heart.Visibility = Details.Visibility = Workspace.Visibility = Visibility.Visible;
        GalleryButton.Content = "Gallery";
        Mark(GalleryButton, false);
        TitleLabel.Text = entry.Name;
        TitleLabel.ToolTip = entry.Path;
        IndexLabel.Text = $"{Array.IndexOf(_visible, entry) + 1} / {_visible.Length}";
        UpdateHeart();
        Controls.Visibility = ShowIf(!_fullscreen || entry.Video);
        Strip.Visibility = ShowIf(_strip && !_fullscreen);
        Strip.ScrollIntoView(entry);
        MovieBar.Visibility = VideoHost.Visibility = ShowIf(entry.Video);
        Photos.Visibility = ShowIf(!entry.Video);
        ImageTools.Visibility = Visibility.Collapsed;
        Flash("Opening…", true);
        try
        {
            if (entry.Video) { StartMovie(entry.Path); return; }
            if (!keep) MainImage.SetView(Camera.Fit);
            var picture = await Imaging.LoadAsync(entry.Path, token);
            if (token.IsCancellationRequested) return;
            _image = picture;
            ImageTools.Visibility = Visibility.Visible;
            MainImage.Picture = picture.First;
            if (!keep && (_layout.Zoom == "actual" || _layout.Zoom == "small" && MainImage.Percent > 100))
                MainImage.Actual();
            EditButton.IsEnabled = !picture.Animated;
            Mark(Pick, false);
            Animate.Visibility = ShowIf(picture.Animated);
            if (picture.Animated) StartAnimation();
            if (History.Current != Edits.Clean) RenderEdits();
            UpdateScale();
            Flash(picture.Notice ?? "");
            if (InfoPanel.IsVisible) RefreshInfo();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Fail(ex.Message); }
    }

    void UpdateHeart()
    {
        var saved = _active != null && _stars.Contains(_active.Path);
        Heart.Tag = saved ? "\uEB52" : "\uEB51";
        Heart.SetResourceReference(ForegroundProperty, saved ? "AccentBrush" : "TextBrush");
    }

    void FavouriteClick(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        try
        {
            _stars = _favourites.Toggle(_active.Path);
            UpdateHeart();
            Flash(_stars.Contains(_active.Path) ? "Added to favourites" : "Removed from favourites");
        }
        catch (Exception ex) { Flash(ex.Message); }
    }

    void Navigate(int step)
    {
        if (_active == null || _visible.Length < 2) return;
        int next = Array.IndexOf(_visible, _active) + step;
        if (!_layout.Wrap && (next < 0 || next >= _visible.Length)) { StopSlides(); return; }
        SelectEntry(_visible[(next + _visible.Length) % _visible.Length]);
    }
    void PrevClick(object sender, RoutedEventArgs e) => Navigate(-1);
    void NextClick(object sender, RoutedEventArgs e) => Navigate(1);
    void StripClick(object sender, RoutedEventArgs e)
    {
        _strip = !_strip;
        Strip.Visibility = ShowIf(_strip && !_fullscreen);
    }
    void StopSlides() { _slides.Stop(); Slideshow.Tag = "\uE786"; }
    void SlidesClick(object sender, RoutedEventArgs e)
    {
        if (_slides.IsEnabled) { StopSlides(); Flash("Slideshow stopped"); return; }
        if (_visible.Length < 2) { Flash("Open a folder or selection for a slideshow"); return; }
        _slides.Start();
        if (_movie != null && !_playing) SetPlaying(true);
        Slideshow.Tag = "\uE769";
        Flash("Slideshow   ·   F5 to stop");
    }
    void RevealClick(object sender, RoutedEventArgs e)
    {
        if (_active != null) Files.FilesHost.Open(Path.GetDirectoryName(_active.Path), _active.Path);
    }
    void PathClick(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        try { Clipboard.SetText(_active.Path); Flash("Path copied"); } catch (Exception ex) { Flash(ex.Message); }
    }
    void ExternalClick(object sender, RoutedEventArgs e)
    {
        if (_active != null) Files.FileOps.OpenWithWindows(_active.Path);
    }

    void ToggleFull()
    {
        if (!Workspace.IsVisible) { MaxClick(this, new()); return; }
        _fullscreen = !_fullscreen;
        var chrome = WindowChrome.GetWindowChrome(this);
        if (_fullscreen)
        {
            PanelClose(this, new());
            _previous = WindowState;
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            chrome.CaptionHeight = 0;
            WindowState = WindowState.Maximized;
            Root.Margin = default;
        }
        else
        {
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.CanResize;
            chrome.CaptionHeight = 48;
            WindowState = _previous;
        }
        Header.Visibility = ShowIf(!_fullscreen);
        Strip.Visibility = ShowIf(!_fullscreen && _strip);
        Controls.Visibility = ShowIf(!_fullscreen || _active?.Video == true);
        if (_fullscreen) Flash("Press Esc to leave full screen");
    }
    void FullClick(object sender, RoutedEventArgs e) => ToggleFull();
    void MinClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaxClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void CloseClick(object sender, RoutedEventArgs e) => Close();

    void OnKeys(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            switch (e.Key)
            {
                case Key.O: if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) FolderClick(this, e); else OpenClick(this, e); break;
                case Key.F when GalleryPane.IsVisible: Search.Focus(); Search.SelectAll(); break;
                case Key.S when Workspace.IsVisible: ExportClick(this, e); break;
                case Key.Z when Workspace.IsVisible: UndoClick(this, e); break;
                case Key.Y when Workspace.IsVisible: RedoClick(this, e); break;
                default: return;
            }
            e.Handled = true; return;
        }
        if (Keyboard.FocusedElement is TextBox && e.Key != Key.Escape || Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;
        if (e.Key == Key.Escape)
        {
            if (_fullscreen) ToggleFull();
            else if (MainImage.Cropping || MainImage.Sampling) ClearTool();
            else if (Inspector.IsVisible) PanelClose(this, e);
            else if (_compared) CloseReference();
            else if (_slides.IsEnabled) StopSlides();
            else if (GalleryPane.IsVisible && _active != null) SelectEntry(_active);
            else if (Workspace.IsVisible) ShowGallery();
            else Close();
        }
        else if (e.Key == Key.G && _all.Length > 0) GalleryClick(this, e);
        else if (!Workspace.IsVisible) return;
        else switch (e.Key)
        {
            case Key.Left: Navigate(-1); break;
            case Key.Right: Navigate(1); break;
            case Key.Space: PlayClick(this, e); break;
            case Key.F11: ToggleFull(); break;
            case Key.F5: SlidesClick(this, e); break;
            case Key.F: FavouriteClick(this, e); break;
            case Key.M: MuteClick(this, e); break;
            case Key.T: StripClick(this, e); break;
            case Key.I: DetailsClick(this, e); break;
            case Key.E: EditClick(this, e); break;
            case Key.C: CompareClick(this, e); break;
            case Key.P: PickClick(this, e); break;
            case Key.Enter when MainImage.Cropping: CommitCrop(this, e); break;
            case Key.D0: FitClick(this, e); break;
            case Key.D1: ActualClick(this, e); break;
            case Key.OemPlus: case Key.Add: ZoomIn(this, e); break;
            case Key.OemMinus: case Key.Subtract: ZoomOut(this, e); break;
            default: return;
        }
        e.Handled = true;
    }
}
