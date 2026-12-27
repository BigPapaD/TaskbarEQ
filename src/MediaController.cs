using System.IO;
using Windows.Media.Control;
using Windows.Storage.Streams;
using TaskbarEQ.Native;

namespace TaskbarEQ;

internal sealed record MediaSource(string AppId, string Name);

/// <summary>What the player displays about the current track.</summary>
internal interface IPlayback
{
    bool HasSession { get; }
    string? SourceName { get; }
    string? Title { get; }
    string? Artist { get; }
    Image? Cover { get; }
    bool IsPlaying { get; }
    bool CanPrevious { get; }
    bool CanNext { get; }
    bool CanSeek { get; }
    TimeSpan Duration { get; }
    TimeSpan Position { get; }
}

/// <summary>
/// Wraps the Windows global media sessions (SMTC): Spotify, browsers playing YouTube Music, etc.
/// All public members must be used on the UI thread; WinRT events are marshalled there.
/// </summary>
internal sealed class MediaController : IPlayback, IDisposable
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StaleCoverPeriod = TimeSpan.FromSeconds(2); // ends before the second re-check

    private static readonly SessionChoice<MediaSession> Choice = new(s => s.AppId, s => s.Playback.IsPlaying);

    private readonly Control _owner;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private List<MediaSession> _sessions = [];
    private volatile MediaSession? _session; // the one on display
    private string? _sessionId;
    private MediaSession? _current; // the one Windows considers current, if it is known which object that is
    private string? _currentApp;
    private volatile bool _sessionsDirty = true;
    private volatile bool _currentDirty = true;
    private bool _refreshing;
    private bool _refreshAgain;
    private bool _disposed;
    private string? _mediaKey;
    private string? _albumKey;
    private double _playbackRate = 1;
    private bool _coverDirty;
    private string? _coverHash;
    private string? _previousTrackCoverHash;
    private DateTime _trackChangedAt;
    private TimeSpan _startTime;
    private TimeSpan _position;
    private DateTimeOffset _positionUpdatedAt;

    public MediaController(Control owner) => _owner = owner;

    /// <summary>Raised on the UI thread after the state was refreshed.</summary>
    public event EventHandler? Changed;

    /// <summary>App to control; null picks the active session automatically.</summary>
    public string? PreferredAppId { get; private set; }

    public bool HasSession => _session is not null;
    public string? SourceAppId => _sessionId;
    public string? SourceName => _sessionId is null ? null : FriendlyName(_sessionId);
    public string? Title { get; private set; }
    public string? Artist { get; private set; }

    /// <summary>Album art. Owned by the controller; disposed when replaced.</summary>
    public Image? Cover { get; private set; }

    public bool IsPlaying { get; private set; }
    public bool CanPrevious { get; private set; }
    public bool CanNext { get; private set; }
    public bool CanSeek { get; private set; }
    public TimeSpan Duration { get; private set; }

    public TimeSpan Position
    {
        get
        {
            if (Duration <= TimeSpan.Zero) return TimeSpan.Zero;
            var p = _position;
            if (IsPlaying && _positionUpdatedAt.Year > 2000)
            {
                p += (DateTimeOffset.Now - _positionUpdatedAt) * _playbackRate;
            }
            return p < TimeSpan.Zero ? TimeSpan.Zero : p > Duration ? Duration : p;
        }
    }

    public async Task InitializeAsync()
    {
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.CurrentSessionChanged += OnCurrentSessionChanged;
        _manager.SessionsChanged += OnSessionsChanged;
        RequestRefresh();
    }

    public void SetPreferredApp(string? appId)
    {
        PreferredAppId = appId;
        RequestRefresh();
    }

    public IReadOnlyList<MediaSource> GetSources()
    {
        return _sessions
            .Select(s => s.AppId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => new MediaSource(id, FriendlyName(id)))
            .ToList();
    }

    public Task PlayPauseAsync() => RunAsync(s => s.TryTogglePlayPauseAsync().AsTask(), NativeMethods.VK_MEDIA_PLAY_PAUSE);
    public Task NextAsync() => RunAsync(s => s.TrySkipNextAsync().AsTask(), NativeMethods.VK_MEDIA_NEXT_TRACK);
    public Task PreviousAsync() => RunAsync(s => s.TrySkipPreviousAsync().AsTask(), NativeMethods.VK_MEDIA_PREV_TRACK);

    public async Task SeekAsync(TimeSpan position)
    {
        var session = _session;
        if (session is null || !CanSeek) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        bool toStart = position < TimeSpan.FromSeconds(0.5);
        try
        {
            // Several players (Spotify, Chromium browsers) silently ignore a request for position 0, which
            // they treat as "no position". Ask for 1 ms instead: indistinguishable, but they honour it.
            var target = toStart ? TimeSpan.FromMilliseconds(1) : position;
            var requestedAt = DateTimeOffset.Now;
            bool ok = await session.Session.TryChangePlaybackPositionAsync((_startTime + target).Ticks);
            if (ok)
            {
                _position = position;
                _positionUpdatedAt = DateTimeOffset.Now;
            }

            if (toStart)
            {
                // Still not back at the start? "Previous" restarts the current song in practically every
                // player when it is more than a few seconds in.
                await Task.Delay(500);
                if (!ReferenceEquals(session, _session)) return;
                var timeline = session.Timeline;
                var now = timeline.Position - timeline.Start;
                if (session.Playback.IsPlaying)
                {
                    now += DateTimeOffset.Now - timeline.UpdatedAt;
                }
                // Only trust a timeline the player reported after our request; otherwise "previous" could
                // jump to the previous song when the seek actually worked.
                bool fresh = timeline.UpdatedAt >= requestedAt;
                if (fresh && now > TimeSpan.FromSeconds(3))
                {
                    await session.Session.TrySkipPreviousAsync();
                }
            }
        }
        catch (Exception)
        {
            // Session went away; the next refresh picks that up.
        }
    }

    public void RequestRefresh()
    {
        if (_disposed) return;
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }
        _ = RefreshLoopAsync();
    }

    private async Task RefreshLoopAsync()
    {
        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                await RefreshCoreAsync();
                if (_disposed) return;
                Changed?.Invoke(this, EventArgs.Empty);
            }
            while (_refreshAgain);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task RunAsync(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action, byte fallbackKey)
    {
        var session = _session;
        if (session is null)
        {
            NativeMethods.SendMediaKey(fallbackKey);
            return;
        }
        try
        {
            await action(session.Session);
        }
        catch (Exception)
        {
            NativeMethods.SendMediaKey(fallbackKey);
        }
    }

    private async Task RefreshCoreAsync()
    {
        if (_manager is null) return;

        MediaSession? picked = null;
        bool change = true;
        try
        {
            bool renewed = UpdateSessions(_manager);
            var current = _current ?? (_currentApp is null ? null : Choice.OfApp(_sessions, _session, _currentApp));
            picked = Choice.Pick(_sessions, current, _session, _sessionId, PreferredAppId);
            change = renewed || Choice.ShouldSwitch(picked, _session, _sessionId);
        }
        catch (Exception)
        {
            picked = null;
            _sessionsDirty = true; // look again at everything next time
        }

        if (change)
        {
            _session = picked;
            _sessionId = picked?.AppId;
        }

        var session = _session;
        if (session is null)
        {
            Clear();
            return;
        }

        try
        {
            var playback = session.Playback;
            IsPlaying = playback.IsPlaying;
            _playbackRate = playback.Rate;
            CanPrevious = playback.CanPrevious;
            CanNext = playback.CanNext;

            var timeline = session.Timeline;
            _startTime = timeline.Start;
            var duration = timeline.End - timeline.Start;
            Duration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
            _position = timeline.Position - timeline.Start;
            _positionUpdatedAt = timeline.UpdatedAt;
            CanSeek = playback.CanSeek && Duration > TimeSpan.Zero;

            // Some players occasionally never answer; without a time limit that would freeze the display for good.
            var props = await session.Session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(CallTimeout);
            if (props is null) return;

            Title = props.Title;
            Artist = string.IsNullOrWhiteSpace(props.Artist) ? props.AlbumArtist : props.Artist;

            string key = $"{_sessionId}\n{props.Title}\n{props.Artist}\n{props.AlbumTitle}";
            if (key != _mediaKey)
            {
                _mediaKey = key;
                _coverDirty = true;
                _previousTrackCoverHash = _coverHash ?? _previousTrackCoverHash;
                _trackChangedAt = DateTime.UtcNow;
                // Next song of the same album: the artwork stays, so keep it instead of blinking to the placeholder.
                string? albumKey = AlbumKey(_sessionId, props);
                if (albumKey is null || albumKey != _albumKey) SetCover(null, null);
                _albumKey = albumKey;
                // Many players (Spotify, browsers) announce the new title first and swap the artwork a moment
                // later, so the first thumbnail we read is often still the previous song's. Look again shortly.
                ScheduleCoverRecheck(key);
            }

            if (_coverDirty && props.Thumbnail is not null)
            {
                _coverDirty = false;
                var (bytes, hash) = await ReadThumbnailAsync(props.Thumbnail);
                // Right after a track change the same picture as the last song is most likely stale artwork.
                // Only accept it once the player had a few seconds to update (two songs can share a picture).
                bool probablyStale = hash == _previousTrackCoverHash && DateTime.UtcNow - _trackChangedAt < StaleCoverPeriod;
                if (_mediaKey == key && bytes is not null && hash != _coverHash && !probablyStale)
                {
                    SetCover(DecodeCover(bytes), hash);
                }
            }
        }
        catch (Exception)
        {
            // The session can disappear between calls (app closed); the SessionsChanged event follows.
        }
    }

    /// <summary>
    /// Asks Windows for the sessions and the current one, but only after it told that those changed: see <see cref="MediaSession"/>.
    /// All of them are listened to, as Windows need not tell when the second copy of an app starts: the current app stays the
    /// same then.
    /// </summary>
    /// <returns>True when the sessions were looked at anew.</returns>
    private bool UpdateSessions(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        // Before looking, so that a change during it isn't missed.
        bool renew = _sessionsDirty;
        _sessionsDirty = false;
        bool renewCurrent = renew || _currentDirty;
        _currentDirty = false;

        if (renew)
        {
            var found = manager.GetSessions();
            var old = _sessions;
            _sessions = [];
            foreach (var session in found)
            {
                // Keeping what is known about a session saves reading it again.
                var known = old.FirstOrDefault(s => s.Session.Equals(session));
                if (known is not null) old.Remove(known);
                if ((known ?? Watch(session)) is MediaSession watched) _sessions.Add(watched);
            }
            foreach (var gone in old) gone.Dispose();
        }
        if (renewCurrent)
        {
            var current = manager.GetCurrentSession();
            _current = current is null ? null : _sessions.FirstOrDefault(s => s.Session.Equals(current));
            _currentApp = current?.SourceAppUserModelId;
        }
        return renew;
    }

    private MediaSession? Watch(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var watched = new MediaSession(session);
            watched.PlaybackChanged += OnPlaybackChanged;
            watched.TimelineChanged += OnTimelineChanged;
            watched.TrackChanged += OnTrackChanged;
            return watched;
        }
        catch (Exception)
        {
            return null; // it just closed
        }
    }

    private static async Task<(byte[]? Bytes, string? Hash)> ReadThumbnailAsync(IRandomAccessStreamReference thumbnail)
    {
        try
        {
            using var ras = await thumbnail.OpenReadAsync().AsTask().WaitAsync(CallTimeout);
            using var stream = ras.AsStream();
            using var ms = new MemoryStream();
            using var timeout = new CancellationTokenSource(CallTimeout);
            await stream.CopyToAsync(ms, timeout.Token).WaitAsync(CallTimeout);
            byte[] bytes = ms.ToArray();
            if (bytes.Length == 0) return (null, null);
            return (bytes, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    private static Image? DecodeCover(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            using var img = Image.FromStream(ms);
            return new Bitmap(img);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void SetCover(Image? cover, string? hash)
    {
        var old = Cover;
        Cover = cover;
        _coverHash = hash;
        if (old is not null && !ReferenceEquals(old, cover)) old.Dispose();
    }

    /// <summary>Identifies an album, or null when the player doesn't tell enough to be sure.</summary>
    private static string? AlbumKey(string? sessionId, GlobalSystemMediaTransportControlsSessionMediaProperties props)
    {
        if (string.IsNullOrWhiteSpace(props.AlbumTitle)) return null;
        // "Greatest Hits" exists many times: the artist has to match too.
        string by = string.IsNullOrWhiteSpace(props.AlbumArtist) ? props.Artist : props.AlbumArtist;
        return string.IsNullOrWhiteSpace(by) ? null : $"{sessionId}\n{props.AlbumTitle}\n{by}";
    }

    /// <summary>Re-reads the artwork a few times after a track change, in case the player updated it late.</summary>
    private async void ScheduleCoverRecheck(string key)
    {
        foreach (int delay in new[] { 600, 1500, 3500, 7000 })
        {
            await Task.Delay(delay);
            if (_disposed || _mediaKey != key) return;
            _coverDirty = true;
            RequestRefresh();
        }
    }

    private void Clear()
    {
        Title = null;
        Artist = null;
        SetCover(null, null);
        IsPlaying = false;
        CanPrevious = false;
        CanNext = false;
        CanSeek = false;
        Duration = TimeSpan.Zero;
        _mediaKey = null;
        _albumKey = null;
        _coverDirty = false;
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        _currentDirty = true;
        Post();
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        _sessionsDirty = true;
        Post();
    }

    private void OnPlaybackChanged(MediaSession session) => Post();

    private void OnTimelineChanged(MediaSession session)
    {
        if (ReferenceEquals(session, _session)) Post();
    }

    private void OnTrackChanged(MediaSession session)
    {
        if (!ReferenceEquals(session, _session)) return;
        // The artwork can change without the title changing (late artwork update): always re-read it.
        _coverDirty = true;
        Post();
    }

    // WinRT raises events on thread-pool threads.
    private void Post()
    {
        if (_disposed || !_owner.IsHandleCreated || _owner.IsDisposed) return;
        try
        {
            _owner.BeginInvoke(new Action(RequestRefresh));
        }
        catch (InvalidOperationException)
        {
            // Window is closing.
        }
    }

    public static string FriendlyName(string appId)
    {
        string id = appId.ToLowerInvariant();
        // Installed web apps (PWAs) report the browser plus an app id; match them against the Start menu entries.
        if (id.Contains("cinhimbnkkghhklpknlkffjgod")) return "YouTube Music"; // YouTube Music web app
        if (id.Contains("spotify")) return "Spotify";
        if (id.Contains("music.youtube") || id.Contains("youtube music") || id.Contains("youtubemusic")) return "YouTube Music";
        if (id.Contains("msedge")) return "Microsoft Edge";
        if (id.Contains("chrome")) return "Google Chrome";
        if (id.Contains("firefox") || id.Contains("308046b0af4a39cb")) return "Firefox";
        if (id.Contains("brave")) return "Brave";
        if (id.Contains("opera")) return "Opera";
        if (id.Contains("vivaldi")) return "Vivaldi";
        if (id.Contains("applemusic") || id.Contains("appleinc")) return "Apple Music";
        if (id.Contains("zunemusic") || id.Contains("mediaplayer")) return "Media Player";
        if (id.Contains("deezer")) return "Deezer";
        if (id.Contains("tidal")) return "TIDAL";
        if (id.Contains("vlc")) return "VLC";

        // Packaged apps look like "Publisher.App_hash!App"; desktop apps like "foo.exe".
        string name = appId;
        int bang = name.IndexOf('!');
        if (bang > 0) name = name[..bang];
        int underscore = name.IndexOf('_');
        if (underscore > 0) name = name[..underscore];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        int dot = name.LastIndexOf('.');
        if (dot > 0 && dot < name.Length - 1 && bang > 0) name = name[(dot + 1)..];
        return name;
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var session in _sessions) session.Dispose();
        _sessions = [];
        _session = _current = null;
        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager.SessionsChanged -= OnSessionsChanged;
            _manager = null;
        }
    }
}
