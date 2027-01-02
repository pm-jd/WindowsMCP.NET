using WindowsMcpNet.Models;

namespace WindowsMcpNet.Services;

/// <summary>
/// Which windows of an observation are application windows and which one is the main window of its
/// process. Decided by what Win32 says about a window, not by its place in the z-order alone: an
/// application can have minimized windows and floating panes without an owner below its main window.
/// <para>An application window is not minimized and stands on its own: no other listed window owns it
/// (dialogs, most floating panes) and it is no popup by style (menus, drop-down lists). The bottom-most
/// window that is not minimized always is one — popups lie above the window they belong to, so at the
/// bottom it is a borderless main window.</para>
/// </summary>
internal sealed class WindowRoles
{
    private readonly bool[] _hitTested;
    private readonly Dictionary<int, int> _mainByPid = [];

    /// <param name="windows">Topmost first, as <c>EnumWindows</c> returns them.</param>
    public WindowRoles(IReadOnlyList<ObservedWindow> windows)
    {
        _hitTested = new bool[windows.Count];
        var handles = windows.Select(w => w.Handle).ToHashSet();

        foreach (var process in Enumerable.Range(0, windows.Count).GroupBy(i => windows[i].Pid))
        {
            var bottomUp = process.Reverse().ToList();
            var shown = bottomUp.Where(i => !windows[i].Minimized).ToList();
            var application = shown
                .Where(i => i == shown[0] || (!windows[i].Popup && !handles.Contains(windows[i].Owner)))
                .ToList();

            // MaxBy returns the first of several equally large windows: the bottom-most.
            _mainByPid[process.Key] = application.Count > 0 ? application.MaxBy(i => Area(windows[i])) : bottomUp[0];

            foreach (var i in bottomUp)
                _hitTested[i] = application.Contains(i);
        }

        static long Area(ObservedWindow w) => (long)w.Rect.Width * w.Rect.Height;
    }

    /// <summary>The bottom-most window that is not minimized (the last one when all are): elements without a
    /// window title belong to it. <see cref="ObservationBuilder"/> and <see cref="ObservationFormatter"/>
    /// must agree on it.</summary>
    public static int BottomMostShown(IReadOnlyList<ObservedWindow> windows)
    {
        for (var i = windows.Count - 1; i >= 0; i--)
        {
            if (!windows[i].Minimized)
                return i;
        }

        return windows.Count - 1;
    }

    /// <summary>Whether the visibility of the window's elements is checked: every application window,
    /// because several can lie over each other. Dialogs, menus and owned panes lie above their window and
    /// are trusted as visible; UIA's hit-test is unreliable in them. Of a minimized window nothing is
    /// visible, <see cref="ObservationBuilder"/> lists none of its elements.</summary>
    public bool IsHitTested(int window) => _hitTested[window];

    /// <summary>Whether it is the main window of its process: the largest application window, the
    /// bottom-most of equally large ones. Exactly one per process; the elements of all others are
    /// transient (<see cref="ObservedElement.Transient"/>).</summary>
    public bool IsMain(int window) => _mainByPid.ContainsValue(window);
}
