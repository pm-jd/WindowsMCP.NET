using System.ComponentModel;
using System.Drawing;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

public class ScreenSettlerTests
{
    private static readonly Rectangle Primary = new(0, 0, 1920, 1080);

    /// <summary>A screen on a fake clock: its content is a function of the time, sampling is free unless
    /// <paramref name="sampleCostMs"/> says otherwise.</summary>
    private sealed class FakeScreen(Func<int, string?> contentAt, int sampleCostMs = 0, bool cancelled = false)
    {
        public int Now { get; private set; }

        public Task<SettleOutcome> Settle(int maxMs = ScreenSettler.DefaultMaxMs) =>
            ScreenSettler.WaitUntilQuiet(
                () => { Now += sampleCostMs; return contentAt(Now); },
                (a, b) => a == b,
                maxMs,
                () => Now,
                (ms, token) => { token.ThrowIfCancellationRequested(); Now += ms; return Task.CompletedTask; },
                cancelled ? new CancellationToken(canceled: true) : TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(80, 400)]
    [InlineData(300, 400)]
    [InlineData(350, 500)]
    public async Task AChangeWithinTheMinimum_IsWaitedFor(int changeAt, int endsAt)
    {
        var screen = new FakeScreen(t => t < changeAt ? "before" : "after");

        Assert.Equal(SettleOutcome.Quiet, await screen.Settle());
        Assert.Equal(endsAt, screen.Now);
    }

    [Fact]
    public async Task AChangeAfter800Ms_IsMissed_ThatIsWhatWaitForIsFor()
    {
        var screen = new FakeScreen(t => t < 800 ? "before" : "after");

        Assert.Equal(SettleOutcome.Quiet, await screen.Settle());
        Assert.Equal(400, screen.Now);
    }

    [Fact]
    public async Task AnAnimation_IsWaitedOut()
    {
        var screen = new FakeScreen(t => t < 750 ? $"frame {t}" : "done");

        Assert.Equal(SettleOutcome.Quiet, await screen.Settle());
        Assert.Equal(900, screen.Now);
    }

    [Theory]
    [InlineData(1200)]
    [InlineData(250)]
    [InlineData(50)]
    public async Task ConstantMotion_EndsAtTheLimit(int maxMs)
    {
        var screen = new FakeScreen(t => $"frame {t}");

        Assert.Equal(SettleOutcome.StillChanging, await screen.Settle(maxMs));
        Assert.Equal(maxMs, screen.Now);
    }

    [Fact]
    public async Task SlowCaptures_DoNotAddRoundsBeyondTheLimit()
    {
        var screen = new FakeScreen(t => $"frame {t}", sampleCostMs: 500);

        Assert.Equal(SettleOutcome.StillChanging, await screen.Settle());
        Assert.InRange(screen.Now, 1200, 1900);
    }

    [Fact]
    public async Task ZeroSwitchesItOff()
    {
        var screen = new FakeScreen(_ => throw new InvalidOperationException("must not capture"));

        Assert.Equal(SettleOutcome.Off, await screen.Settle(0));
        Assert.Equal(0, screen.Now);
    }

    [Fact]
    public async Task WithoutAPicture_OnlyTheMinimumIsWaited()
    {
        var screen = new FakeScreen(_ => null);

        Assert.Equal(SettleOutcome.NotWatched, await screen.Settle());
        Assert.Equal(400, screen.Now);
    }

    [Fact]
    public async Task Cancellation_IsNotSwallowed() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new FakeScreen(_ => "x", cancelled: true).Settle());

    [Fact]
    public async Task ASessionWithoutADisplay_IsNotWatched_AndNeverComposed()
    {
        // A composite takes 0.7–2 s; comparing two of them would cost more than the wait it replaces.
        var service = new ScreenCaptureService(
            _ => throw new Win32Exception(ScreenCaptureService.ErrorInvalidHandle),
            _ => throw new InvalidOperationException("must not compose"));

        Assert.Equal(SettleOutcome.NotWatched,
            await new ScreenSettler(service, () => Primary).WaitUntilQuiet(100, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RealBitmaps_AreComparedAndTheOverlayStaysHiddenWhileTheyAreCopied()
    {
        var suspension = new CaptureSuspension();
        var hidden = new List<bool>();
        var service = new ScreenCaptureService(
            r => { hidden.Add(suspension.IsSuspended); return new Bitmap(r.Width, r.Height); },
            _ => throw new InvalidOperationException("must not compose"), suspension);

        Assert.Equal(SettleOutcome.Quiet,
            await new ScreenSettler(service, () => new Rectangle(0, 0, 40, 30)).WaitUntilQuiet(100, TestContext.Current.CancellationToken));

        Assert.Equal([true, true], hidden);
        Assert.False(suspension.IsSuspended);
    }

    [Theory]
    [InlineData(3, 40, true)]    // caret at 200 %
    [InlineData(40, 40, false)]  // a small icon
    public void SamePicture_IgnoresABlinkingCaretOnly(int width, int height, bool same)
    {
        using var a = new Bitmap(300, 200);
        using var b = new Bitmap(300, 200);
        using (var g = Graphics.FromImage(b)) g.FillRectangle(Brushes.Black, 50, 60, width, height);

        Assert.Equal(same, ScreenSettler.SamePicture(a, b));
    }

    [Fact]
    public void SamePicture_DifferentSizes_AreAChange()
    {
        using var a = new Bitmap(300, 200);
        using var b = new Bitmap(300, 201);

        Assert.False(ScreenSettler.SamePicture(a, b));
    }

    [Fact]
    public void WatchArea_CoversWindowAndItsPopups_ClippedToThePrimaryDisplay() =>
        Assert.Equal(new Rectangle(100, 100, 900, 980),
            ScreenSettler.WatchArea([new(100, 100, 800, 600), new(500, 600, 500, 900)], Primary));

    [Fact]
    public void WatchArea_WithoutAWindowOnThePrimaryDisplay_IsTheWholeDisplay()
    {
        Assert.Equal(Primary, ScreenSettler.WatchArea([], Primary));
        Assert.Equal(Primary, ScreenSettler.WatchArea([new(2000, 0, 800, 600)], Primary));
    }
}
