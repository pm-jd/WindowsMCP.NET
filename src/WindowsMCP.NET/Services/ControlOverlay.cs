using System.Drawing;
using System.Windows.Forms;
using Microsoft.Extensions.Logging;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

/// <summary>Where one overlay window goes: a display's bounds; the bar only on the primary display.</summary>
public sealed record OverlayPlacement(Rectangle Bounds, bool WithBar);

public static class OverlaySupport
{
    /// <summary>Excluding the overlay from capture needs Windows 10 2004 (build 19041): before it,
    /// <c>WDA_EXCLUDEFROMCAPTURE</c> acts as <c>WDA_MONITOR</c> and the overlay would black out every screenshot
    /// instead of staying out of it. Without the exclusion (the default: hidden for each capture instead) any build
    /// will do.</summary>
    public static bool IsSupported(int build, bool excludeFromCapture) => !excludeFromCapture || build >= 19041;
}

public static class OverlayLayout
{
    public static IReadOnlyList<OverlayPlacement> For(IReadOnlyList<DisplayInfo> displays) =>
        displays.Select(d => new OverlayPlacement(d.Bounds, d.Primary)).ToList();
}

/// <summary>The overlay windows of all displays, as <see cref="OverlayController"/> sees them (a test seam:
/// the real ones are <see cref="OverlayWindow"/>s).</summary>
internal interface IOverlaySurface
{
    bool Exists { get; }

    /// <summary>Creates one window per display. False when the windows were to be excluded from capture and that
    /// could not be set on every one of them.</summary>
    bool Create();

    void SetVisible(bool visible);

    void Destroy();
}

/// <summary>
/// When the overlay is shown, without windows (pure, unit-tested): only while the AI has the desktop and no
/// capture of the server's own is in flight (<see cref="CaptureSuspension"/>). The owner is read from the guard on
/// every sync, never taken from an event, because events from two threads may arrive out of order; so the sync at
/// the end of a capture shows the overlay again only if the AI still has the desktop. Runs on the overlay thread.
/// </summary>
internal sealed class OverlayController(Func<ControlOwner> owner, CaptureSuspension suspension, IOverlaySurface surface, ILogger logger)
{
    public bool Shown { get; private set; }

    /// <summary>The windows could not be excluded from capture (only in that mode): off for the rest of the run.</summary>
    public bool Unavailable { get; private set; }

    /// <summary>Shows or hides the windows to match owner and captures. True when this call hid shown windows.</summary>
    public bool Sync()
    {
        var show = !Unavailable && owner() == ControlOwner.Ai && !suspension.IsSuspended;
        if (show == Shown) return false;
        if (show && !surface.Exists && !Create()) return false;
        surface.SetVisible(show);
        Shown = show;
        return !show;
    }

    /// <summary>The display layout changed: new windows for it.</summary>
    public void Rebuild()
    {
        surface.Destroy();
        Shown = false;
        Sync();
    }

    /// <summary>A window that should be excluded from capture but is not would show up in (or, before Windows 10
    /// 2004, black out) the server's own screenshots: then the overlay stays off for the rest of the run.</summary>
    private bool Create()
    {
        if (surface.Create()) return true;
        logger.LogWarning("Control overlay cannot be excluded from screen capture; running without it");
        surface.Destroy();
        Unavailable = true;
        return false;
    }
}

/// <summary>
/// Shows the overlay on every display while the AI controls the desktop and hides it otherwise. Lives on its own
/// thread (the overlay thread of <see cref="ControlHost"/>, never the hook thread):
/// <see cref="ControlGuard.OwnerChanged"/> arrives on any thread and is posted there (<see cref="OverlayController"/>
/// decides). A display change (monitor added, resolution changed) re-creates the windows for the new layout.
/// By default the windows are visible to every capture, remote-support tools included, and hidden for each of the
/// server's own captures (<see cref="CaptureSuspension"/>); with <c>overlayExcludeFromCapture</c> they carry
/// <c>WDA_EXCLUDEFROMCAPTURE</c> instead and are never hidden for a capture.
/// </summary>
internal sealed class ControlOverlay : IDisposable
{
    private readonly ControlGuard _guard;
    private readonly CaptureSuspension _suspension;
    private readonly Func<Action, bool> _post;
    private readonly ILogger _logger;
    private readonly OverlayController _controller;
    private readonly WindowSurface _surface;
    private readonly DisplayWatcher _watcher;

    /// <summary>Create on the overlay thread; <paramref name="post"/> runs work on it.</summary>
    public ControlOverlay(ControlGuard guard, CaptureSuspension suspension, bool excludeFromCapture,
        Func<Action, bool> post, ILogger logger)
    {
        _guard = guard;
        _suspension = suspension;
        _post = post;
        _logger = logger;
        _surface = new WindowSurface(excludeFromCapture);
        _controller = new OverlayController(() => guard.Snapshot().Owner, suspension, _surface, logger);
        _watcher = new DisplayWatcher(Rebuild);
        _guard.OwnerChanged += OnOwnerChanged;
        if (!excludeFromCapture) suspension.Attach(post, SyncForCapture);
    }

    private void OnOwnerChanged(ControlOwner _) => _post(() => _controller.Sync());

    /// <summary>Posted by a capture (and at its end). After hiding, <c>DwmFlush</c> waits until the compositor has
    /// produced a frame without the windows, so the screen copy that follows does not contain them.</summary>
    private void SyncForCapture()
    {
        // A failed flush (composition off) only means the copy may follow before the next frame.
        if (_controller.Sync()) _ = Dwmapi.DwmFlush();
    }

    private void Rebuild()
    {
        _logger.LogInformation("Display layout changed: re-creating the control overlay");
        _controller.Rebuild();
    }

    public void Dispose()
    {
        _suspension.Detach();
        _guard.OwnerChanged -= OnOwnerChanged;
        _watcher.DestroyHandle();
        _surface.Destroy();
    }

    private sealed class WindowSurface(bool excludeFromCapture) : IOverlaySurface
    {
        private List<OverlayWindow> _windows = [];

        public bool Exists => _windows.Count > 0;

        public bool Create()
        {
            foreach (var p in OverlayLayout.For(Monitors.Enumerate()))
                _windows.Add(new OverlayWindow(p.Bounds, p.WithBar, excludeFromCapture));
            return !excludeFromCapture || _windows.All(w => w.ExcludedFromCapture);
        }

        public void SetVisible(bool visible)
        {
            foreach (var w in _windows)
            {
                if (visible) w.Show(); else w.Hide();
            }
        }

        public void Destroy()
        {
            foreach (var w in _windows) w.Dispose();
            _windows = [];
        }
    }

    /// <summary>A hidden top-level window: only top-level windows receive the <c>WM_DISPLAYCHANGE</c>
    /// broadcast (a message-only window does not).</summary>
    private sealed class DisplayWatcher : NativeWindow
    {
        private const int WM_DISPLAYCHANGE = 0x007E;
        private readonly Action _changed;

        public DisplayWatcher(Action changed)
        {
            _changed = changed;
            CreateHandle(new CreateParams { Caption = "", Style = 0, ExStyle = 0x80 /* WS_EX_TOOLWINDOW */ });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DISPLAYCHANGE) _changed();
            base.WndProc(ref m);
        }
    }
}
