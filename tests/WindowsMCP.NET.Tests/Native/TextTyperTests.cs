using System.Drawing;
using WindowsMcpNet.Native;
using Xunit;

namespace WindowsMcpNet.Tests.Native;

public class TextTyperTests
{
    /// <summary>A keyboard whose focus can change while the input sent before is being processed.</summary>
    private sealed class FakeKeyboard : ITextKeyboard
    {
        public List<string> Log { get; } = [];
        public string? Foreground { get; set; } = "Notepad";
        public string? AtPoint { get; set; }
        public string? FocusClass { get; set; } = TextTyper.EditorClass;
        public string? FocusAfterPause { get; set; }
        public bool Accepts { get; set; } = true;

        public string? ForegroundClass => Foreground;
        public string? TopLevelClassAt(Point p) => AtPoint;
        public (nint Window, string? Class) Focus => (7, FocusClass);
        public void ClearLine() => Log.Add("clear");
        public void Keys(string text) => Log.Add($"keys:{text}");
        public void PressEnter() => Log.Add("enter");

        public void Pause(TimeSpan time)
        {
            Log.Add("pause");
            FocusClass = FocusAfterPause ?? FocusClass;
        }

        public bool Insert(nint window, string text)
        {
            Log.Add($"insert@{window}:{text}");
            return Accepts;
        }
    }

    [Fact]
    public void OtherApplications_GetKeys_WithoutAnyPause()
    {
        var k = new FakeKeyboard { Foreground = "Chrome_WidgetWin_1", FocusClass = "Chrome_WidgetWin_1" };
        TextTyper.Type(k, "a b\n", clear: true, pressEnter: true, clicked: null);
        Assert.Equal(["clear", "keys:a b\n", "enter"], k.Log);
    }

    [Fact]
    public void NotepadEditor_GetsTheTextInOnePiece()
    {
        var k = new FakeKeyboard();
        TextTyper.Type(k, "Messung eins\nWert 42", clear: false, pressEnter: false, clicked: null);
        Assert.Equal(["pause", "insert@7:Messung eins\nWert 42"], k.Log);
    }

    /// <summary>Once the editor has the focus, Windows names the editor itself as the foreground window (measured).</summary>
    [Fact]
    public void EditorAsForegroundWindow_IsNotepadToo()
    {
        var k = new FakeKeyboard { Foreground = TextTyper.EditorClass };
        TextTyper.Type(k, "x", clear: false, pressEnter: false, clicked: null);
        Assert.Equal(["pause", "insert@7:x"], k.Log);
    }

    /// <summary>The message overtakes keys still in the input queue, so the pause lies between them.</summary>
    [Fact]
    public void NotepadEditor_ClearsBeforeThePause_AndPressesEnterAfterTheText()
    {
        var k = new FakeKeyboard();
        TextTyper.Type(k, "x", clear: true, pressEnter: true, clicked: null);
        Assert.Equal(["clear", "pause", "insert@7:x", "enter"], k.Log);
    }

    /// <summary>The click that brings Notepad to the front has not been processed yet.</summary>
    [Fact]
    public void ClickIntoNotepadBehindAnotherWindow_WaitsForTheFocus()
    {
        var k = new FakeKeyboard { Foreground = "Progman", FocusClass = "SysListView32", AtPoint = "Notepad", FocusAfterPause = TextTyper.EditorClass };
        TextTyper.Type(k, "x", clear: false, pressEnter: false, clicked: new Point(5, 5));
        Assert.Equal(["pause", "insert@7:x"], k.Log);
    }

    /// <summary>A shortcut just before opened the "Save as" dialog: its file name field takes keys.</summary>
    [Fact]
    public void FocusElsewhereAfterThePause_GetsKeys()
    {
        var k = new FakeKeyboard { FocusAfterPause = "Edit" };
        TextTyper.Type(k, @"C:\a.txt", clear: false, pressEnter: true, clicked: null);
        Assert.Equal(["pause", @"keys:C:\a.txt", "enter"], k.Log);
    }

    [Fact]
    public void CarriageReturns_AreDroppedLikeOnTheKeyPath()
    {
        var k = new FakeKeyboard();
        TextTyper.Type(k, "a\r\nb", clear: false, pressEnter: false, clicked: null);
        Assert.Equal(["pause", "insert@7:a\nb"], k.Log);
    }

    /// <summary>The text may have arrived although no answer came: it is never typed a second time.</summary>
    [Fact]
    public void NoAnswerFromTheEditor_IsAnError_AndNothingMoreIsSent()
    {
        var k = new FakeKeyboard { Accepts = false };
        var ex = Assert.Throws<InvalidOperationException>(() => TextTyper.Type(k, "x", clear: false, pressEnter: true, clicked: null));
        Assert.Contains("check what it shows", ex.Message);
        Assert.Equal(["pause", "insert@7:x"], k.Log);
    }

    [Fact]
    public void EmptyText_IsNotInserted()
    {
        var k = new FakeKeyboard();
        TextTyper.Type(k, "", clear: true, pressEnter: false, clicked: null);
        Assert.Equal(["clear"], k.Log);
    }
}
