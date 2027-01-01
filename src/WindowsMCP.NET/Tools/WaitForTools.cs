using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using WindowsMcpNet.Models;
using WindowsMcpNet.Services;

namespace WindowsMcpNet.Tools;

[McpServerToolType]
public static class WaitForTools
{
    public const double MaxTimeoutSeconds = 300;

    // Not marked read-only although it changes nothing, for the same reason as InputTools.Wait: a client that runs
    // read-only calls in parallel would not wait before the next look.
    [McpServerTool(Name = "WaitFor", ReadOnly = false, Destructive = false, Idempotent = true)]
    [Description("Waits until a UI condition holds, checking on the server instead of repeated Screenshot/Observe calls, " +
                 "and returns as soon as it does. Conditions: " +
                 "text_exists / text_gone (text in the observed windows' texts, element names/values or titles; needs 'text'), " +
                 "element_exists / element_gone / element_enabled (an Observe element id, or part of an element's name; needs 'text'), " +
                 "focused_element (the focused element has that id or name part; needs 'text'), " +
                 "window_exists / window_gone / active_window (part of a top-level window title, desktop-wide; needs 'window'), " +
                 "changed (anything in the observed windows differs from the state at the call), " +
                 "idle (nothing in the observed windows changed for 'stable_for' seconds). " +
                 "Text matching ignores case. Text, element and change conditions read the windows of 'scope' like Observe does " +
                 "(foreground by default — use scope=process to keep watching one application while another comes to the front); " +
                 "window conditions read Win32 titles and also work while an application does not answer UI Automation. " +
                 "Met: 'Condition … met after Ns (k checks): …'; ids it names can be passed to Click/Type/Perform. " +
                 "Not met in time: the text starts with [TIMEOUT after Ns] and gives the last state seen, including windows that " +
                 "did not answer UI Automation.")]
    public static async Task<string> WaitFor(
        ObservationService observation,
        ObservationStore store,
        DesktopService desktop,
        [Description("What to wait for")] WaitCondition condition,
        [Description("Text, element id or element name part — for text_*, element_* and focused_element")] string? text = null,
        [Description("Part of a window title — for window_exists, window_gone and active_window")] string? window = null,
        [Description("Windows read by text, element, changed and idle conditions (as in Observe)")] ObserveScope scope = ObserveScope.Foreground,
        [Description("Process name, required when scope=process (e.g. 'notepad')")] string? process = null,
        [Description("Maximum wait in seconds (0-300, default 10)")] double timeout = 10,
        [Description("Pause between checks in seconds (0.1-5, default 0.5)")] double interval = 0.5,
        [Description("For idle: seconds without change (0.2-60, default 1)")] double stable_for = 1,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            var (_, result) = await Run(observation, store, desktop, condition, text, window, scope, process,
                timeout, interval, stable_for, progress, ct);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // client cancelled the request; the SDK reports it as cancelled, not as a tool error
        }
        catch (Exception ex)
        {
            return $"[ERROR] {ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>The wait itself, shared with the <c>wait_for</c> step of Perform: whether the condition was met, and the
    /// text that says so. Throws when it cannot be checked at all.</summary>
    internal static async Task<(bool Met, string Text)> Run(
        ObservationService observation, ObservationStore store, DesktopService desktop, WaitCondition condition,
        string? text, string? window, ObserveScope scope, string? process, double timeout, double interval, double stableFor,
        IProgress<ProgressNotificationValue>? progress, CancellationToken ct)
    {
        var limit = TimeSpan.FromSeconds(Math.Clamp(timeout, 0, MaxTimeoutSeconds));
        var pause = TimeSpan.FromSeconds(Math.Clamp(interval, 0.1, 5));
        var query = RequiredQuery(condition, text, window);
        var probe = CreateProbe(condition, query, observation, store, desktop, scope, process,
            TimeSpan.FromSeconds(Math.Clamp(stableFor, 0.2, 60)), ct, out var lastNote, out var clock);

        var outcome = await WaitRules.PollAsync(
            probe, limit, pause,
            () => clock.Elapsed,
            (d, token) => Task.Delay(d, token),
            (checks, elapsed) => progress?.Report(new ProgressNotificationValue
            {
                Progress = (float)Math.Min(elapsed.TotalSeconds, limit.TotalSeconds),
                Total = (float)limit.TotalSeconds,
                Message = $"check {checks}",
            }),
            ct);

        return (outcome.Met, Format(condition, outcome, limit, lastNote()));
    }

    /// <summary>The text the condition is about: 'window' for window conditions, 'text' for text/element ones,
    /// nothing for changed/idle. A missing one is an <see cref="ArgumentException"/>.</summary>
    internal static string RequiredQuery(WaitCondition condition, string? text, string? window)
    {
        if (WaitRules.UsesWindows(condition))
            return string.IsNullOrEmpty(window)
                ? throw new ArgumentException($"condition {Name(condition)} needs 'window' (part of a window title)")
                : window;
        if (WaitRules.UsesObservation(condition))
            return string.IsNullOrEmpty(text)
                ? throw new ArgumentException($"condition {Name(condition)} needs 'text'")
                : text;
        return "";
    }

    internal static string Format(WaitCondition condition, WaitOutcome outcome, TimeSpan limit, string? note)
    {
        var name = Name(condition);
        var tail = note is null ? "" : "\n" + note;
        return outcome.Met
            ? $"Condition {name} met after {WaitRules.Seconds(outcome.Elapsed)} ({Checks(outcome.Checks)}): {outcome.Detail}{tail}"
            : $"[TIMEOUT after {limit.TotalSeconds:0.#}s] Condition {name} not met ({Checks(outcome.Checks)}); last state: {outcome.Detail}{tail}";
    }

    private static string Checks(int n) => n == 1 ? "1 check" : $"{n} checks";

    private static string Name(WaitCondition condition) =>
        System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(condition.ToString());

    private static Func<WaitCheck> CreateProbe(
        WaitCondition condition, string query, ObservationService observation, ObservationStore store,
        DesktopService desktop, ObserveScope scope, string? process, TimeSpan stableFor, CancellationToken ct,
        out Func<string?> lastNote, out Stopwatch clock)
    {
        var watch = Stopwatch.StartNew();
        clock = watch;
        string? note = null;
        lastNote = () => note;

        if (WaitRules.UsesWindows(condition))
        {
            return () =>
            {
                var titles = desktop.ListWindows().Select(w => w.Title).ToList();
                return WaitRules.Check(condition, query, titles, desktop.GetForegroundWindow()?.Title);
            };
        }

        if (WaitRules.UsesObservation(condition))
        {
            return () =>
            {
                var obs = observation.Observe(scope, process, maxElements: 500, ct);
                store.Remember(obs); // ids named in the result can be acted on right away
                note = WaitRules.UnreadableNote(obs);
                return WaitRules.Check(condition, query, obs);
            };
        }

        if (condition == WaitCondition.Changed)
        {
            var start = observation.Signature(scope, process, ct);
            return () => observation.Signature(scope, process, ct) != start
                ? new WaitCheck(true, "the observed windows changed")
                : new WaitCheck(false, "unchanged");
        }

        var idle = new WaitRules.IdleTracker(stableFor);
        return () => idle.Update(observation.Signature(scope, process, ct), watch.Elapsed);
    }
}
