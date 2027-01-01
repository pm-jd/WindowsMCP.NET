using System.ComponentModel;
using System.Drawing;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WindowsMcpNet.Services;

namespace WindowsMcpNet.Tools;

[McpServerToolType]
public static class PerformTools
{
    private static readonly HashSet<string> ValidActions = ["click", "type", "shortcut", "scroll", "move", "wait", "wait_for"];

    /// <summary>A chain with several waits must not outlast the client's patience; WaitFor itself allows more.</summary>
    private const double MaxWaitSeconds = 30;

    [McpServerTool(Name = "Perform", Destructive = true, OpenWorld = true, ReadOnly = false)]
    [Description("Execute a sequence of UI actions in one call. " +
                 "steps: array of {action, ...params}. " +
                 "Supported actions: click, type, shortcut, scroll, move, wait, wait_for. " +
                 "click and type steps accept 'element' (an id from Observe, resolved against the live UI when the step runs; click also 'method': auto|pattern|mouse — " +
                 "auto clicks buttons, links and plain menu items with the mouse when that is safe, because an Invoke that opens a modal dialog blocks UI Automation for the application until the dialog is closed). " +
                 "On a type step with 'element', clear=false (the default) appends the text to the field's current value; pass clear=true to set the field to exactly the text; clearing by keyboard sends Home, Shift+End, Delete (only the caret's line in a multi-line field). " +
                 "Element steps report their effect (changed, unchanged, value_verified, value_mismatch, not_verified); " +
                 "after 3 consecutive element steps without visible change the chain stops (stop_on_stall). " +
                 "Before each further click at coordinates or a label the chain also stops when another window has come to the front since the previous one, e.g. a dialog opened (stop_on_window_change; keys are still sent). " +
                 "wait_for waits until a condition of the WaitFor tool holds before the next step runs (same parameters: condition, text, window, scope, process, interval, stable_for; timeout at most 30 s, default 10; not 'changed'); " +
                 "not met in time, the chain ends there and nothing more is sent. To type into a window that is about to open, wait for active_window — window_exists is met before it has the focus. " +
                 "if_exists skips a step whose element id or label is not found. " +
                 "The screenshot is taken once the foreground window has stopped changing (at least 0.4 s, at most settle_max_ms), so no trailing wait step is needed; " +
                 "for a reaction that starts later end with a wait_for step. " +
                 "Returns step-by-step results with a screenshot (primary display up to the right and lower edge of the foreground windows), or what 'look' asks for: state gives the elements with ids for the next action.")]
    public static async Task<IList<ContentBlock>> Perform(
        ControlGuard control,
        UiTreeService uiTreeService,
        ObservationService observationService,
        ObservationStore observationStore,
        ActionExecutor executor,
        ActionLook looker,
        DesktopService desktop,
        [Description("Array of action steps: [{action, ...params}]")] JsonElement steps,
        [Description("Stop executing on first error")] bool stop_on_error = true,
        [Description("Capture screenshot after execution")] bool snapshot_after = true,
        [Description("What to return besides the step results, replaces snapshot_after when given: none, image (screenshot), state (like Observe: elements with ids for the next action), both")] Look? look = null,
        [Description("Milliseconds to wait between steps")] int delay_between_ms = 100,
        [Description("Verify element steps (effect changed/unchanged)")] bool verify = true,
        [Description("Stop after 3 consecutive element steps without visible change")] bool stop_on_stall = true,
        [Description("Before each further click at coordinates or a label: stop when another window has come to the front since the previous one (e.g. a dialog opened)")] bool stop_on_window_change = true,
        [Description("Milliseconds to wait before verifying an element step (0–2000)")] int settle_ms = 300,
        [Description("With a screenshot or state: longest wait in milliseconds for the screen to come to rest before the picture is taken (0–5000, 0 = no wait)")] int settle_max_ms = ScreenSettler.DefaultMaxMs,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken ct = default)
    {
        var parsed = ParseSteps(steps);
        if (parsed.Count == 0)
            return [new TextContentBlock { Text = "[ERROR] No steps provided." }];

        // Only a caller that asked with 'look' gets "screen unchanged" instead of a picture, and only when something was done.
        var wanted = look ?? (snapshot_after ? Look.Image : Look.None);
        using var before = look is not null && parsed.Any(s => Acts(s)) ? looker.Before(wanted) : null;

        var clickWindows = stop_on_window_change ? new ClickWindowGuard(new ClickWindows()) : null;
        using var reuse = looker.ReuseSignatures();
        var turn = new ControlTurn(control);
        var chain = await RunChain(parsed,
            (step, stepNum) => RunStep(turn, step, stepNum, uiTreeService, observationService, observationStore, executor,
                desktop, clickWindows, verify, settle_ms, ct, reuse),
            stop_on_error, stop_on_stall, delay_between_ms, progress, ct);

        var text = FormatResults(chain.Results, chain.Errored, chain.Stalled, chain.Refused, chain.WindowChanged, chain.WaitFailed);
        var content = new List<ContentBlock> { new TextContentBlock { Text = text } };

        // After a refusal the person is using the desktop: it would not come to rest, and nothing was done.
        await looker.AddTo(content, wanted, before, chain.Refused ? 0 : settle_max_ms, ct);

        return content;
    }

