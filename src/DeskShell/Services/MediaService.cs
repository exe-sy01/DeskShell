using System.IO;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace DeskShell.Services;

public sealed record NowPlaying(string Title, string Artist, bool IsPlaying, BitmapImage? Art)
{
    internal SpotifyTrack? Spotify { get; init; }
    internal string Byline => string.Join("  ·  ", new[]
    {
        Spotify?.Artist is { Length: > 0 } names ? names : Artist, Spotify?.Album
    }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
}

/// <summary>Follows whatever app Windows considers the current media session (Spotify, browsers, etc.).</summary>
public sealed class MediaService : IDisposable
{
    internal SpotifyLink SpotifyLink { get; } = new();
    internal SpotifyUpdate? Spotify => SpotifyLink.Current;
    GlobalSystemMediaTransportControlsSessionManager? _manager;
    GlobalSystemMediaTransportControlsSession? _session;
    int _reportedMatch;

    /// <summary>May run off the UI thread. Raised for track, playback or Spotify detail changes.</summary>
    public event Action? Changed;

    public async Task StartAsync()
    {
        SpotifyLink.Changed += OnSpotifyChanged;
        SpotifyLink.Start();
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => AttachSession();
            AttachSession();
        }
        catch (Exception ex)
        {
            Log.Error("Media sessions are unavailable", ex);
        }
    }

    void OnSpotifyChanged() => Changed?.Invoke();

    public void Dispose()
    {
        SpotifyLink.Changed -= OnSpotifyChanged;
        SpotifyLink.Dispose();
    }

    internal static SpotifyTrack? Match(string appId, string title, SpotifyTrack? track)
    {
        if (track == null || !(appId.Equals("Spotify.exe", StringComparison.OrdinalIgnoreCase)
            || appId.StartsWith("SpotifyAB.SpotifyMusic_", StringComparison.OrdinalIgnoreCase))) return null;
        return string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Equals(track.Title, StringComparison.OrdinalIgnoreCase) ? track : null;
    }

    void AttachSession()
    {
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnSessionChanged;
            _session.PlaybackInfoChanged -= OnSessionChanged;
        }

        _session = _manager?.GetCurrentSession();
        if (_session != null)
        {
            _session.MediaPropertiesChanged += OnSessionChanged;
            _session.PlaybackInfoChanged += OnSessionChanged;
        }
        Changed?.Invoke();
    }

    void OnSessionChanged(GlobalSystemMediaTransportControlsSession s, object e) => Changed?.Invoke();

    public async Task<NowPlaying?> GetAsync()
    {
        var session = _session;
        if (session == null) return null;
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (props == null || string.IsNullOrWhiteSpace(props.Title)) return null;

            var playing = session.GetPlaybackInfo()?.PlaybackStatus ==
                          GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            BitmapImage? art = null;
            if (props.Thumbnail != null)
            {
                using var winStream = await props.Thumbnail.OpenReadAsync();
                var buffer = new MemoryStream();
                await winStream.AsStreamForRead().CopyToAsync(buffer);
                buffer.Position = 0;
                art = new BitmapImage();
                art.BeginInit();
                art.CacheOption = BitmapCacheOption.OnLoad;
                art.DecodePixelWidth = 128;
                art.StreamSource = buffer;
                art.EndInit();
                art.Freeze();
            }

            var details = Match(session.SourceAppUserModelId, props.Title, Spotify?.Track);
            if (details != null && Interlocked.Exchange(ref _reportedMatch, 1) == 0)
                Log.Info("Spicetify details matched the Windows media session");
            return new NowPlaying(props.Title, props.Artist ?? "", playing, art) { Spotify = details };
        }
        catch (Exception ex)
        {
            Log.Error("Could not read the current media", ex);
            return null;
        }
    }

    public Task PlayPauseAsync() => _session?.TryTogglePlayPauseAsync().AsTask() ?? Task.CompletedTask;
    public Task NextAsync() => _session?.TrySkipNextAsync().AsTask() ?? Task.CompletedTask;
    public Task PreviousAsync() => _session?.TrySkipPreviousAsync().AsTask() ?? Task.CompletedTask;
}
