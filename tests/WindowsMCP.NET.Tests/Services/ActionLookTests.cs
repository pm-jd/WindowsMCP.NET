using System.Drawing;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

/// <summary>An acting tool returns the state after its action, so no separate Wait, Screenshot or Observe is needed.</summary>
public class ActionLookTests
{
    /// <summary>For tests that must not look at the desktop at all.</summary>
    internal static ActionLook NoLook { get; } = Create(
        new ScreenCaptureService(_ => throw new InvalidOperationException("must not capture"),
            _ => throw new InvalidOperationException("must not compose")),
        _ => throw new InvalidOperationException("must not observe"));

    private readonly List<string> _log = [];
    private bool _clicked;
    private int _changedPixels = 1;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ActionLook Create(ScreenCaptureService screen, Func<CancellationToken, string> readState) =>
        new(screen, new ScreenSettler(screen, () => new Rectangle(0, 0, 40, 30)), () => [], readState);

    private ActionLook Looker(Func<CancellationToken, string>? readState = null) => Create(
        new ScreenCaptureService(r =>
        {
            var bitmap = new Bitmap(r.Width, r.Height);
            for (var x = 0; _clicked && x < _changedPixels; x++) bitmap.SetPixel(x, 0, Color.Red);
            _log.Add("capture");
            return bitmap;
        }, _ => throw new InvalidOperationException("must not compose")),
        readState ?? (_ => { _log.Add("observe"); return "- e1 Button \"OK\""; }));

    private string Click()
    {
        _log.Add("click");
        _clicked = true;
        return "Clicked left at (1,2)";
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));

    private static bool HasImage(CallToolResult result) => result.Content.OfType<ImageContentBlock>().Any();

    [Fact]
    public async Task None_IsTheTextAsBefore_AndNothingIsLookedAt()
    {
        var result = await NoLook.Around(Look.None, Click, Ct);

        Assert.Equal("Clicked left at (1,2)", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public async Task Image_ReturnsThePictureAfterTheAction()
    {
        var result = await Looker().Around(Look.Image, Click, Ct);

        Assert.True(HasImage(result));
        Assert.Contains("Clicked left at (1,2)", Text(result));
        Assert.DoesNotContain("e1", Text(result));
    }

    /// <summary>The screen up to the right and lower edge of the foreground windows: half the tokens of a full
    /// screen, and a coordinate read off the picture is still the screen coordinate.</summary>
    [Fact]
    public async Task Image_EndsWithTheForegroundWindows_AndSaysSo()
    {
        var result = await Looker().Around(Look.Image, Click, Ct);

        var image = Assert.Single(result.Content.OfType<ImageContentBlock>());
        Assert.Equal("image/jpeg", image.MimeType);
        using var picture = new Bitmap(new MemoryStream(image.DecodedData.ToArray()));
        Assert.Equal(new Size(40, 30), picture.Size);
        Assert.Contains("top left part of the screen, 40x30 of", Text(result));
    }

    [Fact]
    public async Task State_IsReadAfterTheScreenCameToRest_WithoutAPicture()
    {
        var result = await Looker().Around(Look.State, Click, Ct);

        Assert.False(HasImage(result));
        Assert.Contains("e1 Button", Text(result));
        Assert.Equal(["click", "capture", "capture", "observe"], _log);
    }

    [Fact]
    public async Task Both_ReturnsPictureAndState()
    {
        var result = await Looker().Around(Look.Both, Click, Ct);

        Assert.True(HasImage(result));
        Assert.Contains("e1 Button", Text(result));
    }

    [Fact]
    public async Task AnUnchangedScreen_IsSaidInsteadOfSendingThePictureAgain()
    {
        _changedPixels = 0;

        var result = await Looker().Around(Look.Both, Click, Ct);

        Assert.False(HasImage(result));
        Assert.Contains("screen unchanged", Text(result));
        Assert.Contains("e1 Button", Text(result));
    }

    [Fact]
    public async Task ASmallChange_IsStillAPicture() // a check mark is about 13x13 pixels
    {
        _changedPixels = 1;

        Assert.True(HasImage(await Looker().Around(Look.Image, Click, Ct)));
    }

    [Fact]
    public async Task WhenThePersonHasTheDesktop_ThereIsNothingToLookAt()
    {
        var result = await Looker().Around(Look.Both, () => "[ERROR] ControlException: the user took over the desktop 1 s ago", Ct);

        Assert.StartsWith("[ERROR] ControlException", Text(result));
        Assert.False(HasImage(result));
        Assert.DoesNotContain("observe", _log);
    }

    [Fact]
    public async Task AnUnreadableState_DoesNotTurnTheActionIntoAnError()
    {
        var result = await Looker(_ => throw new InvalidOperationException("no foreground application window"))
            .Around(Look.State, Click, Ct);

        Assert.Contains("Clicked left at (1,2)", Text(result));
        Assert.Contains("state not available: InvalidOperationException: no foreground application window", Text(result));
        Assert.True(WindowsMcpNet.Server.ErrorFlagFilter.Apply(result).IsError is null or false);
    }

    [Fact]
    public async Task AFailedAction_IsStillFlagged_WithThePicture()
    {
        var result = await Looker().Around(Look.Image, () => { Click(); return "[ERROR] ArgumentException: x"; }, Ct);

        Assert.True(HasImage(result));
        Assert.True(WindowsMcpNet.Server.ErrorFlagFilter.Apply(result).IsError);
    }

    [Theory]
    [InlineData(null, true, true, false)]
    [InlineData(null, false, false, false)]
    [InlineData(Look.State, true, false, true)] // look replaces snapshot_after
    [InlineData(Look.Image, false, true, false)]
    [InlineData(Look.None, true, false, false)]
    public async Task Perform_LookReplacesSnapshotAfter(Look? look, bool snapshotAfter, bool image, bool state)
    {
        var content = await PerformTools.Perform(ControlGuard.Off, null!, null!, null!, null!, Looker(), null!,
            JsonElement.Parse("""[{"action":"wait","duration":0}]"""), snapshot_after: snapshotAfter, look: look, ct: Ct);

        Assert.Equal(image, content.OfType<ImageContentBlock>().Any());
        Assert.Equal(state, content.OfType<TextContentBlock>().Any(t => t.Text.Contains("e1 Button")));
        Assert.Contains(content.OfType<TextContentBlock>(), t => t.Text.Contains("Completed. 1/1 succeeded."));
    }
}
