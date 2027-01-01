using System.Drawing;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using WindowsMcpNet.Models;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

/// <summary>Reading the whole desktop takes up to a minute, so it happens only for a caller that asked for labels —
/// never as a side effect of taking a picture.</summary>
public class UiTreeServiceTests
{
    private int _reads;
    private readonly UiTreeService _tree;
    private readonly ScreenCaptureService _screen = new(r => new Bitmap(r.Width, r.Height),
        _ => throw new InvalidOperationException("must not compose"));

    public UiTreeServiceTests() => _tree = new UiTreeService(() =>
    {
        _reads++;
        return [new UiElementNode { Name = "OK", ControlType = "Button", X = 10, Y = 20, Width = 40, Height = 10, IsInteractive = true }];
    }, NullLogger<UiTreeService>.Instance);

    [Fact]
    public void WithoutLabels_ThereIsNothingToDraw_AndTheDesktopIsNotRead()
    {
        Assert.Empty(_tree.GetAnnotationPoints());
        Assert.Equal(0, _reads);
    }

    [Fact]
    public void LabelsFromASnapshot_AreDrawnWithoutReadingAgain()
    {
        _tree.BuildAnnotatedTree();

        Assert.Equal([(30, 20, "1")], _tree.GetAnnotationPoints());
        Assert.Equal(1, _reads);
    }

    [Fact]
    public void ALabelSomeoneNames_IsStillLookedUpLive()
    {
        Assert.Equal((30, 25), _tree.ResolveLabel("1"));
        Assert.Equal(1, _reads);
    }

    [Fact]
    public async Task PerformsPicture_DoesNotReadTheDesktop()
    {
        var result = await PerformTools.Perform(ControlGuard.Off, _tree, null!, null!, null!,
            new ActionLook(_screen, new ScreenSettler(_screen), _tree.GetAnnotationPoints, _ => ""), null!,
            JsonElement.Parse("""[{"action":"wait","duration":0}]"""), settle_max_ms: 0, ct: TestContext.Current.CancellationToken);

        Assert.IsType<ImageContentBlock>(result[0]);
        Assert.Equal(0, _reads);
    }

    [Fact]
    public void Screenshot_DoesNotReadTheDesktop()
    {
        Assert.IsType<ImageContentBlock>(SnapshotTools.Screenshot(_tree, _screen)[0]);
        Assert.Equal(0, _reads);
    }
}
