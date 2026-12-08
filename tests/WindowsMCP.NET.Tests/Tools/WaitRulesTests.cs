using System.Drawing;
using WindowsMcpNet.Models;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

public class WaitRulesTests
{
    private static readonly ElementLocator Locator = new("app.exe", "MainWin", [new LocatorStep("Button", "ok", 0)]);

    private static ObservedElement Element(string id, string name, bool enabled = true, string? value = null, string? label = null) =>
        new(id, "Button", name, label, null, null, value, null, false, null, enabled, new Rectangle(0, 0, 10, 10), Locator);

    private static Observation Obs(IReadOnlyList<ObservedElement>? elements = null, IReadOnlyList<string>? texts = null,
        string? focus = null, bool unreadable = false, string title = "Main") =>
        new([new ObservedWindow(1, title, "MainWin", "app.exe", 100, true, false, new Rectangle(0, 0, 800, 600)) { Unreadable = unreadable }],
            focus, elements ?? [], texts ?? [], "sig", false, new ObservationTimings(1, 1, 2));

    // --- text ---

    [Theory]
    [InlineData("gespeichert")]        // a plain text, case ignored
    [InlineData("Speichern")]          // an element name
    [InlineData("42,5")]               // an element value
    [InlineData("Main")]               // the window title
    public void TextExists_LooksInTextsElementsAndTitles(string query)
    {
        var obs = Obs([Element("e1", "Speichern", value: "42,5 kg")], ["Datensatz Gespeichert"]);

        Assert.True(WaitRules.Check(WaitCondition.TextExists, query, obs).Met);
        Assert.False(WaitRules.Check(WaitCondition.TextGone, query, obs).Met);
    }

    [Fact]
    public void TextGone_WhenTheTextIsMissing_IsMet()
    {
        var check = WaitRules.Check(WaitCondition.TextGone, "Bitte warten", Obs(texts: ["Fertig"]));

        Assert.True(check.Met);
        Assert.Contains("gone", check.Detail);
    }

    [Theory]
    [InlineData(WaitCondition.TextGone)]
    [InlineData(WaitCondition.ElementGone)]
    public void Gone_InAnUnreadableWindow_IsNotMet(WaitCondition condition)
    {
        // An unreadable window lists no texts or elements: "missing" says nothing about "gone".
        var check = WaitRules.Check(condition, "Bitte warten", Obs(unreadable: true));

        Assert.False(check.Met);
        Assert.Contains("unreadable", check.Detail);
    }

    // --- elements ---

    [Fact]
    public void ElementExists_ByIdOrNamePart()
    {
        var obs = Obs([Element("abc12", "Übernehmen")]);

        Assert.True(WaitRules.Check(WaitCondition.ElementExists, "abc12", obs).Met);
        Assert.True(WaitRules.Check(WaitCondition.ElementExists, "überneh", obs).Met);
        Assert.False(WaitRules.Check(WaitCondition.ElementExists, "Abbrechen", obs).Met);
        Assert.True(WaitRules.Check(WaitCondition.ElementGone, "Abbrechen", obs).Met);
    }

