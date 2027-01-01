using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WindowsMcpNet.Config;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tests.TestSupport;
using WindowsMcpNet.Tools;
using WindowsMcpNet.Tests.Services;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

public class ControlGateTests
{
    private static readonly string[] Acting = ["Click", "Type", "Scroll", "Move", "Shortcut", "MultiSelect", "MultiEdit", "Perform", "App"];
    private static readonly string[] ReadOnly =
    [
        "Screenshot", "Snapshot", "Observe", "WaitFor", "Context", "DisplayInventory", "Wait", "Scrape", "FileSystem",
        "PowerShell", "Process", "Registry", "Clipboard", "Notification",
    ];

    private static Dictionary<string, MethodInfo> ToolMethods() =>
        typeof(InputTools).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Select(m => (Method: m, Attr: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(x => x.Attr is not null)
            .ToDictionary(x => x.Attr!.Name ?? x.Method.Name, x => x.Method);

    private static bool TakesGuard(MethodInfo m) => m.GetParameters().Any(p => p.ParameterType == typeof(ControlGuard));

    [Fact]
    public void EveryActingTool_TakesTheGuard()
    {
        var tools = ToolMethods();
        Assert.All(Acting, name => Assert.True(TakesGuard(tools[name]), $"{name} must take ControlGuard"));
        Assert.All(ReadOnly, name => Assert.False(TakesGuard(tools[name]), $"{name} is read-only and must not take ControlGuard"));
        // Every tool is classified, so a new tool forces a decision here.
        Assert.All(tools.Keys, name => Assert.True(Acting.Contains(name) || ReadOnly.Contains(name) || name == "ControlStatus",
            $"tool {name} is neither in the acting nor in the read-only list"));
    }

    private static ControlGuard UserHasTheDesktop()
    {
        var guard = new ControlGuard(new ControlConfig());
        guard.SetHooksRunning(true, null);
        guard.OnUserButtonKeyOrWheel();
        return guard;
    }

    [Fact]
    public void Click_WhenRefused_DoesNothing()
    {
        var log = new List<string>();
        var executor = new ActionExecutor(new FakeInputDriver(log)) { FocusWaitMs = 0 };
        // An unknown id would be ElementNotFound if resolution ran: the refusal must come first.
        var result = InputTools.Click(UserHasTheDesktop(), null!, new ObservationService(NullLogger<ObservationService>.Instance),
            new ObservationStore(), executor, element: "e9zz9", ct: TestContext.Current.CancellationToken);
        Assert.StartsWith("[ERROR] ControlException: the user took over the desktop 0 s ago", result);
        Assert.Empty(log);
    }

    [Fact]
    public void Shortcut_WhenRefused_SendsNothing()
        => Assert.StartsWith("[ERROR] ControlException: the user took over",
            InputTools.Shortcut(UserHasTheDesktop(), "ctrl+shift+alt+f24"));

    [Fact]
    public async Task App_Status_IsNotGated_ButSwitchIs()
    {
        var ds = new DesktopService(NullLogger<DesktopService>.Instance);
        var ct = TestContext.Current.CancellationToken;
        var status = (await AppTools.App(UserHasTheDesktop(), ds, mode: AppMode.Status, name: "no_such_app_x", ct: ct)).Text();
        Assert.DoesNotContain("ControlException", status);
        var sw = (await AppTools.App(UserHasTheDesktop(), ds, mode: AppMode.Switch, name: "no_such_app_x", ct: ct)).Text();
        Assert.StartsWith("[ERROR] ControlException: the user took over", sw);
    }

    [Fact]
    public async Task Perform_RefusedStep_StopsTheChainRegardlessOfStopOnError()
    {
        var steps = PerformTools.ParseSteps(JsonElement.Parse("""[{"action":"wait"},{"action":"click"},{"action":"wait"}]"""));
        var ran = new List<int>();
        var chain = await PerformTools.RunChain(steps, (_, n) =>
        {
            ran.Add(n);
            return Task.FromResult(n == 2
                ? new PerformTools.StepResult(n, false, "ControlException: the user took over the desktop 0 s ago", Refused: true)
                : new PerformTools.StepResult(n, true, "ok"));
        }, stopOnError: false, stopOnStall: true, delayBetweenMs: 0, progress: null, TestContext.Current.CancellationToken);
        Assert.Equal([1, 2], ran);
        Assert.True(chain.Refused);
    }

    [Fact]
    public async Task Perform_WithAUserOnTheDesktop_RefusesTheFirstActingStep()
    {
        var result = await PerformTools.Perform(UserHasTheDesktop(), null!, null!, null!, null!, ActionLookTests.NoLook, null!,
            JsonElement.Parse("""[{"action":"wait","duration":0},{"action":"shortcut","shortcut":"ctrl+shift+alt+f24"},{"action":"wait","duration":0}]"""),
            stop_on_error: false, snapshot_after: false, delay_between_ms: 0, ct: TestContext.Current.CancellationToken);
        var text = ((TextContentBlock)result[0]).Text;
        Assert.Contains("Step 1: OK", text);
        Assert.Contains("Step 2: FAIL — ControlException: the user took over", text);
        Assert.DoesNotContain("Step 3", text);
        Assert.Contains("Stopped after step 2: the user has the desktop (see ControlStatus). 1/2 succeeded.", text);
    }
}
