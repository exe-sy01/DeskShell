using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DeskShell.Viewer;

public partial class ViewerWindow
{
    internal void ApplyLayout(ViewerLayout layout)
    {
        if (IsLoaded && layout == _layout) return;
        var previous = _layout;
        _layout = layout;
        Topmost = layout.AlwaysOnTop;
        ThemeManager.ApplyAppPalette(this, layout.Palette);
        if (layout.Canvas == "theme") Stage.SetResourceReference(Panel.BackgroundProperty, "BgBrush");
        else Stage.Background = layout.Canvas switch
        {
            "grey" => Brushes.Gray, "white" => Brushes.White, "black" => Brushes.Black,
            "check" => Checkerboard(), _ => new SolidColorBrush(Color.FromRgb(9, 10, 14))
        };
        foreach (var image in new[] { MainImage, Reference })
        {
            image.WheelFactor = 1 + Math.Clamp(layout.ZoomStep, 5, 50) / 100d;
            RenderOptions.SetBitmapScalingMode(image, layout.Pixelated ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        }
        double height = Math.Clamp(layout.StripHeight, 36, 110);
        Resources["FilmHeight"] = height;
        Resources["FilmWidth"] = Math.Round(height * 91 / 58);
        Resources["GalleryHeight"] = Math.Round(Math.Clamp(layout.TileWidth, 130, 340) * 146d / 202);
        Resources["GalleryLabels"] = ShowIf(layout.Labels);
        ResizeGallery();
        if (!IsLoaded || previous.Filmstrip != layout.Filmstrip)
        {
            _strip = layout.Filmstrip;
            Strip.Visibility = ShowIf(_strip && !_fullscreen && Workspace.IsVisible);
        }
        if (previous.Sort != layout.Sort)
        {
            Sort.SelectedIndex = Math.Clamp(layout.Sort, 0, 3);
            if (_active != null)
            {
                Strip.SelectedItem = _active;
                IndexLabel.Text = $"{Array.IndexOf(_visible, _active) + 1} / {_visible.Length}";
            }
        }
        _slides.Interval = TimeSpan.FromSeconds(Math.Clamp(layout.SlideSeconds, 1, 30));
        // Never change the sound or playback rate of a video already in progress.
        if (!IsLoaded)
        {
            Volume.Value = Math.Clamp(layout.Volume, 0, 100) / 100d;
            _speed = layout.Speed is 50 or 75 or 125 or 150 or 200 ? layout.Speed / 100d : 1;
            Rate.Content = $"{_speed:0.##}×";
            _loop = layout.Loop;
            Mark(Repeat, _loop);
        }
    }

    static Brush Checkerboard()
    {
        var tiles = new DrawingGroup();
        using (var dc = tiles.Open())
        {
            dc.DrawRectangle(Brushes.LightGray, null, new Rect(0, 0, 24, 24));
            dc.DrawRectangle(Brushes.DarkGray, null, new Rect(0, 0, 12, 12));
            dc.DrawRectangle(Brushes.DarkGray, null, new Rect(12, 12, 12, 12));
        }
        var brush = new DrawingBrush(tiles)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 24, 24)
        };
        brush.Freeze();
        return brush;
    }
}
