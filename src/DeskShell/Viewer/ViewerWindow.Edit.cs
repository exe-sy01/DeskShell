using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace DeskShell.Viewer;

internal sealed class EditHistory
{
    readonly Stack<Edits> _past = new(), _next = new();
    internal Edits Current { get; private set; } = Edits.Clean;
    internal Edits Saved { get; set; } = Edits.Clean;
    internal bool Dirty => Current != Edits.Clean && Current != Saved;
    internal bool CanUndo => _past.Count > 0;
    internal bool CanRedo => _next.Count > 0;
    internal void Push(Edits edit, bool merge)
    {
        if (edit == Current) return;
        if (!merge || !CanUndo) _past.Push(Current);
        _next.Clear();
        Current = edit;
    }
    internal void Back() { if (_past.TryPop(out var item)) { _next.Push(Current); Current = item; } }
    internal void Forward() { if (_next.TryPop(out var item)) { _past.Push(Current); Current = item; } }
}

public partial class ViewerWindow
{
    readonly Dictionary<string, EditHistory> _history = new(StringComparer.OrdinalIgnoreCase);
    EditHistory History => _history.TryGetValue(_active!.Path, out var history) ? history : _history[_active.Path] = new();
    readonly List<Slider> _levels = [];
    CancellationTokenSource _render = new();
    long _lastChange;
    int _lastLevel = -1;
    bool _sync, _saving;
    bool CanEdit => _image is { Animated: false };

    bool CanLeave()
    {
        if (_saving) { Flash("Finishing export…"); return false; }
        return !_history.Values.Any(h => h.Dirty) || MessageBox.Show(this,
            "Discard unsaved edits in this collection? Your original files are unchanged.", "DeskShell Viewer",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    void SetupEditor()
    {
        Aspect.ItemsSource = new[] { "Free crop", "Square   1:1", "Landscape   4:3", "Wide   16:9", "Portrait   4:5", "Vertical   9:16" };
        Aspect.SelectedIndex = 0;
        MainImage.Selected += () =>
        {
            var r = MainImage.Selection;
            ApplyCrop.IsEnabled = !r.IsEmpty;
            CropText.Text = r.IsEmpty ? "Drag over the area to keep" : $"{r.Width} × {r.Height} px";
        };
        MainImage.Sampled += (value, copy) =>
        {
            if (!copy) { Flash(value, true); return; }
            try { Clipboard.SetText(value); ClearTool(); Flash($"Copied {value}"); }
            catch (Exception e) { Flash(e.Message); }
        };
        foreach (var label in new[] { "Brightness", "Contrast", "Saturation" })
        {
            var number = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
            var level = new Slider { Minimum = -100, Maximum = 100, Value = 0, IsMoveToPointEnabled = true, TickFrequency = 1,
                IsSnapToTickEnabled = true, Margin = new Thickness(0, 4, 0, 12), Style = (Style)FindResource("FlatSlider") };
            System.Windows.Automation.AutomationProperties.SetName(level, label);
            number.Text = "0";
            int i = _levels.Count;
            level.ValueChanged += (_, _) =>
            {
                number.Text = $"{level.Value:+0;-0;0}";
                if (_sync || !CanEdit) return;
                bool merge = _lastLevel == i && Environment.TickCount64 - _lastChange < 500;
                _lastLevel = i; _lastChange = Environment.TickCount64;
                History.Push(History.Current with { Brightness = (int)_levels[0].Value, Contrast = (int)_levels[1].Value, Saturation = (int)_levels[2].Value }, merge);
                RenderEdits(true);
            };
            _levels.Add(level);
            Sliders.Children.Add(new Grid { Children = { new TextBlock { Text = label }, number } });
            Sliders.Children.Add(level);
        }
    }

    void UpdateScale()
    {
        if (MainImage.Picture != null) ScaleLabel.Content = $"{MainImage.Percent:0.#}%";
    }
    void ZoomIn(object sender, RoutedEventArgs e) => MainImage.Zoom(1.25);
    void ZoomOut(object sender, RoutedEventArgs e) => MainImage.Zoom(.8);
    void ActualClick(object sender, RoutedEventArgs e) => MainImage.Actual();
    void FitClick(object sender, RoutedEventArgs e) => MainImage.SetView(Camera.Fit, true);

    void ClearTool()
    {
        MainImage.Mode();
        Mark(Pick, false);
        Crop.Content = "Crop";
        CropOptions.Visibility = Visibility.Collapsed;
        Flash("");
    }

    void PanelClose(object sender, RoutedEventArgs e)
    {
        ClearTool();
        Inspector.Visibility = Visibility.Collapsed;
        Mark(Details, false);
        Mark(EditButton, false);
        _lastLevel = -1;
    }

    void EditClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit) return;
        if (EditPanel.IsVisible) { PanelClose(sender, e); return; }
        StopSlides();
        ClearTool();
        InspectorTitle.Text = "Edit photo";
        Inspector.Visibility = EditPanel.Visibility = Export.Visibility = Visibility.Visible;
        InfoPanel.Visibility = Visibility.Collapsed;
        Mark(EditButton, true); Mark(Details, false);
        ResizeWidth.Text = MainImage.Picture?.PixelWidth.ToString();
        SyncLevels();
    }

