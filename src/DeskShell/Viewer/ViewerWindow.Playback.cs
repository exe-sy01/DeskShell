using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DeskShell.Viewer;

public partial class ViewerWindow
{
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(180) };
    readonly DispatcherTimer _animation = new();
    MediaElement? _movie;
    int _frame;
    bool _playing, _syncSeek, _loop, _ended;
    double _speed = 1;
    internal TimeSpan Position => _movie?.Position ?? TimeSpan.Zero;
    internal bool Playing => _playing;
    internal MediaElement? Player => _movie;

    static string Stamp(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    void SetupPlayback()
    {
        _clock.Tick += (_, _) =>
        {
            if (_movie == null || Seek.IsMouseCaptureWithin) return;
            _syncSeek = true;
            Seek.Value = Position.TotalSeconds;
            Elapsed.Text = Stamp(Seek.Value);
            _syncSeek = false;
        };
        Seek.ValueChanged += (_, _) =>
        {
            if (_movie == null || _syncSeek) return;
            _ended = false;
            _movie.Position = TimeSpan.FromSeconds(Seek.Value);
            Elapsed.Text = Stamp(Seek.Value);
        };
        Volume.ValueChanged += (_, _) =>
        {
            if (_movie != null) _movie.Volume = Volume.Value;
            VolumeButton.Tag = Volume.Value == 0 || _movie?.IsMuted == true ? "\uE74F" : "\uE767";
        };
        _animation.Tick += (_, _) =>
        {
            if (_image is not { Animated: true }) { _animation.Stop(); return; }
            _frame = (_frame + 1) % _image.Frames.Length;
            var frame = _image.Frames[_frame];
            MainImage.Picture = frame.Bitmap;
            _animation.Interval = TimeSpan.FromMilliseconds(frame.Delay);
        };
    }

    void StartAnimation()
    {
        _frame = 0;
        _animation.Interval = TimeSpan.FromMilliseconds(_image!.Frames[0].Delay);
        _animation.IsEnabled = _layout.Animate || _slides.IsEnabled;
        Animate.Tag = _animation.IsEnabled ? "\uE769" : "\uE768";
    }

    void StartMovie(string path)
    {
        Seek.Value = Seek.Maximum = 0;
        Duration.Text = Elapsed.Text = "0:00";
        var player = _movie = new MediaElement
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true,
            Stretch = Stretch.Uniform, Volume = Volume.Value, IsHitTestVisible = false
        };
        VideoHost.Children.Add(player);
        player.MediaOpened += (_, _) =>
        {
            if (player != _movie) return;
            if (!player.HasVideo) { StopMovie(); Fail("This video codec is unavailable. Try your default video app."); return; }
            if (player.NaturalDuration.HasTimeSpan)
            {
                Seek.Maximum = player.NaturalDuration.TimeSpan.TotalSeconds;
                Duration.Text = Stamp(Seek.Maximum);
            }
            player.SpeedRatio = _speed;
            Flash("");
            if (InfoPanel.IsVisible) RefreshInfo();
        };
        player.MediaEnded += (_, _) =>
        {
            if (player != _movie) return;
            if (_loop && !_slides.IsEnabled) { player.Position = TimeSpan.Zero; player.Play(); return; }
            _ended = true;
            SetPlaying(false);
            if (_slides.IsEnabled) Navigate(1);
        };
        player.MediaFailed += (_, _) =>
        {
            if (player != _movie) return;
            StopMovie();
            Fail("Windows couldn't decode this video. Check the file and its codec, or open it in your default video app.");
        };
        player.Source = new Uri(path, UriKind.Absolute);
        VolumeButton.Tag = Volume.Value == 0 ? "\uE74F" : "\uE767";
        SetPlaying(_layout.Autoplay || _slides.IsEnabled);
    }

    void StopMovie()
    {
        _clock.Stop();
        var player = _movie;
        _movie = null;
        _playing = _ended = false;
        player?.Close();
        VideoHost.Children.Clear();
    }

    void SetPlaying(bool playing)
    {
        if (_movie == null) return;
        if (playing)
        {
            if (_ended) { _movie.Position = TimeSpan.Zero; _ended = false; }
            _movie.Play();
            _clock.Start();
        }
        else { _movie.Pause(); _clock.Stop(); }
        _playing = playing;
        Play.Tag = playing ? "\uE769" : "\uE768";
    }

    void PlayClick(object sender, RoutedEventArgs e)
    {
        if (_movie != null) SetPlaying(!_playing);
        else if (_image?.Animated == true)
        {
            _animation.IsEnabled = !_animation.IsEnabled;
            Animate.Tag = _animation.IsEnabled ? "\uE769" : "\uE768";
        }
        else if (_image != null) SlidesClick(sender, e);
    }
    void MovieClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { SetPlaying(!_playing); ToggleFull(); }
        else SetPlaying(!_playing);
    }
    void MuteClick(object sender, RoutedEventArgs e)
    {
        if (_movie == null) return;
        _movie.IsMuted = !_movie.IsMuted;
        VolumeButton.Tag = _movie.IsMuted || Volume.Value == 0 ? "\uE74F" : "\uE767";
    }
    void SpeedClick(object sender, RoutedEventArgs e)
    {
        _speed = _speed switch { 1 => 1.25, 1.25 => 1.5, 1.5 => 2, 2 => .5, .5 => .75, _ => 1 };
        if (_movie != null) _movie.SpeedRatio = _speed;
        Rate.Content = $"{_speed:0.##}×";
    }
    void RepeatClick(object sender, RoutedEventArgs e)
    {
        _loop = !_loop;
        Mark(Repeat, _loop);
    }
}
