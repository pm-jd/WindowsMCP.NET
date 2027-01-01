using WindowsMcpNet.Native;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

public class HookClassifierTests
{
    [Fact]
    public void OwnTag_IsRecognised() => Assert.True(HookClassifier.IsOwn(InputTag.Value));

    /// <summary>While Windows serves a UI Automation call it presses the reserved key 0xB9 (measured on Windows 11:
    /// selecting a tab of a Win32 dialog, tagged "MSAA"; setting a value or the focus, no tag): nobody touched the
    /// keyboard.</summary>
    [Theory]
    [InlineData(0xB9u, 0x10u, true)]  // injected
    [InlineData(0xB9u, 0x12u, true)]  // injected from a lower integrity level
    [InlineData(0xB9u, 0x00u, false)] // from a real keyboard
    [InlineData(0x41u, 0x10u, false)] // another injected key, e.g. remote support
    public void KeyPressedByWindowsForAnAccessibilityCall(uint vk, uint flags, bool expected) =>
        Assert.Equal(expected, HookClassifier.IsAccessibilityKey(vk, flags));

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(0xFF515700u)] // the "pen/touch" signature other software uses
    public void ForeignExtraInfo_IsNotOwn(uint extra) => Assert.False(HookClassifier.IsOwn(extra));

    [Theory]
    [InlineData(0x0200, HookEvent.Move)]          // WM_MOUSEMOVE
    [InlineData(0x0201, HookEvent.ButtonOrWheel)] // WM_LBUTTONDOWN
    [InlineData(0x0204, HookEvent.ButtonOrWheel)] // WM_RBUTTONDOWN
    [InlineData(0x0207, HookEvent.ButtonOrWheel)] // WM_MBUTTONDOWN
    [InlineData(0x020B, HookEvent.ButtonOrWheel)] // WM_XBUTTONDOWN
    [InlineData(0x020A, HookEvent.ButtonOrWheel)] // WM_MOUSEWHEEL
    [InlineData(0x020E, HookEvent.ButtonOrWheel)] // WM_MOUSEHWHEEL
    [InlineData(0x0202, HookEvent.Ignore)]        // WM_LBUTTONUP
    [InlineData(0x0205, HookEvent.Ignore)]        // WM_RBUTTONUP
    [InlineData(0x020C, HookEvent.Ignore)]        // WM_XBUTTONUP
    public void MouseMessages(int message, HookEvent expected) => Assert.Equal(expected, HookClassifier.ClassifyMouse(message));

    [Theory]
    [InlineData(0x0100, HookEvent.ButtonOrWheel)] // WM_KEYDOWN
    [InlineData(0x0104, HookEvent.ButtonOrWheel)] // WM_SYSKEYDOWN
    [InlineData(0x0101, HookEvent.Ignore)]        // WM_KEYUP
    [InlineData(0x0105, HookEvent.Ignore)]        // WM_SYSKEYUP
    public void KeyboardMessages(int message, HookEvent expected) => Assert.Equal(expected, HookClassifier.ClassifyKeyboard(message));

    [Fact]
    public void ServerCursorEcho_IsOwnMove_EvenWhenItArrivesAfterTheNextJump()
    {
        ServerCursor.Expect(new System.Drawing.Point(260, 270));
        ServerCursor.Expect(new System.Drawing.Point(540, 330)); // the next jump before the hook saw the first echo
        Assert.True(HookClassifier.IsOwnMove(0, new System.Drawing.Point(260, 270)));
        Assert.True(HookClassifier.IsOwnMove(0, new System.Drawing.Point(540, 330)));
        Assert.False(HookClassifier.IsOwnMove(0, new System.Drawing.Point(541, 330)));
        Assert.True(HookClassifier.IsOwnMove(InputTag.Value, new System.Drawing.Point(1, 1)));
    }

    [Fact]
    public void ServerCursor_ForgetsOldPoints()
    {
        ServerCursor.Expect(new System.Drawing.Point(-7, -7));
        for (var i = 0; i < ServerCursor.Remembered; i++) ServerCursor.Expect(new System.Drawing.Point(i, 3));
        Assert.False(ServerCursor.WasSetTo(new System.Drawing.Point(-7, -7)));
        Assert.True(ServerCursor.WasSetTo(new System.Drawing.Point(0, 3)));
    }

    [Theory]
    [InlineData(10_000u, 10_000u, false)]  // the hook saw the last input
    [InlineData(11_999u, 10_000u, false)]  // within 2 s
    [InlineData(12_001u, 10_000u, true)]   // the system had input the hook did not see
    [InlineData(9_000u, 10_000u, false)]   // last input before the last hook event
    [InlineData(500u, 4_294_966_000u, false)] // tick counter wrapped: 1796 ms later
    [InlineData(5_000u, 4_294_966_000u, true)] // wrapped: 6296 ms later
    public void Watchdog_NoticesADeadHook(uint lastSystemInput, uint lastHookEvent, bool stale)
        => Assert.Equal(stale, HookWatchdog.IsStale(lastSystemInput, lastHookEvent));

    [Theory]
    [InlineData(true, false, 5000, true)]
    [InlineData(true, false, 4999, false)]
    [InlineData(true, true, 99999, false)]
    [InlineData(false, false, 99999, false)]
    public void HooksAreRetried_WhileEnabledAndNotRunning(bool enabled, bool running, long msSinceLastAttempt, bool retry)
        => Assert.Equal(retry, HookWatchdog.ShouldRetryInstall(enabled, running, msSinceLastAttempt));
}