    internal sealed record ChainResult(List<StepResult> Results, bool Errored, bool Stalled, bool Refused = false, bool WindowChanged = false,
        bool WaitFailed = false);

    /// <summary>Waiting steps do not touch the desktop.</summary>
    private static bool Acts(ParsedStep step) => step.Action is not ("wait" or "wait_for");

    /// <summary>The step loop: runs steps in order, reports progress, stops on error (stop_on_error) or after
    /// three consecutive element steps without visible change (stop_on_stall), and always after a step refused
    /// because the person has the desktop (<see cref="StepResult.Refused"/>) or because another window came to the
    /// front (<see cref="StepResult.WindowChanged"/>) or a wait_for was not met (<see cref="StepResult.WaitFailed"/>). Only steps carrying an
    /// <see cref="StepResult.Effect"/> (element steps) feed the stall tracker.</summary>
    internal static async Task<ChainResult> RunChain(IReadOnlyList<ParsedStep> parsed,
        Func<ParsedStep, int, Task<StepResult>> runStep, bool stopOnError, bool stopOnStall, int delayBetweenMs,
        IProgress<ProgressNotificationValue>? progress, CancellationToken ct)
    {
        var results = new List<StepResult>();
        var stall = new StallTracker();
        bool errored = false, stalled = false, refused = false, windowChanged = false, waitFailed = false;

        for (int i = 0; i < parsed.Count; i++)
        {
            var stepNum = i + 1;
            var stepResult = await runStep(parsed[i], stepNum);
            results.Add(stepResult);

            // One notification per step (bound to the request's progressToken by the SDK; a
            // client without a token gets a no-op sink) so long chains are visibly progressing.
            progress?.Report(new ProgressNotificationValue
            {
                Progress = stepNum,
                Total = parsed.Count,
                Message = $"Step {stepNum}/{parsed.Count}: {(stepResult.Success ? "OK" : "FAIL")} — {stepResult.Message}",
            });

            // A refusal stops the chain whatever stop_on_error says: the person has the desktop, and every later
            // step would be refused too or — after the idle timeout — act on a desktop the person has changed.
            if (stepResult.Refused) { refused = true; break; }

            // Same here: the rest of the chain was planned for the window that is no longer in front.
            if (stepResult.WindowChanged) { windowChanged = true; break; }

            // And for the state that did not come.
            if (stepResult.WaitFailed) { waitFailed = true; break; }

            if (!stepResult.Success && stopOnError) { errored = true; break; }

            if (stepResult.Success && stepResult.Effect is { } effect && stall.Record(effect) && stopOnStall)
            {
                stalled = true;
                break;
            }

            if (i < parsed.Count - 1 && delayBetweenMs > 0)
                await Task.Delay(delayBetweenMs, ct);
        }

        return new ChainResult(results, errored, stalled, refused, windowChanged, waitFailed);
    }

