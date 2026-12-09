using System.Drawing;
using System.Windows.Forms;
using Microsoft.Extensions.Logging;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

/// <summary>Where one overlay window goes: a display's bounds; the bar only on the primary display.</summary>
public sealed record OverlayPlacement(Rectangle Bounds, bool WithBar);

public static class OverlaySupport
{
    /// <summary>The overlay needs Windows 10 2004 (build 19041): before it, <c>WDA_EXCLUDEFROMCAPTURE</c> acts
    /// as <c>WDA_MONITOR</c> and the overlay would black out every screenshot instead of staying out of it.</summary>
    public static bool IsSupported(int build) => build >= 19041;
}

public static class OverlayLayout
{
    public static IReadOnlyList<OverlayPlacement> For(IReadOnlyList<DisplayInfo> displays) =>
        displays.Select(d => new OverlayPlacement(d.Bounds, d.Primary)).ToList();
}

/// <summary>
/// Shows the overlay on every display while the AI controls the desktop and hides it otherwise. Lives on its own
/// thread (the overlay thread of <see cref="ControlHost"/>, never the hook thread):
/// <see cref="ControlGuard.OwnerChanged"/> arrives on any thread and is posted there; the owner is then read again from the guard, because events from two threads may arrive
/// out of order. A display change (monitor added, resolution changed) re-creates the windows for the new layout.
/// </summary>
internal sealed class ControlOverlay : IDisposable
{
    private readonly ControlGuard _guard;
    private readonly Func<Action, bool> _post;
    private readonly ILogger _logger;
    private readonly DisplayWatcher _watcher;
    private List<OverlayWindow> _windows = [];
    private bool _shown;
    private bool _unavailable;

    /// <summary>Create on the overlay thread; <paramref name="post"/> runs work on it.</summary>
    public ControlOverlay(ControlGuard guard, Func<Action, bool> post, ILogger logger)
    {
        _guard = guard;
        _post = post;
        _logger = logger;
        _watcher = new DisplayWatcher(Rebuild);
        _guard.OwnerChanged += OnOwnerChanged;
    }

    private void OnOwnerChanged(ControlOwner _) => _post(Sync);

    /// <summary>Shows or hides the windows to match the guard's current owner (control thread).</summary>
    private void Sync()
    {
        var show = !_unavailable && _guard.Snapshot().Owner == ControlOwner.Ai;
        if (show == _shown) return;
        if (show && _windows.Count == 0 && !Create()) return;
        foreach (var w in _windows)
        {
            if (show) w.Show(); else w.Hide();
        }
        _shown = show;
    }

    /// <summary>Creates one window per display. A window that could not be excluded from capture would show up
    /// in (or black out) the server's own screenshots: then the overlay stays off for the rest of the run.</summary>
    private bool Create()
    {
        foreach (var p in OverlayLayout.For(Monitors.Enumerate()))
            _windows.Add(new OverlayWindow(p.Bounds, p.WithBar));
        if (_windows.All(w => w.ExcludedFromCapture)) return true;

        _logger.LogWarning("Control overlay cannot be excluded from screen capture; running without it");
        DisposeWindows();
        _unavailable = true;
        return false;
    }

    private void Rebuild()
    {
        _logger.LogInformation("Display layout changed: re-creating the control overlay");
        DisposeWindows();
        _shown = false;
        Sync();
    }

    private void DisposeWindows()
    {
        foreach (var w in _windows) w.Dispose();
        _windows = [];
    }

    public void Dispose()
    {
        _guard.OwnerChanged -= OnOwnerChanged;
        _watcher.DestroyHandle();
        DisposeWindows();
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
