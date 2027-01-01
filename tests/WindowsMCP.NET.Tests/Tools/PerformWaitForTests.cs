using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using WindowsMcpNet.Config;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tests.Services;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

/// <summary>The <c>wait_for</c> step of Perform. Window conditions on a title no window has: they read the real window
/// list and need neither UI Automation nor a particular desktop.</summary>
public class PerformWaitForTests
{
    private const string Met = """{"action":"wait_for","condition":"window_gone","window":"no_such_window_4711"}""";
    private const string NotMet = """{"action":"wait_for","condition":"window_exists","window":"no_such_window_4711","timeout":0}""";
    private const string Wait = """{"action":"wait","duration":0}""";

    private static async Task<string> Run(params string[] steps)
    {
        var content = await PerformTools.Perform(ControlGuard.Off, null!, null!, null!, null!, ActionLookTests.NoLook,
            new DesktopService(NullLogger<DesktopService>.Instance), JsonElement.Parse($"[{string.Join(",", steps)}]"),
            stop_on_error: false, snapshot_after: false, delay_between_ms: 0, ct: TestContext.Current.CancellationToken);
        return ((TextContentBlock)content[0]).Text;
    }

    [Fact]
    public async Task WhenMet_TheChainGoesOn()
    {
        var text = await Run(Met, Wait);

        Assert.Contains("Step 1: OK — Condition window_gone met after", text);
        Assert.Contains("Step 2: OK", text);
        Assert.Contains("Completed. 2/2 succeeded.", text);
    }

    [Fact]
    public async Task WhenNotMet_TheChainEnds_EvenWithoutStopOnError()
    {
        var text = await Run(Wait, NotMet, Wait);

        Assert.Contains("Step 2: FAIL — [TIMEOUT after 0s] Condition window_exists not met", text);
        Assert.DoesNotContain("Step 3", text);
        Assert.Contains("Stopped after step 2: the state waited for did not come (wait_for). 1/2 succeeded.", text);
    }

    [Theory]
    [InlineData("""{"action":"wait_for"}""", "'condition' required")]
    [InlineData("""{"action":"wait_for","condition":"sometime"}""", "JsonException")]
    [InlineData("""{"action":"wait_for","condition":"text_exists"}""", "needs 'text'")]
    [InlineData("""{"action":"wait_for","condition":"active_window","text":"Save"}""", "needs 'window'")]
    [InlineData("""{"action":"wait_for","condition":"element_exists","element":"e1"}""", "'element' is only supported on click and type")]
    [InlineData("""{"action":"wait_for","condition":"changed"}""", "the change may already be over")]
    public async Task AWaitThatCannotBeDone_EndsTheChainToo(string step, string reason)
    {
        // With stop_on_error=false the next step would otherwise act without anything having been waited for.
        var text = await Run(step, Wait);

        Assert.Contains(reason, text);
        Assert.DoesNotContain("Step 2", text);
    }

    [Theory]
    [InlineData("""{"action":"wait_for"}""", 10)]
    [InlineData("""{"action":"wait_for","timeout":2.5}""", 2.5)]
    [InlineData("""{"action":"wait_for","timeout":300}""", 30)]
    public void TheWait_IsAtMost30Seconds(string step, double seconds) =>
        Assert.Equal(seconds, PerformTools.WaitSeconds(PerformTools.ParseSteps(JsonElement.Parse($"[{step}]"))[0]));

    // --- the person takes over while the chain waits ---

    private static (ControlGuard Guard, Action<double> At) Guard()
    {
        var now = TimeSpan.Zero;
        var guard = new ControlGuard(new ControlConfig { IdleTimeoutSeconds = 10 }, () => now);
        guard.SetHooksRunning(true, null);
        return (guard, s => now = TimeSpan.FromSeconds(s));
    }

    [Fact]
    public void ATakeoverDuringTheChain_RefusesTheNextStep_HoweverLongAgo()
    {
        var (guard, at) = Guard();
        var turn = new ControlTurn(guard);
        turn.Enter();
        at(1);
        guard.OnUserButtonKeyOrWheel();
        at(25); // the idle timeout is over, but the person may have changed the desktop

        var ex = Assert.Throws<ControlException>(turn.Enter);

        Assert.Contains("the user took over the desktop 24 s ago, while this chain was running", ex.Message);
        new ControlTurn(guard).Enter(); // the next call may act
    }

    [Fact]
    public void ATakeoverBeforeTheChain_OnlyCountsForTheIdleTimeout()
    {
        var (guard, at) = Guard();
        guard.OnUserButtonKeyOrWheel();
        at(11);

        var turn = new ControlTurn(guard);
        turn.Enter();
        turn.Enter();
    }
}
