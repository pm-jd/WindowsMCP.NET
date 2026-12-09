using WindowsMcpNet.Native;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

public class HookClassifierTests
{
    [Fact]
    public void OwnTag_IsRecognised() => Assert.True(HookClassifier.IsOwn(InputTag.Value));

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
}
