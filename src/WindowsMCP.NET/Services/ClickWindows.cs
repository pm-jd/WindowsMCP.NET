using System.Drawing;
using WindowsMcpNet.Native;

namespace WindowsMcpNet.Services;

/// <summary>Production <see cref="IClickWindows"/>: plain Win32.</summary>
internal sealed class ClickWindows : IClickWindows
{
    private static readonly TimeSpan SwitchTime = TimeSpan.FromMilliseconds(200);

    /// <summary>While one window hands over to the next there is briefly no foreground window — exactly the moment
    /// that matters here, so that is waited out. In a disconnected session it stays 0.</summary>
    public nint Foreground()
    {
        var window = User32.GetForegroundWindow();
        for (var waited = TimeSpan.Zero; window == 0 && waited < SwitchTime; waited += TimeSpan.FromMilliseconds(20))
        {
            Thread.Sleep(20);
            window = User32.GetForegroundWindow();
        }
        return window;
    }

    public nint At(Point p) => WindowHit.TopLevelOf(WindowHit.WindowAt(p));

    public nint OwnerOf(nint window) => User32.GetWindow(window, User32.GW_OWNER);

    public string TitleOf(nint window)
    {
        var buffer = new char[256];
        return new string(buffer, 0, User32.GetWindowTextW(window, buffer, buffer.Length));
    }
}
