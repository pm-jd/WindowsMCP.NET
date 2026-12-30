using System.Drawing;

namespace WindowsMcpNet.Services;

/// <summary>What <see cref="ClickWindowGuard"/> reads from the desktop; handles are top-level windows, 0 = none.</summary>
public interface IClickWindows
{
    nint Foreground();
    nint At(Point p);
    nint OwnerOf(nint window);
    string TitleOf(nint window);
}

/// <summary>A click was not sent because another window came to the front since the previous one.</summary>
public sealed class WindowChangedException(string message) : Exception(message);

/// <summary>
/// Stops blind clicks within one Perform chain: coordinates come from a picture taken before the chain, so once a
/// click has opened a dialog, the next one would hit something the caller has never seen. The first click is free.
/// After a click these windows may be in front: the one that was, the one that was clicked (a click brings it to the
/// front) and its owner (a dialog that was closed, the window a menu belongs to). A window that comes to the front
/// only after the next click has been sent is not noticed.
/// </summary>
public sealed class ClickWindowGuard(IClickWindows windows)
{
    private nint[]? _expected;

    /// <summary>Call right before a click at <paramref name="p"/>; throws <see cref="WindowChangedException"/> when it
    /// must not be sent.</summary>
    public void BeforeClick(Point p)
    {
        var foreground = windows.Foreground();
        if (_expected is not null && foreground != 0 && !_expected.Contains(foreground))
            throw new WindowChangedException(
                $"another window came to the front since the last click: {Name(foreground)} — nothing was clicked. " +
                "Look at the current screen before going on (stop_on_window_change=false clicks anyway)");

        var clicked = windows.At(p);
        _expected = [foreground, clicked, windows.OwnerOf(clicked)];
    }

    private string Name(nint window) =>
        windows.TitleOf(window) is { Length: > 0 } title ? $"'{title}'" : "a window without a title";
}
