using System.Drawing;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

public class ControlOverlayTests
{
    [Fact]
    public void OverlayLayout_FollowsTheDisplays()
    {
        var left = new DisplayInfo(0, @"\\.\DISPLAY2", new Rectangle(-1920, 0, 1920, 1080), new Rectangle(-1920, 0, 1920, 1040), false, 96);
        var main = new DisplayInfo(1, @"\\.\DISPLAY1", new Rectangle(0, 0, 2560, 1440), new Rectangle(0, 0, 2560, 1400), true, 144);

        var placements = OverlayLayout.For([left, main]);

        Assert.Equal([new OverlayPlacement(left.Bounds, WithBar: false), new OverlayPlacement(main.Bounds, WithBar: true)], placements);
    }

    [Fact]
    public void OverlayLayout_NoDisplays_IsEmpty() => Assert.Empty(OverlayLayout.For([]));

    [Theory]
    [InlineData(17763, false)] // Windows Server 2019 / 10 1809: WDA_EXCLUDEFROMCAPTURE acts as WDA_MONITOR (black captures)
    [InlineData(19041, true)]  // Windows 10 2004
    [InlineData(22631, true)]
    public void OverlayExcludedFromCapture_NeedsWindows10_2004(int build, bool supported) =>
        Assert.Equal(supported, OverlaySupport.IsSupported(build, excludeFromCapture: true));

    [Theory]
    [InlineData(17763)]
    [InlineData(19041)]
    public void OverlayHiddenPerCapture_RunsOnAnyBuild(int build) =>
        Assert.True(OverlaySupport.IsSupported(build, excludeFromCapture: false));

    [Fact]
    public void UiTree_SkipsTheServersOwnWindows()
    {
        Assert.True(UiAutomationService.IsServerProcess(Environment.ProcessId));
        Assert.False(UiAutomationService.IsServerProcess(4));
    }
}
