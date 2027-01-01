using System.Drawing;
using System.Text.Json;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

/// <summary>No test here can click: clicking steps carry an invalid button, which fails before any input is sent.</summary>
public class PerformWindowChangeTests
{
    private sealed class DialogOpensAfterTheFirstLook : IClickWindows
    {
        private int _looks;
        public nint Foreground() => ++_looks == 1 ? 1 : 2;
        public nint At(Point p) => 1;
        public nint OwnerOf(nint window) => 0;
        public string TitleOf(nint window) => "Dialog";
    }

    private static PerformTools.ParsedStep Step(string json) => PerformTools.ParseSteps(JsonElement.Parse($"[{json}]"))[0];

    private static Task<PerformTools.ChainResult> Run(ClickWindowGuard? guard, params string[] steps) =>
        PerformTools.RunChain([.. steps.Select(Step)],
            (step, n) => PerformTools.RunStep(new ControlTurn(ControlGuard.Off), step, n, null!, null!, null!, null!, null!, guard, false, 0,
                TestContext.Current.CancellationToken),
            stopOnError: false, stopOnStall: true, delayBetweenMs: 0, progress: null, TestContext.Current.CancellationToken);

    private const string HarmlessClick = """{"action":"click","loc":[5,5],"button":"none"}""";
    private const string Wait = """{"action":"wait","duration":0}""";

    [Fact]
    public async Task AWindowChange_EndsTheChain_EvenWithoutStopOnError()
    {
        var chain = await Run(new ClickWindowGuard(new DialogOpensAfterTheFirstLook()), HarmlessClick, Wait, HarmlessClick, Wait);

        Assert.True(chain.WindowChanged);
        Assert.Equal(3, chain.Results.Count);
        Assert.True(chain.Results[1].Success);
        Assert.Contains("'Dialog'", chain.Results[2].Message);
    }

    [Fact]
    public async Task SwitchedOff_TheChainRunsToItsEnd()
    {
        var chain = await Run(null, HarmlessClick, HarmlessClick, Wait);

        Assert.False(chain.WindowChanged);
        Assert.Equal(3, chain.Results.Count);
    }

    [Theory]
    [InlineData("""{"action":"click","loc":[5,6]}""")]
    [InlineData("""{"action":"click","label":"1"}""")]
    [InlineData("""{"action":"type","text":"x","loc":[5,6]}""")]
    [InlineData("""{"action":"move","loc":[5,6],"drag":true}""")]
    public void StepsThatPressTheMouse_AreChecked(string step) =>
        Assert.Equal(new Point(5, 6), PerformTools.ClickPoint(Step(step), _ => (5, 6)));

    [Theory]
    [InlineData("""{"action":"click","element":"e1","loc":[5,6]}""")] // checked against the live element
    [InlineData("""{"action":"type","text":"x"}""")]
    [InlineData("""{"action":"shortcut","shortcut":"win+r"}""")]
    [InlineData("""{"action":"move","loc":[5,6]}""")]
    [InlineData("""{"action":"scroll","loc":[5,6]}""")]
    [InlineData("""{"action":"wait"}""")]
    [InlineData("""{"action":"click"}""")]
    public void KeysAndEverythingElse_AreNot(string step) =>
        Assert.Null(PerformTools.ClickPoint(Step(step), _ => (5, 6)));

    [Fact]
    public void TheResult_SaysWhyTheChainEnded()
    {
        var text = PerformTools.FormatResults([new(1, true, "Clicked"), new(2, false, "nothing was clicked")], stoppedEarly: false,
            stalled: false, windowChanged: true);

        Assert.Contains("Stopped after step 2: another window came to the front (stop_on_window_change=true). 1/2 succeeded.", text);
    }
}
