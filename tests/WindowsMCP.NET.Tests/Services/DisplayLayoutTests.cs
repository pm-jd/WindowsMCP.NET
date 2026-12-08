using System.Drawing;
using System.Text.Json;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

public class DisplayLayoutTests
{
    // Secondary monitor left of the primary, as EnumDisplayMonitors may list it first.
    private static readonly DisplayInfo Left = new(0, @"\\.\DISPLAY2", new Rectangle(-1920, 0, 1920, 1080),
        new Rectangle(-1920, 0, 1920, 1040), false, 96);
    private static readonly DisplayInfo Main = new(1, @"\\.\DISPLAY1", new Rectangle(0, 0, 2560, 1440),
        new Rectangle(0, 0, 2560, 1400), true, 144);
    private static readonly DisplayInfo[] Two = [Left, Main];
    private static readonly Rectangle Virtual = Rectangle.FromLTRB(-1920, 0, 2560, 1440);

    [Fact]
    public void NoDisplayNoRegion_IsThePrimary_WhereverItIsListed()
    {
        Assert.Equal(Main.Bounds, DisplayLayout.ResolveCaptureArea(Two, Virtual, null, null));
    }

    [Fact]
    public void Display_IsThatMonitor()
    {
        Assert.Equal(Left.Bounds, DisplayLayout.ResolveCaptureArea(Two, Virtual, 0, null));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-1)]
    public void UnknownDisplay_IsAnError_NotThePrimary(int index)
    {
        var ex = Assert.Throws<ArgumentException>(() => DisplayLayout.ResolveCaptureArea(Two, Virtual, index, null));
        Assert.Contains("2 displays (0-1", ex.Message);
    }

    [Fact]
    public void Region_WinsOverDisplay_AndMayCrossMonitors()
    {
        var area = DisplayLayout.ResolveCaptureArea(Two, Virtual, 0, [-100, 10, 300, 210]);

        Assert.Equal(Rectangle.FromLTRB(-100, 10, 300, 210), area);
    }

    [Fact]
    public void Region_CoveringTheWholeVirtualScreen_IsAllowed()
    {
        Assert.Equal(Virtual, DisplayLayout.ResolveCaptureArea(Two, Virtual, null, [-1920, 0, 2560, 1440]));
    }

    [Theory]
    [InlineData(new[] { 0, 0, 100 }, "4 numbers")]
    [InlineData(new[] { 100, 0, 100, 50 }, "is empty")]
    [InlineData(new[] { 0, 50, 100, 10 }, "is empty")]
    [InlineData(new[] { 2500, 0, 2600, 100 }, "outside the screen [-1920, 0, 2560, 1440]")]
    [InlineData(new[] { -2000, 0, 0, 100 }, "outside the screen")]
    public void BadRegion_IsAnError_NothingElseIsCaptured(int[] region, string message)
    {
        var ex = Assert.Throws<ArgumentException>(() => DisplayLayout.ResolveCaptureArea(Two, Virtual, null, region));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void NoMonitorsReported_FallsBackToTheVirtualScreen()
    {
        Assert.Equal(Virtual, DisplayLayout.ResolveCaptureArea([], Virtual, null, null));
        Assert.Throws<InvalidOperationException>(() => DisplayLayout.ResolveCaptureArea([], Rectangle.Empty, null, null));
    }

    [Fact]
    public void OriginNote_OnlyWhenTheImageDoesNotStartAtScreenZero()
    {
        Assert.Null(DisplayLayout.OriginNote(Main.Bounds));
        Assert.Equal("Image shows the screen area [-1920, 0, 0, 1080] (1920x1080); image pixel (x, y) is screen (-1920 + x, 0 + y).",
            DisplayLayout.OriginNote(Left.Bounds));
    }

    [Fact]
    public void ToImage_MovesLabelsIntoTheAreaAndDropsTheRest()
    {
        var points = new[] { (110, 220, "1"), (5, 5, "2"), (300, 400, "3") };

        var moved = DisplayLayout.ToImage(points, Rectangle.FromLTRB(100, 200, 300, 400));

        Assert.Equal([(10, 20, "1")], moved); // (300, 400) is the exclusive corner: outside
    }

    [Fact]
    public void Describe_OneLinePerDisplay()
    {
        var text = DisplayLayout.Describe(Two, Virtual);

        Assert.StartsWith("2 displays; virtual screen [-1920, 0, 2560, 1440]", text);
        Assert.Contains(@"#1 \\.\DISPLAY1 primary: 2560x1440 at [0, 0, 2560, 1440], work area [0, 0, 2560, 1400], 144 dpi (150 %), landscape", text);
        Assert.Contains(@"#0 \\.\DISPLAY2: 1920x1080", text);
    }

    [Fact]
    public void Orientation_And_Scale()
    {
        var portrait = Left with { Bounds = new Rectangle(0, 0, 1080, 1920), Dpi = 120 };

        Assert.Equal("portrait", portrait.Orientation);
        Assert.Equal(125, portrait.ScalePercent);
    }

    [Fact]
    public void JsonEnvelope_HasTheDocumentedShape()
    {
        var json = JsonSerializer.SerializeToElement(DisplayTools.Envelope(Two, Virtual));

        Assert.Equal(-1920, json.GetProperty("virtual_screen").GetProperty("left").GetInt32());
        var main = json.GetProperty("displays")[1];
        Assert.True(main.GetProperty("primary").GetBoolean());
        Assert.Equal(2560, main.GetProperty("width").GetInt32());
        Assert.Equal(1400, main.GetProperty("work_area").GetProperty("bottom").GetInt32());
        Assert.Equal(150, main.GetProperty("scale_percent").GetInt32());
    }

    [Fact]
    public void DisplayInventory_OnThisMachine_ListsAPrimary()
    {
        var result = DisplayTools.DisplayInventory();

        Assert.NotEqual(true, result.IsError);
        Assert.Contains("primary", ((ModelContextProtocol.Protocol.TextContentBlock)result.Content[0]).Text);
    }
}