    /// <summary>Where a step presses the mouse at a position the caller read off a picture (label or loc), or null when
    /// it does not: keys, scrolling and moving are harmless, an element id is checked against the live UI.</summary>
    internal static Point? ClickPoint(ParsedStep step, Func<string, (int X, int Y)?> resolveLabel)
    {
        var presses = step.Action is "click" or "type" || (step.Action == "move" && step.GetBool("drag"));
        if (!presses || step.GetString("element") is not null) return null;

        var target = step.GetString("label") is { } label ? resolveLabel(label) : ToolHelpers.ToPoint(step.GetIntArray("loc"));
        return target is { } t ? new Point(t.X, t.Y) : null;
    }

    internal static async Task<StepResult> RunStep(ControlTurn turn, ParsedStep step, int stepNum, UiTreeService uiTreeService,
        ObservationService observationService, ObservationStore observationStore, ActionExecutor executor, DesktopService desktop, ClickWindowGuard? clickWindows,
        bool verify, int settleMs, CancellationToken ct, SignatureReuse? reuse = null)
    {
        if (step.IsUnknown)
            return new StepResult(stepNum, false, $"Unknown action '{step.Action}'");

        try
        {
            ValidateStep(step);

            // Every acting step passes the gate when it runs (a takeover mid-chain stops at the next step); the
            // tools it calls below then get ControlGuard.Off, so the step is checked exactly once.
            if (Acts(step))
                turn.Enter();

            // if_exists: skip the step when the referenced label is not in the current UI tree
            if (step.GetBool("if_exists") && step.GetString("label") is { } label && uiTreeService.ResolveLabel(label) is null)
                return new StepResult(stepNum, true, $"Skipped — label '{label}' not found (if_exists)");

            if (clickWindows is not null && ClickPoint(step, l => uiTreeService.ResolveLabel(l)) is { } point)
                clickWindows.BeforeClick(point);

            if (step.Action == "wait_for")
            {
                reuse?.Forget();
                var (met, seen) = await WaitForTools.Run(observationService, observationStore, desktop,
                    step.GetEnum<WaitCondition>("condition", default), step.GetString("text"), step.GetString("window"),
                    step.GetEnum("scope", ObserveScope.Foreground), step.GetString("process"),
                    WaitSeconds(step), step.GetDouble("interval") ?? 0.5, step.GetDouble("stable_for") ?? 1, progress: null, ct);
                return new StepResult(stepNum, met, seen, WaitFailed: !met);
            }

            var (text, effect) = await ExecuteStep(step, uiTreeService, observationService, observationStore, executor,
                verify, settleMs, reuse, ct);
            return new StepResult(stepNum, true, text, effect);
        }
        catch (ElementNotFoundException) when (step.GetBool("if_exists") && step.GetString("element") is not null)
        {
            return new StepResult(stepNum, true, $"Skipped — element '{step.GetString("element")}' not found (if_exists)");
        }
        catch (ControlException ex)
        {
            return new StepResult(stepNum, false, $"{nameof(ControlException)}: {ex.Message}", Refused: true);
        }
        catch (WindowChangedException ex)
        {
            return new StepResult(stepNum, false, ex.Message, WindowChanged: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // client cancelled; abandon the remaining steps
        }
        catch (Exception ex)
        {
            return new StepResult(stepNum, false, $"{ex.GetType().Name}: {ex.Message}", WaitFailed: step.Action == "wait_for");
        }
    }

    /// <summary>
    /// Rejects a step whose <c>element</c> would be ignored: an agent that names an element expects the
    /// step to act on exactly that element, so running it without (scroll/move/shortcut/wait/wait_for have no
    /// element support) or falling back to label/loc (when <c>element</c> is not a string) and
    /// reporting OK would be a silent lie. An explicit JSON null counts as "not provided".
    /// </summary>
    internal static void ValidateStep(ParsedStep step)
    {
        if (step.Action == "wait_for")
        {
            if (step.GetString("condition") is null)
                throw new ArgumentException("'condition' required for wait_for action, e.g. active_window, text_exists, element_enabled, idle (see WaitFor)");
            if (step.GetEnum<WaitCondition>("condition", default) == WaitCondition.Changed)
                throw new ArgumentException("wait_for does not support 'changed': the change may already be over when the step begins. Name what you expect (active_window, text_exists, element_exists) or use idle");
        }

        if (step.Get("element") is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } element)
            return;

        if (element.ValueKind != JsonValueKind.String)
            throw new ArgumentException("'element' must be a string: an element id from Observe");

        if (step.Action is not ("click" or "type"))
            throw new ArgumentException("'element' is only supported on click and type steps");
    }