    void SyncLevels()
    {
        _sync = true;
        var edit = History.Current;
        _levels[0].Value = edit.Brightness;
        _levels[1].Value = edit.Contrast;
        _levels[2].Value = edit.Saturation;
        _sync = false;
        Undo.IsEnabled = History.CanUndo;
        Redo.IsEnabled = History.CanRedo;
    }

    void Change(Edits edit)
    {
        _lastLevel = -1;
        History.Push(edit, false);
        RenderEdits();
    }

    async void RenderEdits(bool delay = false)
    {
        if (!CanEdit) return;
        var token = Restart(ref _render);
        var edit = History.Current;
        var original = _image!.First;
        SyncLevels();
        if (!delay)
        {
            ClearTool();
            FitClick(this, new());
        }
        try
        {
            if (delay) await Task.Delay(65, token);
            var bitmap = await Task.Run(() => Imaging.Render(original, edit, token), token);
            if (token.IsCancellationRequested) return;
            MainImage.Picture = bitmap;
            if (!delay) ResizeWidth.Text = bitmap.PixelWidth.ToString();
            UpdateScale();
            if (InfoPanel.IsVisible) RefreshInfo();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Flash(ex.Message); }
    }

    void UndoClick(object sender, RoutedEventArgs e)
    {
        if (CanEdit && History.CanUndo) { _lastLevel = -1; History.Back(); RenderEdits(); }
    }
    void RedoClick(object sender, RoutedEventArgs e)
    {
        if (CanEdit && History.CanRedo) { _lastLevel = -1; History.Forward(); RenderEdits(); }
    }
    void ResetClick(object sender, RoutedEventArgs e) => Change(Edits.Clean);
    void RotateClick(object sender, RoutedEventArgs e) => Change(History.Current.Add(new("rotate")));

