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
}
