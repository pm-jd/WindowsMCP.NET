using System.Drawing;
using System.Globalization;

namespace WindowsMcpNet.Services;

/// <summary>Who has the desktop: nobody, the AI (it acted within the auto-release time) or the person at the
/// machine (their input was the last takeover).</summary>
public enum ControlOwner { Free, Ai, User }

/// <summary>Outcome of <see cref="ControlState.TryAcquire"/>: refused while the person's last takeover is less
/// than the idle timeout ago; <see cref="Wait"/> is how much longer.</summary>
public sealed record ControlDecision(bool Allowed, TimeSpan SinceTakeover, TimeSpan Wait);

/// <summary>
/// The pure rules of who controls the desktop. Times are points on a monotonic clock passed in by the caller
/// (never wall time), so the rules are testable without waiting. Not thread-safe: <c>ControlGuard</c> holds the
/// lock.
/// </summary>
public sealed class ControlState(TimeSpan idleTimeout, TimeSpan autoRelease)
{
    private ControlOwner _owner = ControlOwner.Free;

    public TimeSpan IdleTimeout { get; } = idleTimeout;
    public TimeSpan AutoRelease { get; } = autoRelease;

    /// <summary>When the person last took over, if ever.</summary>
    public TimeSpan? LastTakeover { get; private set; }

    /// <summary>When the AI last acted (an allowed <see cref="TryAcquire"/>), if ever.</summary>
    public TimeSpan? LastAiAction { get; private set; }

    /// <summary>The owner at <paramref name="now"/>; AI control without an action for the auto-release time ends
    /// here.</summary>
    public ControlOwner Owner(TimeSpan now)
    {
        if (_owner == ControlOwner.Ai && LastAiAction is { } last && now - last >= AutoRelease)
            _owner = ControlOwner.Free;
        return _owner;
    }

    /// <summary>Before an AI action: allowed unless the person took over less than the idle timeout ago. An
    /// allowed call makes the AI the owner and restarts its auto-release time; a refused one changes
    /// nothing.</summary>
    public ControlDecision TryAcquire(TimeSpan now)
    {
        if (LastTakeover is { } takeover && now - takeover < IdleTimeout)
        {
            var since = now - takeover;
            return new ControlDecision(false, since, IdleTimeout - since);
        }
        _owner = ControlOwner.Ai;
        LastAiAction = now;
        return new ControlDecision(true, LastTakeover is { } t ? now - t : TimeSpan.Zero, TimeSpan.Zero);
    }

    /// <summary>The person took over (a qualifying input event).</summary>
    public void UserInput(TimeSpan now)
    {
        LastTakeover = now;
        _owner = ControlOwner.User;
    }

    /// <summary>The AI hands control back.</summary>
    public void Release() => _owner = ControlOwner.Free;
}

/// <summary>
/// Decides which of the person's input events count as taking over: every button, key and wheel event; a mouse
/// movement only when the cursor gets farther than <see cref="Threshold"/> pixels from its anchor. The anchor is
/// the position of the first move after <see cref="ResetAnchor"/>, after a takeover or after
/// <see cref="Rest"/> without movement — so a nudge does not stop the AI, and the cursor jump of an AI action
/// (which resets the anchor) is never mistaken for the person's movement.
/// </summary>
public sealed class TakeoverDetector
{
    public const double Threshold = 10;
    public static readonly TimeSpan Rest = TimeSpan.FromSeconds(1);

    private Point? _anchor;
    private TimeSpan _lastMove;

    public bool OnMouseMove(Point p, TimeSpan now)
    {
        if (_anchor is not { } anchor || now - _lastMove >= Rest)
        {
            _anchor = p;
            _lastMove = now;
            return false;
        }
        _lastMove = now;
        var dx = p.X - anchor.X;
        var dy = p.Y - anchor.Y;
        if (Math.Sqrt((double)dx * dx + (double)dy * dy) <= Threshold) return false;
        _anchor = p;
        return true;
    }

    public bool OnButtonKeyOrWheel() => true;

    public void ResetAnchor() => _anchor = null;

    /// <summary>The server put the cursor at <paramref name="p"/>: movement is measured from there.</summary>
    public void SetAnchor(Point p, TimeSpan now)
    {
        _anchor = p;
        _lastMove = now;
    }
}

public static class ControlText
{
    /// <summary>Why an AI action was refused — the message of <c>ControlException</c>.</summary>
    public static string Refusal(ControlDecision d) => string.Create(CultureInfo.InvariantCulture,
        $"the user took over the desktop {(long)Math.Floor(d.SinceTakeover.TotalSeconds)} s ago — AI may act again after {(long)Math.Ceiling(d.Wait.TotalSeconds)} s without user input (see ControlStatus)");

    /// <summary>Why the next step of a chain was refused although the idle timeout has passed.</summary>
    public static string TakenOverMeanwhile(TimeSpan since) => string.Create(CultureInfo.InvariantCulture,
        $"the user took over the desktop {(long)Math.Floor(since.TotalSeconds)} s ago, while this chain was running — look at the current screen before going on");
}
