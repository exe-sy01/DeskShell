using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskShell.Viewer;

internal readonly record struct Camera(double Zoom, double X, double Y)
{
    internal static Camera Fit => new(1, .5, .5);
}

internal sealed class ImageStage : FrameworkElement
{
    BitmapSource? _picture;
    Point _start;
    Camera _origin;
    Camera _camera = Camera.Fit;
    enum Tool { Pan, Crop, Sample }
    Tool _tool;
    internal bool Cropping => _tool == Tool.Crop;
    internal bool Sampling => _tool == Tool.Sample;
    internal Int32Rect Selection { get; private set; }
    internal double Ratio { get; set; }
    internal double WheelFactor { get; set; } = 1.18;
    internal event Action<Camera>? Moved;
    internal event Action<string, bool>? Sampled;
    internal event Action? Selected;
    internal BitmapSource? Picture
    {
        get => _picture;
        set { _picture = value; InvalidateVisual(); }
    }

    public ImageStage()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Hand;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    internal void Mode(bool crop = false, bool sample = false)
    {
        _tool = crop ? Tool.Crop : sample ? Tool.Sample : Tool.Pan;
        Selection = Int32Rect.Empty;
        Cursor = crop ? Cursors.Cross : sample ? Cursors.Pen : Cursors.Hand;
        InvalidateVisual();
    }

    double FitScale => Picture == null || ActualHeight < 2 || ActualWidth < 2 ? 1 :
        Math.Min(ActualWidth / Picture.PixelWidth, ActualHeight / Picture.PixelHeight);
    internal double Percent => 100 * FitScale * _camera.Zoom * VisualTreeHelper.GetDpi(this).DpiScaleX;
    internal Camera View => _camera;
    internal Rect Bounds
    {
        get
        {
            if (Picture == null) return Rect.Empty;
            double w = Picture.PixelWidth * FitScale * _camera.Zoom, h = Picture.PixelHeight * FitScale * _camera.Zoom;
            return new Rect(ActualWidth / 2 - w * _camera.X, ActualHeight / 2 - h * _camera.Y, w, h);
        }
    }

    internal void SetView(Camera view, bool publish = false)
    {
        _camera = view;
        InvalidateVisual();
        if (publish) Moved?.Invoke(view);
    }

    internal void Zoom(double factor, Point? anchor = null)
    {
        if (Picture == null) return;
        var box = Bounds;
        var point = anchor ?? new Point(ActualWidth / 2, ActualHeight / 2);
        var zoom = Math.Clamp(_camera.Zoom * factor, .05, 128);
        double ratio = 1 - _camera.Zoom / zoom;
        SetView(new(zoom, Math.Clamp(_camera.X + (point.X - ActualWidth / 2) / box.Width * ratio, 0, 1),
            Math.Clamp(_camera.Y + (point.Y - ActualHeight / 2) / box.Height * ratio, 0, 1)), true);
    }

    internal void Actual() => Zoom(100 / Percent);

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(Math.Pow(WheelFactor, e.Delta / 120d), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (Picture == null) return;
        _start = e.GetPosition(this);
        _origin = _camera;
        if (Sampling) { Sample(_start, true); return; }
        if (Cropping && !Bounds.Contains(_start)) return;
        if (!Cropping && e.ClickCount == 2)
        {
            if (Math.Abs(Percent - 100) < 1) SetView(Camera.Fit, true);
            else Zoom(100 / Percent, _start);
            return;
        }
        CaptureMouse();
        if (Cropping) { Selection = Int32Rect.Empty; Selected?.Invoke(); InvalidateVisual(); }
    }

    void Sample(Point pos, bool commit)
    {
        if (Picture == null || !Bounds.Contains(pos)) return;
        int x = Math.Clamp((int)((pos.X - Bounds.Left) * Picture.PixelWidth / Bounds.Width), 0, Picture.PixelWidth - 1);
        int y = Math.Clamp((int)((pos.Y - Bounds.Top) * Picture.PixelHeight / Bounds.Height), 0, Picture.PixelHeight - 1);
        Sampled?.Invoke(Imaging.Sample(Picture, x, y), commit);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Picture == null) return;
        var point = e.GetPosition(this);
        if (Sampling) { Sample(point, false); return; }
        if (!IsMouseCaptured) return;
        if (e.LeftButton != MouseButtonState.Pressed) { ReleaseMouseCapture(); return; }
        var box = Bounds;
        if (!Cropping)
        {
            SetView(new(_origin.Zoom, Math.Clamp(_origin.X - (point.X - _start.X) / box.Width, 0, 1),
                Math.Clamp(_origin.Y - (point.Y - _start.Y) / box.Height, 0, 1)), true);
            return;
        }
        Selection = CropBounds(_start, point, box, Picture.PixelWidth, Picture.PixelHeight, Ratio);
        Selected?.Invoke();
        InvalidateVisual();
    }

    internal static Int32Rect CropBounds(Point start, Point end, Rect bounds, int width, int height, double ratio)
    {
        int X(double x) => Math.Clamp((int)Math.Round((x - bounds.X) * width / bounds.Width), 0, width);
        int Y(double y) => Math.Clamp((int)Math.Round((y - bounds.Y) * height / bounds.Height), 0, height);
        int x = X(start.X), y = Y(start.Y), dx = X(end.X) - x, dy = Y(end.Y) - y;
        if (ratio > 0)
        {
            if (Math.Abs(dx) > Math.Abs(dy) * ratio) dx = Math.Sign(dx) * (int)Math.Round(Math.Abs(dy) * ratio);
            else dy = Math.Sign(dy) * (int)Math.Round(Math.Abs(dx) / ratio);
        }
        if (dx == 0 || dy == 0) return Int32Rect.Empty;
        return new(Math.Min(x, x + dx), Math.Min(y, y + dy), Math.Abs(dx), Math.Abs(dy));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Picture == null) return;
        var bounds = Bounds;
        dc.DrawImage(Picture, bounds);
        var s = Selection;
        if (!Cropping || s.IsEmpty) return;
        double scale = bounds.Width / Picture.PixelWidth;
        var r = new Rect(bounds.X + s.X * scale, bounds.Y + s.Y * scale, s.Width * scale, s.Height * scale);
        var shade = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(bounds), new RectangleGeometry(r));
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), null, shade);
        dc.DrawRectangle(null, new Pen(Brushes.White, 1.5), r);
        var guide = new Pen(new SolidColorBrush(Color.FromArgb(130, 255, 255, 255)), 1);
        for (int i = 1; i <= 2; i++)
        {
            var x = r.Left + r.Width * i / 3;
            var y = r.Top + r.Height * i / 3;
            dc.DrawLine(guide, new Point(x, r.Top), new Point(x, r.Bottom));
            dc.DrawLine(guide, new Point(r.Left, y), new Point(r.Right, y));
        }
    }
}
