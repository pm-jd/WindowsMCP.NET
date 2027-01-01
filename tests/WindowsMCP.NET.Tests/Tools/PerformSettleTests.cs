using System.Drawing;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

/// <summary>Perform waits for the screen to come to rest before it takes the picture it returns.</summary>
public class PerformSettleTests
{
    private static readonly Rectangle Area = new(0, 0, 60, 50);
    private int _watched;

    private ScreenCaptureService Screen(bool moving) => new(r =>
    {
        var bitmap = new Bitmap(r.Width, r.Height);
        _watched++; // the last one is the picture for the caller
        if (moving)
            using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.FromArgb(_watched, 0, 0));
        return bitmap;
    }, _ => throw new InvalidOperationException("must not compose"));

    private static ActionLook Looker(ScreenCaptureService screen) =>
        new(screen, new ScreenSettler(screen, () => Area), () => [], _ => "");

    private async Task<List<ContentBlock>> Shoot(bool moving, int settleMaxMs)
    {
        var screen = Screen(moving);
        List<ContentBlock> content = [new TextContentBlock { Text = "Completed. 1/1 succeeded." }];
        await Looker(screen).AddTo(content, Look.Image, before: null, settleMaxMs, TestContext.Current.CancellationToken);
        return content;
    }

    private static string Text(IList<ContentBlock> result) =>
        string.Join("\n", result.OfType<TextContentBlock>().Select(t => t.Text));

    [Fact]
    public async Task AQuietScreen_GetsAPictureAndNoRemark()
    {
        var result = await Shoot(moving: false, settleMaxMs: 1200);

        Assert.IsType<ImageContentBlock>(result[0]);
        Assert.Equal(2 + 1, _watched);
        Assert.StartsWith("Completed. 1/1 succeeded.", Text(result));
        Assert.DoesNotContain("still changing", Text(result));
    }

    [Fact]
    public async Task AMovingScreen_GetsAPictureAndSaysSo()
    {
        var result = await Shoot(moving: true, settleMaxMs: 200);

        Assert.IsType<ImageContentBlock>(result[0]);
        Assert.Contains("screen still changing after 200 ms", Text(result));
    }

    [Fact]
    public async Task SwitchedOff_GetsAPictureWithoutWatching()
    {
        var result = await Shoot(moving: true, settleMaxMs: 0);

        Assert.IsType<ImageContentBlock>(result[0]);
        Assert.Equal(1, _watched);
    }

    [Fact]
    public async Task WithoutAPicture_PerformDoesNotWatch()
    {
        var screen = Screen(moving: true);

        await PerformTools.Perform(ControlGuard.Off, null!, null!, null!, null!, Looker(screen), null!,
            JsonElement.Parse("""[{"action":"wait","duration":0}]"""), snapshot_after: false,
            ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, _watched);
    }
}
