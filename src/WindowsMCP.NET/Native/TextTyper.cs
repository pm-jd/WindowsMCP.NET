using System.Drawing;
using System.Runtime.InteropServices;

namespace WindowsMcpNet.Native;

/// <summary>What <see cref="TextTyper"/> needs from the desktop (fake in the tests).</summary>
internal interface ITextKeyboard
{
    /// <summary>Window class of the foreground window.</summary>
    string? ForegroundClass { get; }

    /// <summary>Window class of the top-level window at a screen point.</summary>
    string? TopLevelClassAt(Point p);

    /// <summary>The window with the keyboard focus and its class.</summary>
    (nint Window, string? Class) Focus { get; }

    void ClearLine();
    void Keys(string text);
    void PressEnter();
    void Pause(TimeSpan time);

    /// <summary>Inserts text at the caret of an edit window, in one piece; false when the window gave no answer.</summary>
    bool Insert(nint window, string text);
}

/// <summary>
/// Types text into whatever has the keyboard focus: as keystrokes, except into the editor of the Windows 11 Notepad.
/// Notepad falls behind for a moment after a space or Enter, and every Unicode keystroke that waits in its queue by
/// then arrives as the last character sent ("Messung eins⏎Wert 42" became "Messung ⏎22222222222", measured on Notepad
/// 11.2609). Pauses between words or characters (1 to 40 ms) did not cure it, real key codes lost Shift and the
/// order. So the text goes there as one <c>EM_REPLACESEL</c> message: same result as typing (replaces the selection,
/// can be undone), 4,000 characters in 9 ms.
/// </summary>
internal static class TextTyper
{
    public const string NotepadClass = "Notepad";
    public const string EditorClass = "RichEditD2DPT";

    /// <summary>A message overtakes input still in the queue: a click that moves the focus, the keys that clear the
    /// line, a shortcut just before. They get this long to take effect.</summary>
    private static readonly TimeSpan InputSettles = TimeSpan.FromMilliseconds(150);

    /// <param name="clicked">The point clicked just before to give the field the focus, if any: the window there may
    /// not be in front yet.</param>
    public static void Type(ITextKeyboard keyboard, string text, bool clear, bool pressEnter, Point? clicked)
    {
        if (clear)
            keyboard.ClearLine();

        if (text.Length > 0)
            TypeText(keyboard, text, clicked);

        if (pressEnter)
            keyboard.PressEnter();
    }

    private static void TypeText(ITextKeyboard keyboard, string text, Point? clicked)
    {
        var notepad = IsNotepad(keyboard.ForegroundClass)
            || (clicked is { } p && IsNotepad(keyboard.TopLevelClassAt(p)));
        if (notepad)
        {
            keyboard.Pause(InputSettles);
            var (window, focusClass) = keyboard.Focus;
            if (focusClass == EditorClass)
            {
                if (!keyboard.Insert(window, text.Replace("\r", "")))
                    throw new InvalidOperationException(
                        "the editor did not confirm the text — check what it shows before typing again");
                return;
            }
        }

        keyboard.Keys(text);
    }

    /// <summary>Its main window, or the editor in it: once that has the focus, Windows names it the foreground
    /// window.</summary>
    private static bool IsNotepad(string? windowClass) => windowClass is NotepadClass or EditorClass;
}

/// <summary>The real desktop.</summary>
internal sealed class TextKeyboard : ITextKeyboard
{
    private const uint EM_REPLACESEL = 0x00C2;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint InsertLimitMs = 5000;

    public static TextKeyboard Instance { get; } = new();

    public string? ForegroundClass => ClassOf(User32.GetForegroundWindow());

    public string? TopLevelClassAt(Point p) => ClassOf(WindowHit.TopLevelOf(WindowHit.WindowAt(p)));

    public (nint Window, string? Class) Focus
    {
        get
        {
            var thread = User32.GetWindowThreadProcessId(User32.GetForegroundWindow(), out _);
            var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
            return thread != 0 && User32.GetGUIThreadInfo(thread, ref info)
                ? (info.hwndFocus, ClassOf(info.hwndFocus))
                : (0, null);
        }
    }

    public void ClearLine() => InputFactory.ClearLine();
    public void Keys(string text) => InputFactory.Send(InputFactory.BuildTextInputs(text));
    public void PressEnter() => InputFactory.PressEnter();
    public void Pause(TimeSpan time) => Thread.Sleep(time);

    public bool Insert(nint window, string text) =>
        User32.SendMessageTimeoutW(window, EM_REPLACESEL, 1, text, SMTO_ABORTIFHUNG, InsertLimitMs, out _) != 0;

    private static string? ClassOf(nint window)
    {
        if (window == 0) return null;
        var buffer = new char[256];
        var length = User32.GetClassNameW(window, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : null;
    }
}
