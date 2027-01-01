using System.Diagnostics;
using System.Drawing;
using WindowsMcpNet.Config;

namespace WindowsMcpNet.Services;

/// <summary>An AI action refused because the person at the machine has the desktop. Thrown before anything is
/// sent; tools turn it into the usual <c>[ERROR] ControlException: …</c> text.</summary>
public sealed class ControlException(string message) : Exception(message);

/// <summary>What <c>ControlStatus</c> reports.</summary>
public sealed record ControlSnapshot(
    ControlOwner Owner,
    TimeSpan? SinceOwnerChange,
    TimeSpan? UserIdle,
    TimeSpan Wait,
    bool Enabled,
    bool Active,
    string? InactiveReason,
    int IdleTimeoutSeconds,
    int AutoReleaseSeconds);

/// <summary>
/// The gate every acting tool passes before it does anything (<see cref="Enter"/>), fed with the person's
/// input by the low-level hooks (<c>ControlHost</c>). Wraps the pure <see cref="ControlState"/> and
/// <see cref="TakeoverDetector"/> under one lock: tool calls arrive on several threads at once (stateless HTTP),
/// the hook callbacks on the hook thread. Inactive — every action allowed, as before this feature — when
/// switched off or while the hooks are not running (no interactive desktop).
/// </summary>
public sealed class ControlGuard
{
    private static readonly Stopwatch Monotonic = Stopwatch.StartNew();

    private readonly Lock _lock = new();
    private readonly Func<TimeSpan> _clock;
    private readonly ControlState _state;
    private readonly TakeoverDetector _detector = new();
    private ControlOwner _reported = ControlOwner.Free;
    private TimeSpan? _ownerSince;
    private bool _hooksRunning;
    private string? _inactiveReason = "the input hooks have not started yet";

    public ControlGuard(ControlConfig config) : this(config, () => Monotonic.Elapsed) { }

    internal ControlGuard(ControlConfig config, Func<TimeSpan> clock)
    {
        _clock = clock;
        Enabled = config.Enabled;
        IdleTimeoutSeconds = Math.Clamp(config.IdleTimeoutSeconds, 0, 600);
        AutoReleaseSeconds = Math.Clamp(config.AutoReleaseSeconds, 5, 3600);
        _state = new ControlState(TimeSpan.FromSeconds(IdleTimeoutSeconds), TimeSpan.FromSeconds(AutoReleaseSeconds));
        if (!Enabled) _inactiveReason = "switched off in the configuration";
    }

    /// <summary>A guard that never refuses (switched off) — for tests and direct calls.</summary>
    public static ControlGuard Off { get; } = new(new ControlConfig { Enabled = false });

    public bool Enabled { get; }
    public int IdleTimeoutSeconds { get; }
    public int AutoReleaseSeconds { get; }

    public bool Active
    {
        get { lock (_lock) return Enabled && _hooksRunning; }
    }

    /// <summary>Raised when the owner changes (acquire, takeover, release, auto-release), on the thread that
    /// caused it and outside the lock.</summary>
    public event Action<ControlOwner>? OwnerChanged;

    internal void SetHooksRunning(bool running, string? reason)
    {
        lock (_lock)
        {
            _hooksRunning = running;
            _inactiveReason = !Enabled ? "switched off in the configuration" : running ? null : reason;
        }
    }

    /// <summary>Call before an AI action does anything. Throws <see cref="ControlException"/> while the person has
    /// the desktop; otherwise the AI owns it from now on.</summary>
    public void Enter() => Enter(continuing: false);

    /// <param name="continuing">The AI has acted before in the same chain: refused also when the person took over
    /// since then and the idle timeout has passed.</param>
    internal void Enter(bool continuing)
    {
        ControlOwner? changed;
        lock (_lock)
        {
            if (!Enabled || !_hooksRunning) return;
            var now = _clock();
            if (continuing && _state.Owner(now) == ControlOwner.User && _state.LastTakeover is { } takeover && now - takeover >= _state.IdleTimeout)
                throw new ControlException(ControlText.TakenOverMeanwhile(now - takeover));
            var decision = _state.TryAcquire(now);
            if (!decision.Allowed) throw new ControlException(ControlText.Refusal(decision));
            // The AI may move the cursor now: its jump must not count as the person's movement.
            _detector.ResetAnchor();
            changed = Report(now);
        }
        Raise(changed);
    }

    internal void OnUserMouseMove(Point p)
    {
        ControlOwner? changed = null;
        lock (_lock)
        {
            var now = _clock();
            if (_detector.OnMouseMove(p, now))
            {
                _state.UserInput(now);
                changed = Report(now);
            }
        }
        Raise(changed);
    }

    /// <summary>The server moved the cursor (<c>SetCursorPos</c>): re-anchor there, so the jump - and the
    /// hook event it may cause - never counts as the person's movement.</summary>
    internal void OnServerCursorMoved(Point p)
    {
        lock (_lock) _detector.SetAnchor(p, _clock());
    }

    internal void OnUserButtonKeyOrWheel()
    {
        ControlOwner? changed = null;
        lock (_lock)
        {
            var now = _clock();
            if (_detector.OnButtonKeyOrWheel())
            {
                _state.UserInput(now);
                changed = Report(now);
            }
        }
        Raise(changed);
    }

    /// <summary>The AI hands control back.</summary>
    public void Release()
    {
        ControlOwner? changed;
        lock (_lock)
        {
            _state.Release();
            changed = Report(_clock());
        }
        Raise(changed);
    }

    /// <summary>Called once a second by the hook thread: notices that AI control released itself.</summary>
    internal void Tick()
    {
        ControlOwner? changed;
        lock (_lock) changed = Report(_clock());
        Raise(changed);
    }

    public ControlSnapshot Snapshot()
    {
        lock (_lock)
        {
            var now = _clock();
            var owner = _state.Owner(now);
            var idle = _state.LastTakeover is { } t ? now - t : (TimeSpan?)null;
            var wait = idle is { } i && i < _state.IdleTimeout ? _state.IdleTimeout - i : TimeSpan.Zero;
            return new ControlSnapshot(owner, _ownerSince is { } since ? now - since : null, idle, wait,
                Enabled, Enabled && _hooksRunning, _inactiveReason, IdleTimeoutSeconds, AutoReleaseSeconds);
        }
    }

    /// <summary>Records the current owner; returns it when it differs from the last one reported.</summary>
    private ControlOwner? Report(TimeSpan now)
    {
        var owner = _state.Owner(now);
        if (owner == _reported) return null;
        _reported = owner;
        _ownerSince = now;
        return owner;
    }

    private void Raise(ControlOwner? changed)
    {
        if (changed is { } owner) OwnerChanged?.Invoke(owner);
    }
}

/// <summary>
/// The gate for the steps of one <c>Perform</c> chain. Once a step has acted, a takeover ends the chain for good:
/// after a long wait the idle timeout may have passed again, but the rest was planned for a desktop the person has
/// changed since.
/// </summary>
public sealed class ControlTurn(ControlGuard guard)
{
    private bool _acted;

    /// <summary>As <see cref="ControlGuard.Enter"/>, for the next acting step.</summary>
    public void Enter()
    {
        guard.Enter(_acted);
        _acted = true;
    }
}
