using System.Drawing;
using System.Text.Json;
using WindowsMcpNet.Models;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Services;

/// <summary>
/// <see cref="ObservationFormatter"/> is a pure function over synthetic <see cref="Observation"/>
/// instances — no UIA involved — so the markdown/JSON shapes from the design spec and task brief are
/// exercised here without a desktop session.
/// </summary>
public class ObservationFormatterTests
{
    private static readonly ObservationTimings Timings = new(WalkMs: 10, HitMs: 5, TotalMs: 15);
    private static readonly ElementLocator Locator = new("app.exe", "MainWin", []);

    private static ObservedWindow Window(
        string title, string className = "MainWin", string process = "app.exe", int pid = 100,
        bool foreground = false, bool modal = false, int x = 0, int y = 0, int w = 800, int h = 600) =>
        new(1, title, className, process, pid, foreground, modal, new Rectangle(x, y, w, h));

    private static ObservedElement Element(
        string id, string type, string name, string? label = null, string? panel = null,
        string? window = null, string? value = null, string? toggle = null, bool selected = false,
        string? expand = null, bool enabled = true, int x = 0, int y = 0, int w = 10, int h = 10) =>
        new(id, type, name, label, panel, window, value, toggle, selected, expand, enabled,
            new Rectangle(x, y, w, h), Locator);

    private static Observation MakeObservation(
        IReadOnlyList<ObservedWindow> windows, IReadOnlyList<ObservedElement> elements,
        string? focusId = null, IReadOnlyList<string>? texts = null, string signature = "abcd1234",
        bool truncated = false) =>
        new(windows, focusId, elements, texts ?? [], signature, truncated, Timings);

    [Fact]
    public void Markdown_ElementLine_Format()
    {
        var windows = new[] { Window("Main") };
        var elements = new[] { Element("e7q2k", "RadioButton", "20x", panel: "Nosepiece") };
        var observation = MakeObservation(windows, elements);

        var markdown = ObservationFormatter.ToMarkdown(observation);

        Assert.Contains("e7q2k  RadioButton '20x'  @Nosepiece", markdown.Split('\n'));
    }

    [Fact]
    public void Markdown_DisabledAndValue()
    {
        var windows = new[] { Window("Main") };
        var elements = new[] { Element("e1a2b", "Edit", "Focus Axis", value: "90,000", enabled: false) };
        var observation = MakeObservation(windows, elements);

        var markdown = ObservationFormatter.ToMarkdown(observation);

        Assert.Contains("value=90,000", markdown);
        Assert.Contains("disabled", markdown);
    }

    [Fact]
    public void Markdown_NonAsciiNames()
    {
        var windows = new[] { Window("Main") };
        var elements = new[]
        {
            Element("e1", "Button", "Schließen"),
            Element("e2", "Button", ""),
            Element("e3", "Button", "Scale (µm/px)"),
        };
        var observation = MakeObservation(windows, elements);

        var markdown = ObservationFormatter.ToMarkdown(observation);

        Assert.Contains("Schließen", markdown);
        Assert.Contains("", markdown);
        Assert.Contains("Scale (µm/px)", markdown);
    }

    [Fact]
    public void Markdown_Footer_Truncated()
    {
        var windows = new[] { Window("Main") };
        var observation = MakeObservation(windows, [], truncated: true);

        var markdown = ObservationFormatter.ToMarkdown(observation);

        Assert.EndsWith("· truncated", markdown);
    }

    // --- the truncation footer says how much is missing (AF5) ----------------------------------------

    private static Observation Truncated(int listed, int omitted) =>
        MakeObservation([Window("Main")],
            [.. Enumerable.Range(0, listed).Select(i => Element($"e{i:000}", "Button", $"B{i}"))],
            truncated: true) with { Omitted = omitted };

    [Fact]
    public void Markdown_Footer_ElementsCutByMaxElements_SaysHowManyMore_AndTheLimit()
    {
        // A real MCS program screen: 282 actionable elements, observed with max_elements=150 (the
        // default at the time of the acceptance; it is 300 now).
        var markdown = ObservationFormatter.ToMarkdown(Truncated(listed: 150, omitted: 132));

        Assert.EndsWith(
            "\nsignature abcd1234 · 150 elements · 15 ms · truncated: 132 more elements (max_elements=150)", markdown);
    }