    [Fact]
    public void ElementExists_PrefersTheExactIdOverANameMatch()
    {
        // "ok" is part of the first element's name, but the second element's id.
        var obs = Obs([Element("x1", "Look"), Element("ok", "Bestätigen")]);

        Assert.Contains("ok Button 'Bestätigen'", WaitRules.Check(WaitCondition.ElementExists, "ok", obs).Detail);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ElementEnabled_FollowsTheElementsState(bool enabled, bool met)
    {
        var check = WaitRules.Check(WaitCondition.ElementEnabled, "e1", Obs([Element("e1", "OK", enabled)]));

        Assert.Equal(met, check.Met);
        Assert.Contains(enabled ? "enabled" : "disabled", check.Detail);
    }

    [Fact]
    public void FocusedElement_MatchesTheFocusedElementOnly()
    {
        var obs = Obs([Element("e1", "Name"), Element("e2", "Ort")], focus: "e2");

        Assert.True(WaitRules.Check(WaitCondition.FocusedElement, "ort", obs).Met);
        Assert.False(WaitRules.Check(WaitCondition.FocusedElement, "Name", obs).Met);
        Assert.False(WaitRules.Check(WaitCondition.FocusedElement, "Name", Obs([Element("e1", "Name")])).Met);
    }

    [Fact]
    public void UnreadableNote_NamesTheWindows()
    {
        Assert.Null(WaitRules.UnreadableNote(Obs()));
        Assert.Contains("'MCS'", WaitRules.UnreadableNote(Obs(unreadable: true, title: "MCS")));
    }

    // --- windows ---

    [Fact]
    public void WindowConditions_UseTitlesAndForeground()
    {
        string[] titles = ["MCS - Programm", "Speichern unter"];

        Assert.True(WaitRules.Check(WaitCondition.WindowExists, "speichern", titles, "MCS - Programm").Met);
        Assert.False(WaitRules.Check(WaitCondition.WindowGone, "speichern", titles, "MCS - Programm").Met);
        Assert.True(WaitRules.Check(WaitCondition.WindowGone, "Fehler", titles, "MCS - Programm").Met);
        Assert.True(WaitRules.Check(WaitCondition.ActiveWindow, "mcs", titles, "MCS - Programm").Met);
        Assert.False(WaitRules.Check(WaitCondition.ActiveWindow, "Speichern", titles, "MCS - Programm").Met);
        Assert.False(WaitRules.Check(WaitCondition.ActiveWindow, "MCS", titles, null).Met);
    }

    // --- idle ---

    [Fact]
    public void IdleTracker_NeedsTheSignatureStableForTheWholePeriod()
    {
        var idle = new WaitRules.IdleTracker(TimeSpan.FromSeconds(1));

        Assert.False(idle.Update("a", TimeSpan.FromSeconds(0)).Met);
        Assert.False(idle.Update("a", TimeSpan.FromSeconds(0.5)).Met);
        Assert.False(idle.Update("b", TimeSpan.FromSeconds(1.2)).Met);   // a change restarts the clock
        Assert.False(idle.Update("b", TimeSpan.FromSeconds(2.0)).Met);
        Assert.True(idle.Update("b", TimeSpan.FromSeconds(2.2)).Met);
    }

    // --- polling loop ---

    private sealed class FakeClock
    {
        public TimeSpan Now;
        public readonly List<TimeSpan> Pauses = [];
        public TimeSpan Elapsed() => Now;
        public Task Delay(TimeSpan d, CancellationToken _) { Pauses.Add(d); Now += d; return Task.CompletedTask; }
    }

    [Fact]
    public async Task PollAsync_MetOnThirdCheck_StopsThere()
    {
        var clock = new FakeClock();
        var calls = 0;

        var outcome = await WaitRules.PollAsync(() => new WaitCheck(++calls == 3, $"call {calls}"),
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(0.5), clock.Elapsed, clock.Delay, null, TestContext.Current.CancellationToken);

        Assert.True(outcome.Met);
        Assert.Equal(3, outcome.Checks);
        Assert.Equal("call 3", outcome.Detail);
        Assert.Equal(TimeSpan.FromSeconds(1), outcome.Elapsed);
    }

    [Fact]
    public async Task PollAsync_NeverMet_ChecksOnceMoreAtTheDeadlineWithoutOversleeping()
    {
        var clock = new FakeClock();

        var outcome = await WaitRules.PollAsync(() => new WaitCheck(false, "no"),
            TimeSpan.FromSeconds(1.2), TimeSpan.FromSeconds(0.5), clock.Elapsed, clock.Delay, null, TestContext.Current.CancellationToken);

        Assert.False(outcome.Met);
        Assert.Equal(4, outcome.Checks);                                   // at 0, 0.5, 1.0 and 1.2 s
        Assert.Equal(TimeSpan.FromSeconds(0.2), clock.Pauses[^1]);
        Assert.Equal(TimeSpan.FromSeconds(1.2), outcome.Elapsed);
    }

    [Fact]
    public async Task PollAsync_ZeroTimeout_ChecksExactlyOnce()
    {
        var clock = new FakeClock();
        var calls = 0;

        var outcome = await WaitRules.PollAsync(() => new WaitCheck(false, $"{++calls}"),
            TimeSpan.Zero, TimeSpan.FromSeconds(0.5), clock.Elapsed, clock.Delay, null, TestContext.Current.CancellationToken);

        Assert.False(outcome.Met);
        Assert.Equal(1, calls);
        Assert.Empty(clock.Pauses);
    }

    [Fact]
    public async Task PollAsync_ReportsEveryCheck()
    {
        var clock = new FakeClock();
        var reported = new List<int>();

        await WaitRules.PollAsync(() => new WaitCheck(false, ""), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.5),
            clock.Elapsed, clock.Delay, (n, _) => reported.Add(n), TestContext.Current.CancellationToken);

        Assert.Equal([1, 2, 3], reported);
    }

    // --- tool: arguments and result text ---

    [Theory]
    [InlineData(WaitCondition.TextExists, "x", null, "x")]
    [InlineData(WaitCondition.WindowGone, null, "Dialog", "Dialog")]
    [InlineData(WaitCondition.Idle, null, null, "")]
    [InlineData(WaitCondition.Changed, "ignored", "ignored", "")]
    public void RequiredQuery_TakesTheParameterTheConditionNeeds(WaitCondition c, string? text, string? window, string expected)
    {
        Assert.Equal(expected, WaitForTools.RequiredQuery(c, text, window));
    }

    [Theory]
    [InlineData(WaitCondition.ElementEnabled, "needs 'text'")]
    [InlineData(WaitCondition.ActiveWindow, "needs 'window'")]
    public void RequiredQuery_MissingParameter_Throws(WaitCondition c, string message)
    {
        var ex = Assert.Throws<ArgumentException>(() => WaitForTools.RequiredQuery(c, null, null));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void Format_MetAndTimeout()
    {
        var met = WaitForTools.Format(WaitCondition.TextExists, new WaitOutcome(true, TimeSpan.FromSeconds(1.25), 3, "'x' found"), TimeSpan.FromSeconds(10), null);
        var timeout = WaitForTools.Format(WaitCondition.ElementEnabled, new WaitOutcome(false, TimeSpan.FromSeconds(10.1), 21, "element e1 is disabled"),
            TimeSpan.FromSeconds(10), "unreadable …: 'MCS'");

        Assert.Equal("Condition text_exists met after 1.3s (3 checks): 'x' found", met);
        Assert.Equal("[TIMEOUT after 10s] Condition element_enabled not met (21 checks); last state: element e1 is disabled\nunreadable …: 'MCS'", timeout);
    }

    [Fact]
    public async Task WaitFor_WindowGone_ForATitleNobodyHas_IsMetAtOnce()
    {
        var result = await WaitForTools.WaitFor(null!, null!, new WindowsMcpNet.Services.DesktopService(
                Microsoft.Extensions.Logging.Abstractions.NullLogger<WindowsMcpNet.Services.DesktopService>.Instance),
            WaitCondition.WindowGone, window: "no window has this title 7f3a", timeout: 2,
            ct: TestContext.Current.CancellationToken);

        Assert.StartsWith("Condition window_gone met after", result);
        Assert.Contains("(1 check)", result);
    }
}
