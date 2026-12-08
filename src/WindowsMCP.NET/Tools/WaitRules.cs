using WindowsMcpNet.Models;

namespace WindowsMcpNet.Tools;

/// <summary>The result of checking a <see cref="WaitCondition"/> once: whether it holds, and what was seen.</summary>
public readonly record struct WaitCheck(bool Met, string Detail);

/// <summary>How a wait ended.</summary>
public sealed record WaitOutcome(bool Met, TimeSpan Elapsed, int Checks, string Detail);

/// <summary>
/// Pure rules of the WaitFor tool: what each condition means on an <see cref="Observation"/> or a list of
/// window titles, the polling loop, and the "idle" rule. No UI Automation here, so every rule is unit-tested.
/// Matching is a case-insensitive substring match; an element also matches by its exact id.
/// </summary>
public static class WaitRules
{
    /// <summary>Conditions read from <see cref="Observation"/> (texts, elements, focus) — they depend on
    /// <c>scope</c> and on UI Automation answering.</summary>
    public static bool UsesObservation(WaitCondition c) => c is WaitCondition.TextExists or WaitCondition.TextGone
        or WaitCondition.ElementExists or WaitCondition.ElementGone or WaitCondition.ElementEnabled or WaitCondition.FocusedElement;

    /// <summary>Conditions read from Win32 window titles — desktop-wide, and they work while an application does
    /// not answer UI Automation.</summary>
    public static bool UsesWindows(WaitCondition c) =>
        c is WaitCondition.WindowExists or WaitCondition.WindowGone or WaitCondition.ActiveWindow;

    /// <summary>Checks a text or element condition against one observation. <paramref name="query"/> is the text
    /// (text_*), or an element id or name part (element_*, focused_element).</summary>
    public static WaitCheck Check(WaitCondition condition, string query, Observation obs)
    {
        var check = CheckReadable(condition, query, obs);
        // "Gone" cannot be told from a window that does not answer: its texts and elements are simply missing.
        if (check.Met && condition is WaitCondition.TextGone or WaitCondition.ElementGone && UnreadableNote(obs) is { } note)
            return new(false, $"cannot tell whether '{query}' is gone — {note}");
        return check;
    }

    private static WaitCheck CheckReadable(WaitCondition condition, string query, Observation obs) => condition switch
    {
        WaitCondition.TextExists => FindText(obs, query) is { } where
            ? new(true, $"'{query}' found in {where}")
            : new(false, $"'{query}' not found"),
        WaitCondition.TextGone => FindText(obs, query) is { } still
            ? new(false, $"'{query}' still in {still}")
            : new(true, $"'{query}' is gone"),
        WaitCondition.ElementExists => FindElement(obs, query) is { } e
            ? new(true, $"element {Describe(e)}")
            : new(false, $"no element matches '{query}'"),
        WaitCondition.ElementGone => FindElement(obs, query) is { } g
            ? new(false, $"element {Describe(g)} still there")
            : new(true, $"no element matches '{query}' any more"),
        WaitCondition.ElementEnabled => FindElement(obs, query) is { } en
            ? new(en.Enabled, $"element {Describe(en)} is {(en.Enabled ? "enabled" : "disabled")}")
            : new(false, $"no element matches '{query}'"),
        WaitCondition.FocusedElement => obs.Elements.FirstOrDefault(el => el.Id == obs.FocusId) is { } f
            ? new(Matches(f, query), $"focus is on {Describe(f)}")
            : new(false, "no listed element has the focus"),
        _ => throw new ArgumentOutOfRangeException(nameof(condition), condition, "not an observation condition"),
    };

