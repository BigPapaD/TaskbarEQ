namespace TaskbarEQ;

/// <summary>
/// Decides which media session the player shows. One app can have several, such as two windows of the same player, and
/// Windows gives those the same app id.
/// </summary>
/// <typeparam name="T">A media session.</typeparam>
/// <param name="appId">The app a session belongs to.</param>
/// <param name="isPlaying">False also for a session that is gone.</param>
internal sealed class SessionChoice<T>(Func<T, string> appId, Func<T, bool> isPlaying) where T : class
{
    /// <summary>The session to show; null when there is none.</summary>
    /// <param name="sessions">All there are.</param>
    /// <param name="current">The one Windows considers current.</param>
    /// <param name="shown">The one on display.</param>
    /// <param name="shownApp">Its app, which may have opened a new session since.</param>
    /// <param name="preferredApp">The app picked by the user; null for whatever is playing.</param>
    public T? Pick(IReadOnlyList<T> sessions, T? current, T? shown, string? shownApp, string? preferredApp)
    {
        if (preferredApp is not null && OfApp(sessions, shown, preferredApp) is T preferred) return preferred;

        if (current is not null && isPlaying(current)) return current;
        if (sessions.FirstOrDefault(isPlaying) is T playing) return playing;

        // Nothing is playing: stick with what we had (e.g. paused Spotify) rather than jumping around.
        if (shownApp is not null && OfApp(sessions, shown, shownApp) is T previous) return previous;
        return current ?? (sessions.Count > 0 ? sessions[0] : null);
    }

    /// <summary>
    /// True when the picked session should replace the one on display. Within one app only when that one has gone quiet and
    /// the other plays: Windows may hand out a new object for the same session every time, so comparing them proves nothing.
    /// </summary>
    public bool ShouldSwitch(T? picked, T? shown, string? shownApp)
    {
        if (picked is null || shown is null) return !ReferenceEquals(picked, shown);
        return !SameApp(appId(picked), shownApp) || (isPlaying(picked) && !isPlaying(shown));
    }

    /// <summary>The app's session that plays, else the one on display, else its first. If several play, the one on display stays.</summary>
    private T? OfApp(IReadOnlyList<T> sessions, T? shown, string app)
    {
        var own = sessions.Where(s => SameApp(appId(s), app)).ToList();
        var known = own.FirstOrDefault(s => s.Equals(shown));
        if (known is not null && isPlaying(known)) return known;
        return own.FirstOrDefault(isPlaying) ?? known ?? own.FirstOrDefault();
    }

    private static bool SameApp(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