    async void AnnotateClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || _image == null) return;
        var source = _image;
        var edits = History.Current;
        try
        {
            var bitmap = await Task.Run(() => Imaging.Render(source.First, edits, default));
            if (IsVisible && _image == source && History.Current == edits)
                new AnnotationWindow(bitmap) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog();
        }
        catch (Exception ex) { Flash(ex.Message); }
    }
    void FlipClick(object sender, RoutedEventArgs e) => Change(History.Current.Add(new("flip")));
    void ResizeClick(object sender, RoutedEventArgs e)
    {
        if (MainImage.Picture is not { } bitmap) return;
        if (!int.TryParse(ResizeWidth.Text, out var width) || width is < 1 or > 32768)
        { Flash("Enter a width from 1 to 32,768 pixels."); return; }
        int height = Math.Max(1, (int)Math.Round(bitmap.PixelHeight * (double)width / bitmap.PixelWidth));
        if (height > 32768 || (long)width * height > 64_000_000) { Flash("Choose a smaller size, up to 64 megapixels."); return; }
        if (bitmap.PixelWidth != width) Change(History.Current.Add(new("resize", new Int32Rect(0, 0, width, height))));
    }
    void CropClick(object sender, RoutedEventArgs e)
    {
        bool active = MainImage.Cropping;
        ClearTool();
        if (active) return;
        Crop.Content = "Cancel crop";
        CropOptions.Visibility = Visibility.Visible;
        AspectChanged(this, null!);
    }
    void AspectChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Aspect.SelectedIndex < 0) return;
        MainImage.Ratio = new[] { 0, 1, 4d / 3, 16d / 9, .8, 9d / 16 }[Aspect.SelectedIndex];
        if (CropOptions.Visibility != Visibility.Visible) return;
        MainImage.Mode(crop: true);
        ApplyCrop.IsEnabled = false;
        CropText.Text = "Drag over the area to keep";
    }
    void CommitCrop(object sender, RoutedEventArgs e)
    {
        if (MainImage.Cropping && !MainImage.Selection.IsEmpty)
            Change(History.Current.Add(new("crop", MainImage.Selection)));
    }
    void PresetClick(object sender, RoutedEventArgs e)
    {
        var edit = History.Current;
        Change(((Button)sender).Content switch
        {
            "Vivid" => edit with { Brightness = 3, Saturation = 38, Contrast = 18 },
            "Mono" => edit with { Brightness = 0, Saturation = -100, Contrast = 20 },
            "Soft" => edit with { Brightness = 7, Saturation = -15, Contrast = -22 },
            _ => edit with { Brightness = 0, Saturation = 0, Contrast = 0 }
        });
    }
    void PickClick(object sender, RoutedEventArgs e)
    {
        if (_image == null) return;
        bool was = MainImage.Sampling;
        ClearTool();
        if (was) return;
        StopSlides();
        MainImage.Mode(sample: true);
        Mark(Pick, true);
        Flash("Click a pixel to copy its hex colour", true);
    }

    async void ExportClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || _saving) return;
        if (MainImage.Cropping && !MainImage.Selection.IsEmpty) CommitCrop(this, e);
        var dialog = new SaveFileDialog
        {
            Title = "Save a copy", Filter = "PNG image|*.png|JPEG photo|*.jpg|WebP image|*.webp",
            InitialDirectory = Path.GetDirectoryName(_active!.Path), FileName = Path.GetFileNameWithoutExtension(_active.Path) + " - edited",
            AddExtension = true, OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true) return;
        if (File.Exists(dialog.FileName)) { Flash("That file exists. Choose a new name to keep both copies."); return; }
        var original = _image!.First;
        var history = History;
        var edit = history.Current;
        string output = dialog.FileName;
        Export.IsEnabled = false;
        _saving = true;
        try
        {
            await Task.Run(() => Imaging.Export(Imaging.Render(original, edit, default), output));
            history.Saved = edit;
            Flash("Saved " + Path.GetFileName(output));
        }
        catch (Exception ex) { Error(ex.Message); }
        finally { _saving = false; Export.IsEnabled = true; }
    }

    void CompareClick(object sender, RoutedEventArgs e)
    {
        if (_compared) { CloseReference(); return; }
        if (_image == null) return;
        var dialog = new OpenFileDialog { Title = "Choose a reference image", Filter = "Images|" + ViewerHost.Filter(ViewerHost.Pictures),
            InitialDirectory = Path.GetDirectoryName(_active!.Path) };
        if (dialog.ShowDialog(this) == true) CompareWith(dialog.FileName);
    }

    internal async void CompareWith(string path)
    {
        StopSlides();
        var token = Restart(ref _reference);
        try
        {
            var picture = await Imaging.LoadAsync(path, token);
            if (token.IsCancellationRequested) return;
            _compared = true;
            Reference.Picture = picture.First;
            Reference.SetView(MainImage.View);
            Second.Width = new GridLength(1, GridUnitType.Star);
            RefBadge.Visibility = Visibility.Visible;
            RefName.Text = "Reference    ·    " + Path.GetFileName(path);
            Compare.Content = "End comparison";
            Mark(Compare, true);
            Flash("Linked zoom and pan   ·   Browse to change the left image");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Flash(ex.Message); }
    }

    void CloseReference()
    {
        Restart(ref _reference);
        _compared = false;
        Reference.Picture = null;
        Second.Width = new GridLength(0);
        RefBadge.Visibility = Visibility.Collapsed;
        Compare.Content = "Compare";
        Mark(Compare, false);
    }

    void DetailsClick(object sender, RoutedEventArgs e)
    {
        if (InfoPanel.IsVisible) { PanelClose(sender, e); return; }
        StopSlides();
        ClearTool();
        InspectorTitle.Text = "Information";
        Inspector.Visibility = InfoPanel.Visibility = Visibility.Visible;
        EditPanel.Visibility = Export.Visibility = Visibility.Collapsed;
        Mark(EditButton, false); Mark(Details, true);
        RefreshInfo();
    }

    async void RefreshInfo()
    {
        if (_active == null) return;
        var token = _load.Token;
        var path = _active.Path;
        void Row(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            Facts.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Section") });
            Facts.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
        }
        Facts.Children.Clear();
        Graph.Children.Clear();
        Graph.Visibility = Visibility.Collapsed;
        Row("FILE", _active.Name);
        try
        {
            var file = new FileInfo(path);
            Row("TYPE & SIZE", $"{_active.Type}    ·    {file.Length / 1048576d:0.###} MB");
            Row("MODIFIED", file.LastWriteTime.ToString("dd MMM yyyy   HH:mm"));
            Row("FOLDER", file.DirectoryName);
            if (_movie != null) Row("VIDEO", $"{_movie.NaturalVideoWidth} × {_movie.NaturalVideoHeight}    ·    {Duration.Text}");
            if (MainImage.Picture is not { } image || _image == null) return;
            Row("DIMENSIONS", $"{image.PixelWidth:N0} × {image.PixelHeight:N0} px");
            Row("CAMERA", _image.Camera);
            Row("TAKEN", _image.Captured);
            if (_image.Animated) Row("ANIMATION", $"{_image.Frames.Length} frames");
            var bins = await Task.Run(() => Imaging.Histogram(image, token), token);
            if (token.IsCancellationRequested || !InfoPanel.IsVisible) return;
            Graph.Visibility = Visibility.Visible;
            var max = Math.Max(1, bins.Max());
            for (int i = 0; i < bins.Length; i++)
            {
                var bar = new Rectangle { Width = 2, Height = 60d * bins[i] / max };
                bar.SetResourceReference(Rectangle.FillProperty, "AccentBrush");
                Canvas.SetLeft(bar, i * 2.6); Canvas.SetBottom(bar, 0);
                Graph.Children.Add(bar);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException) { }
    }
}
