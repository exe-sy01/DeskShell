using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Media.Imaging;

namespace DeskShell.Notch;

/// <summary>Shared by the live notch and its preview. Only opacity or a brush transform moves.
/// WPF advances the animation clock without a per-frame dispatcher callback or geometry rebuild.</summary>
internal sealed partial class GlowStrip : Canvas
{
    static readonly (double Width, double Opacity)[] Strokes = [(11, 0.08), (5, 0.19), (1.6, 0.94)];
    readonly Rectangle _light = new();
    Geometry? _edge;
    Color _colour;
    string _effect = "steady";
    double _speed = 1;
    AnimationClock? _clock;
    internal bool IsAnimating => _clock != null;

    internal GlowStrip()
    {
        IsHitTestVisible = false;
        Children.Add(_light);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                SystemParameters.StaticPropertyChanged += MotionChanged;
                Start();
            }
            else
            {
                SystemParameters.StaticPropertyChanged -= MotionChanged;
                Stop();
            }
        };
    }

    internal void SetEdge(Geometry edge)
    {
        _edge = edge;
        MakeMask(VisualTreeHelper.GetDpi(this));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        MakeMask(newDpi);
    }

    // Render the three translucent strokes once at the monitor's resolution. A single moving
    // gradient then lights all three with exactly the same centre, width and phase.
    void MakeMask(DpiScale dpi)
    {
        if (_edge == null || _edge.Bounds.IsEmpty) return;
        var bounds = _edge.Bounds;
        var width = (int)Math.Ceiling((bounds.Left + bounds.Right) * dpi.DpiScaleX);
        var height = (int)Math.Ceiling((bounds.Bottom + 7) * dpi.DpiScaleY);
        var silhouette = new DrawingVisual();
        using (var dc = silhouette.RenderOpen())
        {
            foreach (var (size, opacity) in Strokes)
            {
                var pen = new Pen(new SolidColorBrush(Colors.White) { Opacity = opacity }, size) { LineJoin = PenLineJoin.Round };
                dc.DrawGeometry(null, pen, _edge);
            }
        }
        var mask = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        mask.Render(silhouette);
        mask.Freeze();
        var brush = new ImageBrush(mask);
        brush.Freeze();
        _light.Width = width / dpi.DpiScaleX;
        _light.Height = height / dpi.DpiScaleY;
        _light.OpacityMask = brush;
    }

    internal void Configure(Color colour, string effect, double speed)
    {
        speed = Math.Clamp(speed, 0.5, 2);
        if (_colour == colour && _effect == effect)
        {
            // Keep the current position when the speed slider moves.
            if (_speed != speed && _clock?.Controller is { } controller)
                controller.SpeedRatio = speed / _clock.Timeline.SpeedRatio;
            _speed = speed;
            return;
        }
        (_colour, _effect, _speed) = (colour, effect, speed);
        if (IsVisible) Start();
    }

    void MotionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Start();
    }

    void Stop()
    {
        _clock?.Controller?.Remove();
        _clock = null;
        BeginAnimation(OpacityProperty, null);
        CacheMode = null;
        _light.Fill = null;
    }

    void Start()
    {
        Stop();
        var effect = SystemParameters.ClientAreaAnimation ? _effect : "steady";
        Brush brush = UI.Frozen(_colour);
        switch (effect)
        {
            case "steady":
                break;
            case "laser":
            case "scanner":
            case "aurora":
                brush = Sweep(effect);
                break;
            case "ripple":
                brush = Ripple();
                break;
            default:
                // The halo is static for both pulses. Cache the small strip, never the clock or its contents.
                if (_barWidth == 0) CacheMode = new BitmapCache();
                DoubleAnimationBase pulse = effect == "heartbeat" ? Heartbeat() : Motion(0.25, 1, 2.4, reverse: true);
                ApplyAnimationClock(OpacityProperty, Loop(pulse));
                break;
        }
        _light.Fill = brush;
        if (_barWidth > 0) InvalidateVisual();
    }

    AnimationClock Loop(DoubleAnimationBase motion)
    {
        motion.RepeatBehavior = RepeatBehavior.Forever;
        motion.SpeedRatio = _speed;
        motion.Freeze();
        _clock = motion.CreateClock();
        // Use one phase across monitors, even when a popup interrupted just one of them.
        var period = motion.Duration.TimeSpan.TotalMilliseconds * (motion.AutoReverse ? 2 : 1);
        var phase = Environment.TickCount64 * _speed % period;
        _clock.Controller!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(phase), TimeSeekOrigin.BeginTime);
        return _clock;
    }

    static DoubleAnimation Motion(double from, double to, double seconds, bool reverse = false) =>
        new(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = reverse,
            EasingFunction = reverse ? new SineEase { EasingMode = EasingMode.EaseInOut } : null
        };

    static DoubleAnimationUsingKeyFrames Heartbeat()
    {
        var motion = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(2.2) };
        foreach (var (time, value) in new[] { (0d, 0.25), (0.24, 1), (0.47, 0.43), (0.69, 0.88), (1.36, 0.36), (2.2, 0.25) })
            motion.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(time)),
                new SineEase { EasingMode = EasingMode.EaseInOut }));
        return motion;
    }

    Color Dim(double amount) => _colour with { A = (byte)(_colour.A * amount) };
    Color Hot => Color.FromArgb(_colour.A, (byte)(210 + _colour.R / 6), (byte)(210 + _colour.G / 6), (byte)(210 + _colour.B / 6));

    static GradientStopCollection Stops(params (double Position, Color Colour)[] stops)
    {
        var result = new GradientStopCollection(stops.Select(s => new GradientStop(s.Colour, s.Position)));
        result.Freeze();
        return result;
    }

    Brush Sweep(string effect)
    {
        var shift = new TranslateTransform();
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0), RelativeTransform = shift };
        DoubleAnimation motion;
        if (effect == "laser")
        {
            // A narrow white-hot tip and a long trailing streak, entirely offscreen at the loop seam.
            brush.GradientStops = Stops((0.12, Dim(0.17)), (0.36, Dim(0.47)), (0.48, _colour),
                (0.50, Hot), (0.515, _colour), (0.56, Dim(0.17)));
            motion = Motion(-0.56, 0.88, 2.1);
        }
        else if (effect == "scanner")
        {
            brush.GradientStops = Stops((0.30, Dim(0.12)), (0.46, _colour), (0.50, Hot), (0.54, _colour), (0.70, Dim(0.12)));
            motion = Motion(-0.50, 0.50, 1.55, reverse: true);
        }
        else
        {
            var cool = Color.FromArgb(_colour.A, _colour.B, _colour.R, _colour.G);
            var warm = Color.FromArgb(_colour.A, _colour.G, _colour.B, _colour.R);
            brush.GradientStops = Stops((0, _colour), (0.24, cool), (0.42, Hot), (0.61, warm), (0.83, Dim(0.45)), (1, _colour));
            brush.SpreadMethod = GradientSpreadMethod.Repeat;
            motion = Motion(0, -1, 5.2);
        }
        shift.ApplyAnimationClock(TranslateTransform.XProperty, Loop(motion));
        return brush;
    }

    Brush Ripple()
    {
        // The ring travels out from the bottom centre and disappears beyond both ears.
        var scale = new ScaleTransform(1, 1, 0.5, 1);
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 1), GradientOrigin = new Point(0.5, 1), RadiusX = 0.5, RadiusY = 1,
            GradientStops = Stops((0.59, Dim(0.18)), (0.79, _colour), (0.86, Hot), (0.92, _colour), (1, Dim(0.18))),
            RelativeTransform = scale
        };
        var clock = Loop(Motion(0.01, 2.45, 2.6));
        scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, clock);
        scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty, clock);
        return brush;
    }
}