    [Fact]
    public void Markdown_Footer_TruncatedForAnotherReason_KeepsThePlainWord()
    {
        // Time budget or the texts cap: no elements are known to be missing.
        var markdown = ObservationFormatter.ToMarkdown(Truncated(listed: 3, omitted: 0));

        Assert.EndsWith("\nsignature abcd1234 · 3 elements · 15 ms · truncated", markdown);
    }

    [Fact]
    public void Json_Omitted_StandsNextToTruncated()
    {
        var cut = JsonOf(Truncated(listed: 150, omitted: 132));
        Assert.True(cut.GetProperty("truncated").GetBoolean());
        Assert.Equal(132, cut.GetProperty("omitted").GetInt32());

        var complete = JsonOf(MakeObservation([Window("Main")], [Element("e1", "Button", "Open")]));
        Assert.False(complete.GetProperty("truncated").GetBoolean());
        Assert.Equal(0, complete.GetProperty("omitted").GetInt32());
    }

    [Fact]
    public void Json_OmitsDefaults()
    {
        var windows = new[] { Window("Main") };
        var elements = new[]
        {
            Element("e1", "Button", "Enabled", x: 1, y: 2, w: 3, h: 4),
            Element("e2", "Button", "Disabled", enabled: false),
        };
        var observation = MakeObservation(windows, elements);

        var envelope = ObservationFormatter.ToJsonEnvelope(observation);
        var json = ToolHelpers.JsonResult(envelope).StructuredContent!.Value;
        var elementsJson = json.GetProperty("elements");

        Assert.False(elementsJson[0].TryGetProperty("enabled", out _));
        Assert.True(elementsJson[1].TryGetProperty("enabled", out var enabledProp));
        Assert.False(enabledProp.GetBoolean());

        var rect = elementsJson[0].GetProperty("rect");
        Assert.Equal(JsonValueKind.Array, rect.ValueKind);
        Assert.Equal(4, rect.GetArrayLength());
        Assert.Equal(1, rect[0].GetInt32());
        Assert.Equal(2, rect[1].GetInt32());
        Assert.Equal(3, rect[2].GetInt32());
        Assert.Equal(4, rect[3].GetInt32());
    }