    /// <summary>Checks a window condition against the visible top-level window titles and the foreground title.</summary>
    public static WaitCheck Check(WaitCondition condition, string query, IReadOnlyList<string> titles, string? foregroundTitle) =>
        condition switch
        {
            WaitCondition.WindowExists => titles.FirstOrDefault(t => Contains(t, query)) is { } w
                ? new(true, $"window '{w}'")
                : new(false, $"no window title contains '{query}'"),
            WaitCondition.WindowGone => titles.FirstOrDefault(t => Contains(t, query)) is { } s
                ? new(false, $"window '{s}' still open")
                : new(true, $"no window title contains '{query}' any more"),
            WaitCondition.ActiveWindow => new(foregroundTitle is not null && Contains(foregroundTitle, query),
                $"foreground window is '{foregroundTitle ?? "(none)"}'"),
            _ => throw new ArgumentOutOfRangeException(nameof(condition), condition, "not a window condition"),
        };

    /// <summary>Unreadable windows of an observation as a note, or null — a text/element condition cannot be met
    /// in a window that does not answer UI Automation, so the result says so instead of only "not found".</summary>
    public static string? UnreadableNote(Observation obs)
    {
        var titles = obs.Windows.Where(w => w.Unreadable).Select(w => $"'{w.Title}'").ToList();
        return titles.Count == 0
            ? null
            : $"unreadable (does not answer UI Automation, e.g. while a modal dialog is open): {string.Join(", ", titles)}";
    }

    /// <summary>
    /// Checks <paramref name="probe"/> until it is met or <paramref name="timeout"/> has passed. It is always checked
    /// at least once, and once more at the deadline when the last check came earlier; the pause between checks is
    /// <paramref name="interval"/>, shortened so the deadline is not overslept. A check that itself takes long is not
    /// cut off, so the whole wait may end up to one check later than the timeout.
    /// </summary>
    public static async Task<WaitOutcome> PollAsync(
        Func<WaitCheck> probe, TimeSpan timeout, TimeSpan interval,
        Func<TimeSpan> elapsed, Func<TimeSpan, CancellationToken, Task> delay,
        Action<int, TimeSpan>? onCheck, CancellationToken ct)
    {
        var checks = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var check = probe();
            checks++;
            var now = elapsed();
            onCheck?.Invoke(checks, now);
            if (check.Met)
                return new WaitOutcome(true, now, checks, check.Detail);
            if (now >= timeout)
                return new WaitOutcome(false, now, checks, check.Detail);

            var pause = interval < timeout - now ? interval : timeout - now;
            await delay(pause, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The "idle" rule: met once the signature has stayed the same for <paramref name="stableFor"/>.
    /// The first signature starts the clock; every change restarts it.</summary>
    public sealed class IdleTracker(TimeSpan stableFor)
    {
        private string? _signature;
        private TimeSpan _since;

        public WaitCheck Update(string signature, TimeSpan now)
        {
            if (signature != _signature)
            {
                _signature = signature;
                _since = now;
            }
            var stable = now - _since;
            return stable >= stableFor
                ? new(true, $"unchanged for {Seconds(stable)}")
                : new(false, $"last change {Seconds(stable)} ago");
        }
    }

    public static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s";

    private static string? FindText(Observation obs, string query)
    {
        if (obs.Texts.FirstOrDefault(t => Contains(t, query)) is { } text)
            return $"text '{text}'";
        if (obs.Elements.FirstOrDefault(e => Contains(e.Name, query) || Contains(e.Label, query) || Contains(e.Value, query)) is { } e)
            return $"element {Describe(e)}";
        if (obs.Windows.FirstOrDefault(w => Contains(w.Title, query)) is { } w)
            return $"window title '{w.Title}'";
        return null;
    }

    private static ObservedElement? FindElement(Observation obs, string query) =>
        obs.Elements.FirstOrDefault(e => e.Id == query) ?? obs.Elements.FirstOrDefault(e => Matches(e, query));

    private static bool Matches(ObservedElement e, string query) =>
        e.Id == query || Contains(e.Name, query) || Contains(e.Label, query);

    private static bool Contains(string? text, string query) =>
        text is not null && text.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static string Describe(ObservedElement e) =>
        $"{e.Id} {e.Type} '{(e.Name.Length > 0 ? e.Name : e.Label ?? "")}'";
}
