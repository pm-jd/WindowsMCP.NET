using System.Drawing;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

public class ControlStateTests
{
    private static TimeSpan T(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void FirstAction_AcquiresControl()
    {
        var s = new ControlState(T(10), T(60));
        Assert.True(s.TryAcquire(T(0)).Allowed);
        Assert.Equal(ControlOwner.Ai, s.Owner(T(0)));
    }

    [Fact]
    public void UserInput_RefusesUntilIdleTimeout()
    {
        var s = new ControlState(T(10), T(60));
        s.UserInput(T(5));
        var d = s.TryAcquire(T(8));
        Assert.False(d.Allowed);
        Assert.Equal(T(3), d.SinceTakeover);
        Assert.Equal(T(7), d.Wait);
        Assert.Equal(ControlOwner.User, s.Owner(T(8)));
    }

    [Fact]
    public void Acquire_AtExactlyTheIdleTimeout_IsAllowed()
    {
        var s = new ControlState(T(10), T(60));
        s.UserInput(T(5));
        Assert.False(s.TryAcquire(T(15) - TimeSpan.FromTicks(1)).Allowed);
        Assert.True(s.TryAcquire(T(15)).Allowed);
        Assert.Equal(ControlOwner.Ai, s.Owner(T(15)));
    }

    [Fact]
    public void AiControl_ReleasesItselfAfterAutoRelease()
    {
        var s = new ControlState(T(10), T(60));
        s.TryAcquire(T(0));
        Assert.Equal(ControlOwner.Ai, s.Owner(T(59)));
        Assert.Equal(ControlOwner.Free, s.Owner(T(60)));
    }

    [Fact]
    public void EveryAiAction_PostponesTheAutoRelease()
    {
        var s = new ControlState(T(10), T(60));
        s.TryAcquire(T(0));
        s.TryAcquire(T(50));
        Assert.Equal(ControlOwner.Ai, s.Owner(T(100)));
        Assert.Equal(T(50), s.LastAiAction);
    }

    [Fact]
    public void Release_FreesControl()
    {
        var s = new ControlState(T(10), T(60));
        s.TryAcquire(T(0));
        s.Release();
        Assert.Equal(ControlOwner.Free, s.Owner(T(1)));
    }

    [Fact]
    public void RefusedAction_DoesNotChangeTheLastAiAction()
    {
        var s = new ControlState(T(10), T(60));
        s.TryAcquire(T(0));
        s.UserInput(T(1));
        s.TryAcquire(T(2));
        Assert.Equal(T(0), s.LastAiAction);
        Assert.Equal(T(1), s.LastTakeover);
    }

    [Fact]
    public void Nudge_IsNotATakeover_RealMoveIs()
    {
        var d = new TakeoverDetector();
        Assert.False(d.OnMouseMove(new Point(100, 100), T(0)));
        Assert.False(d.OnMouseMove(new Point(107, 107), T(0.1))); // 9.9 px
        Assert.True(d.OnMouseMove(new Point(108, 108), T(0.2)));  // 11.3 px
    }

    [Fact]
    public void ExactlyTenPixels_IsNotATakeover()
    {
        var d = new TakeoverDetector();
        d.OnMouseMove(new Point(100, 100), T(0));
        Assert.False(d.OnMouseMove(new Point(110, 100), T(0.1)));
    }

    [Fact]
    public void AnchorResets_AfterOneSecondOfRest()
    {
        var d = new TakeoverDetector();
        d.OnMouseMove(new Point(100, 100), T(0));
        d.OnMouseMove(new Point(108, 100), T(0.5));
        Assert.False(d.OnMouseMove(new Point(116, 100), T(1.6))); // new anchor at 116 after 1.1 s rest
        Assert.False(d.OnMouseMove(new Point(124, 100), T(1.7)));
        Assert.True(d.OnMouseMove(new Point(127, 100), T(1.8)));
    }

    [Fact]
    public void Takeover_ResetsTheAnchor()
    {
        var d = new TakeoverDetector();
        d.OnMouseMove(new Point(100, 100), T(0));
        Assert.True(d.OnMouseMove(new Point(120, 100), T(0.1)));
        Assert.False(d.OnMouseMove(new Point(121, 100), T(0.2)));
    }

    [Fact]
    public void AiActionResetsTheAnchor()
    {
        var d = new TakeoverDetector();
        d.OnMouseMove(new Point(100, 100), T(0));
        d.ResetAnchor(); // AI moved the cursor to 500,500
        Assert.False(d.OnMouseMove(new Point(501, 500), T(0.1)));
    }

    [Fact]
    public void ButtonKeyOrWheel_IsAlwaysATakeover()
        => Assert.True(new TakeoverDetector().OnButtonKeyOrWheel());

    [Fact]
    public void RefusalText()
        => Assert.Equal(
            "the user took over the desktop 3 s ago — AI may act again after 7 s without user input (see ControlStatus)",
            ControlText.Refusal(new ControlDecision(false, T(3.4), T(6.2))));

    [Fact]
    public void SetAnchor_MakesThatPointTheReference()
    {
        var d = new TakeoverDetector();
        d.OnMouseMove(new Point(100, 100), T(0));
        d.SetAnchor(new Point(600, 100), T(0.1)); // the server moved the cursor there
        Assert.False(d.OnMouseMove(new Point(601, 100), T(0.2)));
        Assert.True(d.OnMouseMove(new Point(615, 100), T(0.3)));
    }
}