    [Fact]
    public void Markdown_ExtendedId_KeepsSeparator()
    {
        var windows = new[] { Window("Main") };
        var elements = new[] { Element("e1a2b3c", "RadioButton", "20x") };
        var observation = MakeObservation(windows, elements);

        var markdown = ObservationFormatter.ToMarkdown(observation);
        var line = Assert.Single(markdown.Split('\n'), l => l.Contains("RadioButton '20x'", StringComparison.Ordinal));

        Assert.StartsWith("e1a2b3c  RadioButton", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_EmptyValue_Rendered()
    {
        var windows = new[] { Window("Main") };
        var elements = new[] { Element("e1", "Edit", "Field", value: "") };
        var observation = MakeObservation(windows, elements);

        var markdown = ObservationFormatter.ToMarkdown(observation);
        Assert.Contains("value=", markdown);

        var envelope = ObservationFormatter.ToJsonEnvelope(observation);
        var json = ToolHelpers.JsonResult(envelope).StructuredContent!.Value;
        var elementJson = json.GetProperty("elements")[0];

        Assert.True(elementJson.TryGetProperty("value", out var valueProp));
        Assert.Equal("", valueProp.GetString());
    }

    // --- display limits and escaping (F6, F7) ------------------------------------------------------

    private static JsonElement JsonOf(Observation observation) =>
        ToolHelpers.JsonResult(ObservationFormatter.ToJsonEnvelope(observation)).StructuredContent!.Value;

    [Theory]
    [InlineData("short", 10, "short")]
    [InlineData("exactly10!", 10, "exactly10!")]
    [InlineData("exactly10!+", 10, "exactly10!…(+1 chars)")]
    [InlineData("", 10, "")]
    public void Clip_KeepsUpToMax_ThenAppendsTheRemainderCount(string input, int max, string expected) =>
        Assert.Equal(expected, ObservationFormatter.Clip(input, max));

    [Fact]
    public void Clip_DoesNotSplitASurrogatePair()
    {
        var input = "ab😀cd"; // the emoji is two UTF-16 chars at index 2 and 3

        Assert.Equal("ab…(+4 chars)", ObservationFormatter.Clip(input, 3));
        Assert.Equal("ab😀…(+2 chars)", ObservationFormatter.Clip(input, 4));
    }

    [Theory]
    [InlineData("a\nb", @"a\nb")]
    [InlineData("a\r\nb", @"a\r\nb")]
    [InlineData("a\tb", @"a\tb")]
    [InlineData("a\u2028b\u0085c\u0007d", @"a\u2028b\u0085c\u0007d")]
    [InlineData(@"C:\new\table", @"C:\new\table")] // ordinary text, backslashes included, is left alone
    public void EscapeControl_RendersControlCharactersAsEscapes(string input, string expected) =>
        Assert.Equal(expected, ObservationFormatter.EscapeControl(input));

    [Fact]
    public void Markdown_ControlCharactersAnywhere_NeverBreakTheOneLinePerElementLayout()
    {
        var windows = new[] { Window("Main\nwindow") };
        var elements = new[]
        {
            Element("e1aaa", "Edit", "na\nme", label: "la\tbel", panel: "pa\r\nnel", value: "line 1\r\nline 2\tend"),
            Element("e2bbb", "Button", "OK"),
        };
        var observation = MakeObservation(windows, elements, texts: ["first\nsecond", "plain"]);

        var lines = ObservationFormatter.ToMarkdown(observation).Split('\n');

        // heading, blank, two element lines, blank, texts, footer — nothing else.
        Assert.Equal(7, lines.Length);
        Assert.Equal(@"## Main\nwindow  (app.exe, pid 100)", lines[0]);
        Assert.Equal(@"e1aaa  Edit 'na\nme'  label='la\tbel'  @pa\r\nnel  value=line 1\r\nline 2\tend", lines[2]);
        Assert.Equal("e2bbb  Button 'OK'", lines[3]);
        Assert.Equal(@"texts: first\nsecond · plain", lines[5]);
        Assert.DoesNotContain(lines, l => l.Contains('\r') || l.Contains('\t'));
    }

    [Fact]
    public void Json_KeepsRealControlCharacters()
    {
        var windows = new[] { Window("Main") };
        var elements = new[] { Element("e1", "Edit", "na\nme", label: "la\tbel", value: "line 1\r\nline 2") };
        var json = JsonOf(MakeObservation(windows, elements, texts: ["first\nsecond"]));

        var element = json.GetProperty("elements")[0];
        Assert.Equal("na\nme", element.GetProperty("name").GetString());
        Assert.Equal("la\tbel", element.GetProperty("label").GetString());
        Assert.Equal("line 1\r\nline 2", element.GetProperty("value").GetString());
        Assert.Equal("first\nsecond", json.GetProperty("texts")[0].GetString());
    }

    [Fact]
    public void Value_LongerThan200_IsTruncatedInMarkdownAndJson()
    {
        var value = new string('a', 200) + new string('b', 4800);
        var windows = new[] { Window("Main") };
        var observation = MakeObservation(windows, [Element("e1", "Document", "Editor", value: value)]);
        var expected = new string('a', 200) + "…(+4800 chars)";

        var markdown = ObservationFormatter.ToMarkdown(observation);
        var line = Assert.Single(markdown.Split('\n'), l => l.StartsWith("e1 ", StringComparison.Ordinal));
        Assert.Equal($"e1     Document 'Editor'  value={expected}", line);

        Assert.Equal(expected, JsonOf(observation).GetProperty("elements")[0].GetProperty("value").GetString());
    }

    [Fact]
    public void Value_OfExactly200_IsNotTruncated()
    {
        var value = new string('a', 200);
        var observation = MakeObservation([Window("Main")], [Element("e1", "Edit", "Field", value: value)]);

        Assert.Contains($"value={value}", ObservationFormatter.ToMarkdown(observation).Split('\n')[2], StringComparison.Ordinal);
        Assert.DoesNotContain("…", ObservationFormatter.ToMarkdown(observation), StringComparison.Ordinal);
        Assert.Equal(value, JsonOf(observation).GetProperty("elements")[0].GetProperty("value").GetString());
    }

    [Fact]
    public void NamesLabelsPanelsAndTexts_LongerThan120_AreTruncatedInMarkdownAndJson()
    {
        string Long(char c) => new string(c, 120) + "tail";
        string Clipped(char c) => new string(c, 120) + "…(+4 chars)";
        var windows = new[] { Window("Main") };
        var elements = new[] { Element("e1", "Edit", Long('n'), label: Long('l'), panel: Long('p')) };
        var observation = MakeObservation(windows, elements, texts: [Long('t'), "short"]);

        var lines = ObservationFormatter.ToMarkdown(observation).Split('\n');
        Assert.Equal($"e1     Edit '{Clipped('n')}'  label='{Clipped('l')}'  @{Clipped('p')}", lines[2]);
        Assert.Equal($"texts: {Clipped('t')} · short", lines[4]);

        var json = JsonOf(observation);
        var element = json.GetProperty("elements")[0];
        Assert.Equal(Clipped('n'), element.GetProperty("name").GetString());
        Assert.Equal(Clipped('l'), element.GetProperty("label").GetString());
        Assert.Equal(Clipped('p'), element.GetProperty("panel").GetString());
        Assert.Equal(Clipped('t'), json.GetProperty("texts")[0].GetString());
        Assert.Equal("short", json.GetProperty("texts")[1].GetString());
    }

    [Fact]
    public void Markdown_EmptyName_IsRenderedAsEmptyQuotes()
    {
        var observation = MakeObservation([Window("Main")], [Element("e1abc", "Edit", "", label: "Serial number")]);

        var markdown = ObservationFormatter.ToMarkdown(observation);

        Assert.Contains("e1abc  Edit ''  label='Serial number'", markdown.Split('\n'));
    }

    // --- unreadable windows (AF2): an observation is never silently empty ----------------------------

    private const string UnreadableNote =
        " window(s) did not answer UI Automation — an earlier action may still be running (for example a modal " +
        "dialog opened by Invoke). Use Screenshot and keyboard/coordinates until it is closed.";

    [Fact]
    public void Markdown_UnreadableWindows_AreNamedInTheirHeading_AndExplainedInOneLineBeforeTheFooter()
    {
        var windows = new[]
        {
            Window("Öffnen", foreground: true, modal: true) with { Unreadable = true },
            Window("MCS - service") with { Unreadable = true },
        };
        var observation = MakeObservation(windows, [], texts: []);

        var lines = ObservationFormatter.ToMarkdown(observation).Split('\n');

        Assert.Equal(
        [
            "## Öffnen  (app.exe, pid 100) · foreground · modal · unreadable",
            "",
            "## MCS - service  (app.exe, pid 100) · unreadable",
            "",
            "2" + UnreadableNote,
            "signature abcd1234 · 0 elements · 15 ms",
        ], lines);
    }

    [Fact]
    public void Markdown_UnreadableNote_ComesAfterTheTexts_AndCountsOnlyUnreadableWindows()
    {
        var windows = new[] { Window("Tool"), Window("Main") with { Unreadable = true } };
        var elements = new[] { Element("e1", "Button", "Close", window: "Tool") };
        var observation = MakeObservation(windows, elements, texts: ["Ready"]);

        var lines = ObservationFormatter.ToMarkdown(observation).Split('\n');

        Assert.Equal(["texts: Ready", "1" + UnreadableNote, "signature abcd1234 · 1 elements · 15 ms"], lines[^3..]);
        Assert.Contains("## Tool  (app.exe, pid 100)", lines); // the readable window is not marked
    }

    [Fact]
    public void Markdown_WithoutUnreadableWindows_HasNoSuchLine()
    {
        var observation = MakeObservation([Window("Main")], [Element("e1", "Button", "Open")]);

        Assert.DoesNotContain("did not answer", ObservationFormatter.ToMarkdown(observation), StringComparison.Ordinal);
    }

    [Fact]
    public void Json_UnreadableWindow_IsFlagged_ReadableOnesCarryNoSuchField()
    {
        var windows = new[] { Window("Tool"), Window("Main") with { Unreadable = true } };
        var json = JsonOf(MakeObservation(windows, []));

        var windowsJson = json.GetProperty("windows");
        Assert.False(windowsJson[0].TryGetProperty("unreadable", out _));
        Assert.True(windowsJson[1].GetProperty("unreadable").GetBoolean());
        Assert.Equal("Main", windowsJson[1].GetProperty("title").GetString());
    }

    [Fact]
    public void MinimizedWindow_IsMarked_InMarkdownAndJson()
    {
        var observation = MakeObservation([Window("Tool") with { Minimized = true }, Window("Main")], []);

        Assert.Contains("## Tool  (app.exe, pid 100) · minimized\n", ObservationFormatter.ToMarkdown(observation));
        var windows = JsonOf(observation).GetProperty("windows");
        Assert.True(windows[0].GetProperty("minimized").GetBoolean());
        Assert.False(windows[1].TryGetProperty("minimized", out _));
    }

    [Fact]
    public void Markdown_ElementsAreNeverListedUnderAMinimizedWindow()
    {
        var windows = new[]
        {
            Window("Doc", pid: 1) with { Minimized = true }, // same title as the shown one
            Window("Doc", pid: 2),
            Window("Main", pid: 3),
            Window("Editor", pid: 4) with { Minimized = true }, // at the bottom, below the main window
        };
        var elements = new[] { Element("e1", "Button", "Save") with { Window = "Doc" }, Element("e2", "Button", "Open") };

        var blocks = ObservationFormatter.ToMarkdown(MakeObservation(windows, elements)).Split("## ");

        Assert.Contains("'Save'", blocks.Single(b => b.Contains("pid 2)")));
        Assert.Contains("'Open'", blocks.Single(b => b.Contains("pid 3)")));
    }

    [Fact]
    public void Markdown_WindowWithoutElements_IsLeftOutOnlyWhenUntitledNotForegroundAndReadable()
    {
        var windows = new[]
        {
            Window(""),                                   // noise: a menu's untitled helper window -> left out
            Window("", pid: 2, foreground: true),         // untitled but foreground -> kept
            Window("", pid: 3) with { Unreadable = true }, // untitled but unreadable -> kept
            Window("Tooltip host", pid: 4),               // titled -> kept
            Window("Main", pid: 5),
        };
        var elements = new[] { Element("e1", "Button", "Open") }; // in the last (main) window
        var observation = MakeObservation(windows, elements, focusId: "e1");

        var lines = ObservationFormatter.ToMarkdown(observation).Split('\n');

        Assert.Equal(
        [
            "##   (app.exe, pid 2) · foreground",
            "focus: e1", // under the first heading that is rendered
            "",
            "##   (app.exe, pid 3) · unreadable",
            "",
            "## Tooltip host  (app.exe, pid 4)",
            "",
            "## Main  (app.exe, pid 5)",
            "",
            "e1     Button 'Open'",
            "",
            "1" + UnreadableNote,
            "signature abcd1234 · 1 elements · 15 ms",
        ], lines);
    }

    [Fact]
    public void Json_KeepsEveryWindow_AlsoTheOnesTheMarkdownLeavesOut()
    {
        var windows = new[] { Window(""), Window("Main") };
        var json = JsonOf(MakeObservation(windows, [Element("e1", "Button", "Open")]));

        Assert.Equal(2, json.GetProperty("windows").GetArrayLength());
    }

    [Fact]
    public void Markdown_GroupsByWindow_EachElementOnce()
    {
        // Two windows with the same (empty) title, as the spike saw for untitled popups: an
        // element whose Window matches must land in the FIRST such window, never rendered twice.
        // The second untitled window ends up without any element and is left out (AF2).
        var windows = new[]
        {
            Window("FileDropDown"),
            Window(""),
            Window(""),
            Window("MCS - service", foreground: true)
        };
        var elements = new[]
        {
            Element("e1", "MenuItem", "Save", window: "FileDropDown"),
            Element("e2", "MenuItem", "Untitled", window: ""),
            Element("e3", "Button", "Open") // Window == null -> last window
        };
        var observation = MakeObservation(windows, elements, focusId: "e3");

        var markdown = ObservationFormatter.ToMarkdown(observation);
        var lines = markdown.Split('\n');
        var headingIndices = Enumerable.Range(0, lines.Length)
            .Where(i => lines[i].StartsWith("## ", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(3, headingIndices.Count);

        var saveIndex = Array.FindIndex(lines, l => l.Contains("Save", StringComparison.Ordinal));
        var untitledIndex = Assert.Single(lines, l => l.Contains("Untitled", StringComparison.Ordinal));
        var openIndex = Array.FindIndex(lines, l => l.Contains("Open", StringComparison.Ordinal));

        Assert.Equal(headingIndices[0], NearestHeadingIndex(saveIndex));
        Assert.Equal(headingIndices[1], NearestHeadingIndex(Array.IndexOf(lines, untitledIndex)));
        Assert.Equal(headingIndices[2], NearestHeadingIndex(openIndex));

        Assert.Equal("focus: e3", lines[headingIndices[0] + 1]);
        Assert.Equal(1, lines.Count(l => l.StartsWith("focus:", StringComparison.Ordinal)));
        return;

        int NearestHeadingIndex(int lineIndex) => headingIndices.Last(h => h <= lineIndex);
    }
}
