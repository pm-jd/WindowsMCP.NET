using System.Drawing;
using WindowsMcpNet.Config;
using WindowsMcpNet.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

public class ControlGuardTests
{
    private sealed class FakeClock { public TimeSpan Now = TimeSpan.FromSeconds(100); }

    private static (ControlGuard Guard, FakeClock Clock) Active()
    {
        var clock = new FakeClock();
        var guard = new ControlGuard(new ControlConfig(), () => clock.Now);
        guard.SetHooksRunning(true, null);
        return (guard, clock);
    }

    [Fact]
    public void Enter_WhileUserActive_ThrowsWithTheRefusalText()
    {
        var (guard, clock) = Active();
        guard.OnUserButtonKeyOrWheel();
        clock.Now += TimeSpan.FromSeconds(3);
        var ex = Assert.Throws<ControlException>(guard.Enter);
        Assert.Equal("the user took over the desktop 3 s ago — AI may act again after 7 s without user input (see ControlStatus)", ex.Message);
    }

    [Fact]
    public void Enter_AfterTheIdleTimeout_IsAllowed()
    {
        var (guard, clock) = Active();
        guard.OnUserButtonKeyOrWheel();
        clock.Now += TimeSpan.FromSeconds(10);
        guard.Enter();
        Assert.Equal(ControlOwner.Ai, guard.Snapshot().Owner);
    }

    [Fact]
    public void Enter_WhenOff_NeverThrows()
    {
        var guard = ControlGuard.Off;
        guard.OnUserButtonKeyOrWheel();
        guard.Enter();
        Assert.False(guard.Enabled);
        Assert.False(guard.Active);
    }

    [Fact]
    public void Enter_WhenHooksNotRunning_NeverThrows()
    {
        var clock = new FakeClock();
        var guard = new ControlGuard(new ControlConfig(), () => clock.Now);
        guard.SetHooksRunning(false, "no interactive desktop");
        guard.OnUserButtonKeyOrWheel();
        guard.Enter();
        Assert.False(guard.Active);
        Assert.Equal("no interactive desktop", guard.Snapshot().InactiveReason);
    }

    [Fact]
    public void UserMouseNudge_IsNoTakeover_ButAMove_Is()
    {
        var (guard, _) = Active();
        guard.Enter();
        guard.OnUserMouseMove(new Point(500, 500));
        guard.OnUserMouseMove(new Point(505, 500));
        guard.Enter();
        guard.OnUserMouseMove(new Point(530, 500));
        guard.OnUserMouseMove(new Point(560, 500));
        Assert.Throws<ControlException>(guard.Enter);
    }

    [Fact]
    public void OwnerChanged_FiresOnAcquireTakeoverAndRelease()
    {
        var (guard, clock) = Active();
        var seen = new List<ControlOwner>();
        guard.OwnerChanged += seen.Add;
        guard.Enter();
        guard.Enter(); // still Ai: no event
        guard.OnUserButtonKeyOrWheel();
        guard.OnUserButtonKeyOrWheel(); // still User: no event
        clock.Now += TimeSpan.FromSeconds(10);
        guard.Enter();
        guard.Release();
        Assert.Equal([ControlOwner.Ai, ControlOwner.User, ControlOwner.Ai, ControlOwner.Free], seen);
    }

    [Fact]
    public void Tick_RaisesFree_WhenControlReleasedItself()
    {
        var (guard, clock) = Active();
        var seen = new List<ControlOwner>();
        guard.Enter();
        guard.OwnerChanged += seen.Add;
        clock.Now += TimeSpan.FromSeconds(59);
        guard.Tick();
        clock.Now += TimeSpan.FromSeconds(1);
        guard.Tick();
        guard.Tick();
        Assert.Equal([ControlOwner.Free], seen);
    }

    [Fact]
    public void Snapshot_ReportsWaitAndIdle()
    {
        var (guard, clock) = Active();
        guard.OnUserButtonKeyOrWheel();
        clock.Now += TimeSpan.FromSeconds(4);
        var s = guard.Snapshot();
        Assert.Equal(ControlOwner.User, s.Owner);
        Assert.Equal(TimeSpan.FromSeconds(4), s.UserIdle);
        Assert.Equal(TimeSpan.FromSeconds(6), s.Wait);
        Assert.Equal(TimeSpan.FromSeconds(4), s.SinceOwnerChange);
        Assert.True(s.Active);
        Assert.Equal(10, s.IdleTimeoutSeconds);
        Assert.Equal(60, s.AutoReleaseSeconds);
    }

    [Fact]
    public async Task ConcurrentEnterAndUserInput_NeverThrowsAndEndsConsistent()
    {
        var guard = new ControlGuard(new ControlConfig());
        guard.SetHooksRunning(true, null);
        var ct = TestContext.Current.CancellationToken;
        var workers = Enumerable.Range(0, 8).Select(w => Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++)
            {
                try { guard.Enter(); } catch (ControlException) { }
                _ = guard.Snapshot();
            }
        }, ct)).ToList();
        workers.Add(Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++)
            {
                guard.OnUserButtonKeyOrWheel();
                guard.OnUserMouseMove(new Point(i, i));
                guard.Tick();
            }
        }, ct));
        await Task.WhenAll(workers);
        Assert.True(guard.Snapshot().Owner is ControlOwner.Ai or ControlOwner.User);
    }

    [Fact]
    public void ServerCursorJump_AfterAJitterAnchor_ThenNudge_IsNoTakeover()
    {
        var (guard, _) = Active();
        guard.Enter();
        guard.OnUserMouseMove(new Point(100, 100)); // jitter while the tool reads the UI: anchor at the old place
        guard.OnServerCursorMoved(new Point(600, 400)); // SetCursorPos of the same action
        guard.OnUserMouseMove(new Point(601, 400)); // 1 px jitter at the new place
        guard.Enter();
    }
}