    /// <summary>Runs one step; the effect is non-null only for element steps and arrives as the executor's
    /// <see cref="ActionEffect"/> value (never parsed from the text).</summary>
    private static async Task<(string Text, ActionEffect? Effect)> ExecuteStep(ParsedStep step, UiTreeService uiTreeService,
        ObservationService observationService, ObservationStore observationStore, ActionExecutor executor,
        bool verify, int settleMs, SignatureReuse? reuse, CancellationToken ct)
    {
        var element = step.GetString("element");

        // Anything that acts without reading the signature afterwards makes the last reading useless.
        if (element is null || !verify)
            reuse?.Forget();

        if (element is not null && step.Action == "click")
        {
            var (text, outcome) = InputTools.ClickElement(observationService, observationStore, executor, element,
                step.GetEnum("button", MouseButton.Left), step.GetInt("clicks") ?? 1,
                step.GetEnum("method", ActionMethod.Auto), verify, settleMs, ct, reuse);
            return (text, outcome.Effect);
        }

        if (element is not null && step.Action == "type")
        {
            var (text, outcome) = InputTools.TypeElement(observationService, observationStore, executor, element,
                step.GetString("text") ?? throw new ArgumentException("'text' required for type action"),
                step.GetBool("clear"), step.GetBool("press_enter"), verify, settleMs, ct, reuse);
            return (text, outcome.Effect);
        }

        var plain = step.Action switch
        {
            "click" => InputTools.Click(ControlGuard.Off, uiTreeService, observationService, observationStore, executor,
                loc: step.GetIntArray("loc"),
                label: step.GetString("label"),
                button: step.GetEnum("button", MouseButton.Left),
                clicks: step.GetInt("clicks") ?? 1,
                ct: ct),

            "type" => InputTools.Type(ControlGuard.Off, uiTreeService, observationService, observationStore, executor,
                text: step.GetString("text") ?? throw new ArgumentException("'text' required for type action"),
                label: step.GetString("label"),
                loc: step.GetIntArray("loc"),
                clear: step.GetBool("clear"),
                press_enter: step.GetBool("press_enter"),
                ct: ct),

            "shortcut" => InputTools.Shortcut(ControlGuard.Off,
                shortcut: step.GetString("shortcut") ?? throw new ArgumentException("'shortcut' required")),

            "scroll" => InputTools.Scroll(ControlGuard.Off, uiTreeService,
                direction: step.GetEnum("direction", ScrollDirection.Down),
                wheel_times: step.GetInt("wheel_times") ?? 3,
                loc: step.GetIntArray("loc"),
                label: step.GetString("label"),
                type: step.GetEnum("type", ScrollAxis.Vertical)),

            "move" => InputTools.Move(ControlGuard.Off, uiTreeService,
                loc: step.GetIntArray("loc"),
                label: step.GetString("label"),
                drag: step.GetBool("drag")),

            "wait" => await InputTools.Wait(
                duration: step.GetInt("duration") ?? 1, ct: ct),

            _ => throw new ArgumentException($"Unknown action: {step.Action}")
        };
        return (plain, null);
    }

    /// <summary>How long a <c>wait_for</c> step waits at most.</summary>
    internal static double WaitSeconds(ParsedStep step) => Math.Min(step.GetDouble("timeout") ?? 10, MaxWaitSeconds);

