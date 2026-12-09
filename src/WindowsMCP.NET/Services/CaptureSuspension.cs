namespace WindowsMcpNet.Services;

/// <summary>
/// Keeps the control overlay out of the server's own screen captures without <c>WDA_EXCLUDEFROMCAPTURE</c>
/// (which also hides it from every remote-support picture: TeamViewer, mirrored RDP, Teams sharing). Every capture
/// runs inside <see cref="Suspend"/>: a counter of the captures in flight (nested or parallel), and while it is
/// above zero the overlay stays hidden. The overlay's own thread does the hiding; <see cref="Suspend"/> posts a
/// sync there and waits until it has run (at most <see cref="ConfirmTimeout"/>), so the windows are gone before the
/// screen is copied. The end of the last capture posts another sync, which shows the overlay only if the AI still
/// has the desktop — an owner change during the capture is never overwritten. Without an attached overlay
/// (switched off, excluded from capture by affinity, not started) <see cref="Suspend"/> only counts.
/// </summary>
public sealed class CaptureSuspension
{
    public static readonly TimeSpan DefaultConfirmTimeout = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private int _active;
    private Func<Action, bool>? _post;
    private Action? _sync;

    public CaptureSuspension() : this(DefaultConfirmTimeout) { }

    internal CaptureSuspension(TimeSpan confirmTimeout) => ConfirmTimeout = confirmTimeout;

    /// <summary>How long a capture waits for the overlay thread to confirm that the windows are hidden. After it
    /// the capture goes ahead (the overlay may then be in the picture).</summary>
    public TimeSpan ConfirmTimeout { get; }

    /// <summary>Whether a capture is in flight: the overlay must not be shown.</summary>
    public bool IsSuspended
    {
        get { lock (_lock) return _active > 0; }
    }

    /// <summary>The overlay registers here (on its thread): <paramref name="post"/> runs work on that thread,
    /// <paramref name="sync"/> brings the windows in line with owner and <see cref="IsSuspended"/>.</summary>
    internal void Attach(Func<Action, bool> post, Action sync)
    {
        lock (_lock)
        {
            _post = post;
            _sync = sync;
        }
    }

    internal void Detach()
    {
        lock (_lock)
        {
            _post = null;
            _sync = null;
        }
    }

    /// <summary>Hides the overlay until the returned scope is disposed. Returns once the overlay thread has
    /// hidden the windows, or after <see cref="ConfirmTimeout"/>; the result says which.</summary>
    public Scope Suspend()
    {
        Func<Action, bool>? post;
        Action? sync;
        lock (_lock)
        {
            _active++;
            post = _post;
            sync = _sync;
        }

        var scope = new Scope(this);
        if (post is null || sync is null) return scope;

        // Posted after the counter went up: the sync sees IsSuspended and hides. Each capture waits for its own
        // sync, so a second capture in parallel also waits until the windows are gone.
        // Not disposed: after a timeout the posted action may still set it (it holds no kernel handle unless
        // WaitHandle is used).
        var hidden = new ManualResetEventSlim();
        var posted = post(() =>
        {
            try { sync(); }
            finally { hidden.Set(); }
        });
        scope.Confirmed = posted && hidden.Wait(ConfirmTimeout);
        return scope;
    }

    private void Resume()
    {
        Func<Action, bool>? post;
        Action? sync;
        lock (_lock)
        {
            if (_active == 0) return;
            if (--_active > 0) return;
            post = _post;
            sync = _sync;
        }
        // Not waited for: the overlay comes back on its own thread, and only if the owner is still the AI.
        if (post is not null && sync is not null) post(sync);
    }

    /// <summary>One capture in flight. Dispose once the screen has been copied.</summary>
    public sealed class Scope(CaptureSuspension owner) : IDisposable
    {
        private int _disposed;

        /// <summary>The overlay thread confirmed that the windows are hidden (false without an overlay or after
        /// the timeout).</summary>
        public bool Confirmed { get; internal set; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.Resume();
        }
    }
}
