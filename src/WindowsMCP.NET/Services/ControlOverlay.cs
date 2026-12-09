using System.Drawing;
using System.Windows.Forms;
using Microsoft.Extensions.Logging;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

/// <summary>Where one overlay window goes: a display's bounds; the bar only on the primary display.</summary>
public sealed record OverlayPlacement(Rectangle Bounds, bool WithBar);

public static class OverlayLayout
{
    public static IReadOnlyList<OverlayPlacement> For(IReadOnlyList<DisplayInfo> displays) =>
        displays.Select(d => new OverlayPlacement(d.Bounds, d.Primary)).ToList();
}

/// <summary>
/// Shows the overlay on every display while the AI controls the desktop and hides it otherwise. Lives on the
/// control thread (<see cref="ControlHost"/>): <see cref="ControlGuard.OwnerChanged"/> arrives on any thread and
/// is posted there; the owner is then read again from the guard, because events from two threads may arrive
/// out of order. A display change (monitor added, resolution changed) re-creates the windows for the new layout.
/// </summary>
internal sealed class ControlOverlay : IDisposable
{
    private readonly ControlGuard _guard;
    private readonly ControlHost _host;
    private readonly ILogger _logger;
    private readonly DisplayWatcher _watcher;
    private List<OverlayWindow> _windows = [];
    private bool _shown;

    /// <summary>Create on the control thread.</summary>
    public ControlOverlay(ControlGuard guard, ControlHost host, ILogger logger)
    {
        _guard = guard;
        _host = host;
        _logger = logger;
        _watcher = new DisplayWatcher(Rebuild);
        _guard.OwnerChanged += OnOwnerChanged;
    }

    private void OnOwnerChanged(ControlOwner _) => _host.Post(Sync);

    /// <summary>Shows or hides the windows to match the guard's current owner (control thread).</summary>
    private void Sync()
    {
        var show = _guard.Snapshot().Owner == ControlOwner.Ai;
        if (show == _shown) return;
        if (show && _windows.Count == 0) Create();
        foreach (var w in _windows)
        {
            if (show) w.Show(); else w.Hide();
        }
        _shown = show;
    }

    private void Create()
    {
        foreach (var p in OverlayLayout.For(Monitors.Enumerate()))
            _windows.Add(new OverlayWindow(p.Bounds, p.WithBar));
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