    // --- Public helpers for testing ---

    public static List<ParsedStep> ParseSteps(JsonElement stepsElement)
    {
        var result = new List<ParsedStep>();
        if (stepsElement.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in stepsElement.EnumerateArray())
        {
            var action = item.TryGetProperty("action", out var actionProp)
                ? actionProp.GetString()?.ToLowerInvariant()
                : null;
            var isUnknown = action is null || !ValidActions.Contains(action);
            result.Add(new ParsedStep(action ?? "(missing)", item, isUnknown));
        }
        return result;
    }

    public static string FormatResults(List<StepResult> results, bool stoppedEarly) =>
        FormatResults(results, stoppedEarly, stalled: false);

    internal static string FormatResults(List<StepResult> results, bool stoppedEarly, bool stalled, bool refused = false, bool windowChanged = false,
        bool waitFailed = false)
    {
        var sb = new StringBuilder();
        int succeeded = results.Count(r => r.Success);
        int total = results.Count;

        foreach (var r in results)
        {
            var status = !r.Success ? "FAIL" : r.Message.StartsWith("Skipped") ? "SKIP" : "OK";
            sb.AppendLine($"Step {r.StepNumber}: {status} — {r.Message}");
        }

        sb.AppendLine();
        if (refused)
            sb.AppendLine($"Stopped after step {results[^1].StepNumber}: the user has the desktop (see ControlStatus). {succeeded}/{total} succeeded.");
        else if (windowChanged)
            sb.AppendLine($"Stopped after step {results[^1].StepNumber}: another window came to the front (stop_on_window_change=true). {succeeded}/{total} succeeded.");
        else if (waitFailed)
            sb.AppendLine($"Stopped after step {results[^1].StepNumber}: the state waited for did not come (wait_for). {succeeded}/{total} succeeded.");
        else if (stalled)
            sb.AppendLine($"Stopped after step {results[^1].StepNumber}: no visible change for 3 steps (stall). {succeeded}/{total} succeeded.");
        else if (stoppedEarly)
            sb.AppendLine($"Stopped after step {results[^1].StepNumber} (stop_on_error=true). {succeeded}/{total} succeeded.");
        else
            sb.AppendLine($"Completed. {succeeded}/{total} succeeded.");

        return sb.ToString().TrimEnd();
    }

    // --- Types ---

    public sealed class ParsedStep
    {
        public string Action { get; }
        public bool IsUnknown { get; }
        private readonly JsonElement _raw;

        public ParsedStep(string action, JsonElement raw, bool isUnknown)
        {
            Action = action;
            _raw = raw;
            IsUnknown = isUnknown;
        }

        public string? GetString(string prop) =>
            _raw.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        public int? GetInt(string prop) =>
            _raw.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

        public double? GetDouble(string prop) =>
            _raw.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        public bool GetBool(string prop) =>
            _raw.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;

        public JsonElement? Get(string prop) =>
            _raw.TryGetProperty(prop, out var v) ? v : null;

        /// <summary>[x, y] style integer arrays; non-numeric entries are skipped.</summary>
        public int[]? GetIntArray(string prop) =>
            _raw.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetInt32()).ToArray()
                : null;

        /// <summary>Enum values go through the enum's own JSON converter (snake_case, case-insensitive).</summary>
        public TEnum GetEnum<TEnum>(string prop, TEnum fallback) where TEnum : struct, Enum =>
            _raw.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
                ? v.Deserialize<TEnum>()
                : fallback;
    }

    /// <param name="Refused">The step was refused before it did anything because the person has the desktop;
    /// the chain stops here.</param>
    /// <param name="WindowChanged">The click was not sent because another window came to the front; the chain stops here.</param>
    /// <param name="WaitFailed">A wait_for whose condition was not met or could not be checked; the chain stops here.</param>
    public sealed record StepResult(int StepNumber, bool Success, string Message, ActionEffect? Effect = null,
        bool Refused = false, bool WindowChanged = false, bool WaitFailed = false);
}
