using Windows.Media.Control;

namespace TaskbarEQ;

/// <summary>
/// One media session together with the last things Windows told about it.
/// Reading a session's playback state or timeline while Windows is replacing them damages memory inside Windows'
/// own library, and the app dies of it at some later moment, usually in the garbage collector
/// (https://github.com/microsoft/windows-rs/issues/3734). So both are read only when Windows has just announced a new
/// one, plus once at the start as Windows doesn't announce what is already there. Everything else uses the copies.
/// The events arrive on thread-pool threads; the properties can be read on any thread.
/// </summary>
internal sealed class MediaSession : IDisposable
{
    public sealed record PlaybackState(bool IsPlaying, double Rate, bool CanPrevious, bool CanNext, bool CanSeek)
    {
        public static readonly PlaybackState Gone = new(false, 1, false, false, false);
    }

    public sealed record TimelineState(TimeSpan Start, TimeSpan End, TimeSpan Position, DateTimeOffset UpdatedAt)
    {
        public static readonly TimelineState Gone = new(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, default);
    }

    private readonly Lock _reading = new(); // two announcements can come at once
    private PlaybackState? _playback;
    private TimelineState? _timeline;

    /// <summary>Throws when the session has just closed.</summary>
    public MediaSession(GlobalSystemMediaTransportControlsSession session)
    {
        Session = session;
        AppId = session.SourceAppUserModelId;
        try
        {
            session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
            session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            // Listening came first, so nothing is missed; what was announced meanwhile is newer than this.
            if (Volatile.Read(ref _playback) is null) Interlocked.CompareExchange(ref _playback, ReadPlayback(), null);
            if (Volatile.Read(ref _timeline) is null) Interlocked.CompareExchange(ref _timeline, ReadTimeline(), null);
        }
        catch (Exception)
        {
            Dispose();
            throw;
        }
    }

    /// <summary>For commands and the track info. Don't read its playback info or timeline.</summary>
    public GlobalSystemMediaTransportControlsSession Session { get; }

    public string AppId { get; }
    public PlaybackState Playback => Volatile.Read(ref _playback) ?? PlaybackState.Gone;
    public TimelineState Timeline => Volatile.Read(ref _timeline) ?? TimelineState.Gone;

    // All raised on thread-pool threads.
    public event Action<MediaSession>? PlaybackChanged;
    public event Action<MediaSession>? TimelineChanged;
    public event Action<MediaSession>? TrackChanged;

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        lock (_reading)
        {
            try
            {
                Volatile.Write(ref _playback, ReadPlayback());
            }
            catch (Exception)
            {
                Volatile.Write(ref _playback, PlaybackState.Gone); // it closed; the list of sessions changes next
            }
        }
        PlaybackChanged?.Invoke(this);
    }

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        lock (_reading)
        {
            try
            {
                Volatile.Write(ref _timeline, ReadTimeline());
            }
            catch (Exception)
            {
                return; // it closed
            }
        }
        TimelineChanged?.Invoke(this);
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        TrackChanged?.Invoke(this);

    private PlaybackState ReadPlayback()
    {
        var info = Session.GetPlaybackInfo();
        var controls = info.Controls;
        return new PlaybackState(
            info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            info.PlaybackRate is double rate && rate > 0 ? rate : 1,
            controls.IsPreviousEnabled,
            controls.IsNextEnabled,
            controls.IsPlaybackPositionEnabled);
    }

    private TimelineState ReadTimeline()
    {
        var timeline = Session.GetTimelineProperties();
        return new TimelineState(timeline.StartTime, timeline.EndTime, timeline.Position, timeline.LastUpdatedTime);
    }

    /// <summary>Stops listening to it.</summary>
    public void Dispose()
    {
        try
        {
            Session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            Session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            Session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        }
        catch (Exception)
        {
            // Already gone.
        }
    }
}
