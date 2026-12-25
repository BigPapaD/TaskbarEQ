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

    private static readonly SessionChoice<GlobalSystemMediaTransportControlsSession> Choice = new(s => s.SourceAppUserModelId, IsSessionPlaying);

    private readonly Control _owner;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string? _sessionId;
    private readonly List<GlobalSystemMediaTransportControlsSession> _watched = [];
    private volatile bool _sessionsDirty = true;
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
        if (_manager is null) return [];
        try
        {
            return _manager.GetSessions()
                .Select(s => s.SourceAppUserModelId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(id => new MediaSource(id, FriendlyName(id)))
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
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
            bool ok = await session.TryChangePlaybackPositionAsync((_startTime + target).Ticks);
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
                var timeline = session.GetTimelineProperties();
                var now = timeline.Position - timeline.StartTime;
                if (session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    now += DateTimeOffset.Now - timeline.LastUpdatedTime;
                }
                // Only trust a timeline the player reported after our request; otherwise "previous" could
                // jump to the previous song when the seek actually worked.
                bool fresh = timeline.LastUpdatedTime >= requestedAt;
                if (fresh && now > TimeSpan.FromSeconds(3))
                {
                    await session.TrySkipPreviousAsync();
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
            await action(session);
        }
        catch (Exception)
        {
            NativeMethods.SendMediaKey(fallbackKey);
        }
    }

    private async Task RefreshCoreAsync()
    {
        if (_manager is null) return;

        // Before looking, so that a change during it isn't missed.
        bool renew = _sessionsDirty;
        _sessionsDirty = false;
        GlobalSystemMediaTransportControlsSession? picked = null;
        string? pickedId = null;
        bool change = true;
        try
        {
            picked = PickSession(_manager, renew);
            pickedId = picked?.SourceAppUserModelId;
            change = renew || Choice.ShouldSwitch(picked, _session, _sessionId);
        }
        catch (Exception)
        {
            picked = null;
            _sessionsDirty = true; // look again at everything next time
        }

        if (change)
        {
            Unhook();
            _session = picked;
            _sessionId = pickedId;
            Hook();
        }

        var session = _session;
        if (session is null)
        {
            Clear();
            return;
        }

        try
        {
            var info = session.GetPlaybackInfo();
            var status = info.PlaybackStatus;
            IsPlaying = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            _playbackRate = info.PlaybackRate is double rate && rate > 0 ? rate : 1;
            var controls = info.Controls;
            CanPrevious = controls.IsPreviousEnabled;
            CanNext = controls.IsNextEnabled;

            var timeline = session.GetTimelineProperties();
            _startTime = timeline.StartTime;
            var duration = timeline.EndTime - timeline.StartTime;
            Duration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
            _position = timeline.Position - timeline.StartTime;
            _positionUpdatedAt = timeline.LastUpdatedTime;
            CanSeek = controls.IsPlaybackPositionEnabled && Duration > TimeSpan.Zero;

            // Some players occasionally never answer; without a time limit that would freeze the display for good.
            var props = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(CallTimeout);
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

    private GlobalSystemMediaTransportControlsSession? PickSession(GlobalSystemMediaTransportControlsSessionManager manager, bool renew)
    {
        var sessions = manager.GetSessions();
        if (renew) Watch(sessions);
        return Choice.Pick(sessions, manager.GetCurrentSession(), _session, _sessionId, PreferredAppId);
    }

    /// <summary>
    /// Notices when any of the sessions starts or stops. Windows need not tell when the second copy of an app starts,
    /// as the current app stays the same then.
    /// </summary>
    private void Watch(IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions)
    {
        Unwatch();
        foreach (var session in sessions)
        {
            try
            {
                session.PlaybackInfoChanged += OnPlaybackInfoChanged;
                _watched.Add(session);
            }
            catch (Exception)
            {
                // It just closed.
            }
        }
    }

    private void Unwatch()
    {
        foreach (var session in _watched)
        {
            try
            {
                session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            }
            catch (Exception)
            {
                // Already gone.
            }
        }
        _watched.Clear();
    }

    private static bool IsSessionPlaying(GlobalSystemMediaTransportControlsSession s)
    {
        try
        {
            return s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch (Exception)
        {
            return false;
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

    private void Hook()
    {
        if (_session is null) return;
        _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
        _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
    }

    private void Unhook()
    {
        if (_session is null) return;
        try
        {
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }
        catch (Exception)
        {
            // Session already gone.
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) => Post();

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        _sessionsDirty = true;
        Post();
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        // The artwork can change without the title changing (late artwork update): always re-read it.
        _coverDirty = true;
        Post();
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => Post();
    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => Post();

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
        Unhook();
        Unwatch();
        _session = null;
        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager.SessionsChanged -= OnSessionsChanged;
            _manager = null;
        }
    }
}
