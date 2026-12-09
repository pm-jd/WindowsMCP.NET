using System.Runtime.InteropServices;

namespace WindowsMcpNet.Native;

/// <summary>
/// Builds and sends <c>SendInput</c> records. Shared by every tool that synthesises mouse or
/// keyboard input so the INPUT layout and the text-to-keystroke rules live in one place.
/// </summary>
/// <summary>The value every event the server sends carries in <c>dwExtraInfo</c> ("WMCP"), so the low-level
/// hooks tell the server's own input apart from the person's.</summary>
internal static class InputTag
{
    public const nuint Value = 0x574D4350;
}

internal static class InputFactory
{
    private const ushort VK_TAB = 0x09;
    private const ushort VK_RETURN = 0x0D;
    private const ushort VK_SHIFT = 0x10;
    private const ushort VK_END = 0x23;
    private const ushort VK_HOME = 0x24;
    private const ushort VK_DELETE = 0x2E;

    public static INPUT Mouse(uint flags) => new()
    {
        Type = User32.INPUT_MOUSE,
        U = new INPUT_UNION { mi = new MOUSEINPUT { dwFlags = flags, dwExtraInfo = InputTag.Value } },
    };

    /// <param name="extended">Mark the key as one of the extended keys (Home, End, Delete, arrows, … of the
    /// navigation block), so it is not taken for its number-pad twin.</param>
    public static INPUT Key(ushort vk, bool keyUp, bool extended = false) => new()
    {
        Type = User32.INPUT_KEYBOARD,
        U = new INPUT_UNION
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                wScan = 0,
                dwFlags = (keyUp ? User32.KEYEVENTF_KEYUP : 0) | (extended ? User32.KEYEVENTF_EXTENDEDKEY : 0),
                dwExtraInfo = InputTag.Value,
            },
        },
    };

    public static INPUT UnicodeKey(char ch, bool keyUp) => new()
    {
        Type = User32.INPUT_KEYBOARD,
        U = new INPUT_UNION
        {
            ki = new KEYBDINPUT
            {
                wVk = 0,
                wScan = ch,
                dwFlags = User32.KEYEVENTF_UNICODE | (keyUp ? User32.KEYEVENTF_KEYUP : 0),
                dwExtraInfo = InputTag.Value,
            },
        },
    };

    /// <summary>
    /// Text to keystrokes: printable characters as Unicode events (layout independent);
    /// '\n' becomes an Enter keystroke and '\t' a Tab keystroke, because most controls ignore
    /// a raw U+000A/U+0009 Unicode event; '\r' is dropped so CRLF yields a single Enter.
    /// </summary>
    public static INPUT[] BuildTextInputs(string text)
    {
        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\r':
                    continue;
                case '\n':
                    inputs.Add(Key(VK_RETURN, keyUp: false));
                    inputs.Add(Key(VK_RETURN, keyUp: true));
                    break;
                case '\t':
                    inputs.Add(Key(VK_TAB, keyUp: false));
                    inputs.Add(Key(VK_TAB, keyUp: true));
                    break;
                default:
                    inputs.Add(UnicodeKey(ch, keyUp: false));
                    inputs.Add(UnicodeKey(ch, keyUp: true));
                    break;
            }
        }
        return inputs.ToArray();
    }

    /// <summary>Sends the batch; returns how many events <c>SendInput</c> inserted (fewer than given when the
    /// input is blocked, e.g. by UIPI, or there is no interactive desktop).</summary>
    public static uint Send(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return 0;
        return User32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    /// <summary>A shortcut as one batch: every key down in order, then every key up in reverse order.</summary>
    public static INPUT[] BuildShortcutInputs(ushort[] vkCodes)
    {
        var inputs = new INPUT[vkCodes.Length * 2];
        var idx = 0;
        foreach (var vk in vkCodes)
            inputs[idx++] = Key(vk, keyUp: false);
        for (var i = vkCodes.Length - 1; i >= 0; i--)
            inputs[idx++] = Key(vkCodes[i], keyUp: true);
        return inputs;
    }

    /// <summary>
    /// The keys of a <see cref="BuildShortcutInputs"/> batch that are still held down after only
    /// <paramref name="sent"/> of its events were inserted, in release order (last pressed first).
    /// </summary>
    public static ushort[] KeysStillDown(ushort[] vkCodes, uint sent)
    {
        var downs = (int)Math.Min(sent, (uint)vkCodes.Length);
        var ups = (int)Math.Max(0, (long)sent - vkCodes.Length); // ups release from the last key backwards
        return vkCodes[..Math.Max(0, downs - ups)].Reverse().ToArray();
    }

    public static void Click(uint downFlag, uint upFlag) => Send(Mouse(downFlag), Mouse(upFlag));

    /// <summary>Moves the cursor and performs a single left click in one atomic <c>SendInput</c> batch —
    /// the common case of <c>InputTools.Click</c>'s mouse path and the pattern-fallback click in
    /// <c>ActionExecutor</c>.</summary>
    public static void LeftClickAt(int x, int y)
    {
        User32.SetCursorPos(x, y);
        Click(User32.MOUSEEVENTF_LEFTDOWN, User32.MOUSEEVENTF_LEFTUP);
    }

    /// <summary>
    /// Home, Shift+End, Delete — the "clear" sent before typing when <c>clear</c> is requested. Not Ctrl+A:
    /// many applications (data grids among them) take Ctrl+A as "select all records". In a multi-line field
    /// this clears only the line the caret is on.
    /// </summary>
    public static INPUT[] BuildClearLineInputs() =>
    [
        Key(VK_HOME, keyUp: false, extended: true),
        Key(VK_HOME, keyUp: true, extended: true),
        Key(VK_SHIFT, keyUp: false),
        Key(VK_END, keyUp: false, extended: true),
        Key(VK_END, keyUp: true, extended: true),
        Key(VK_SHIFT, keyUp: true),
        Key(VK_DELETE, keyUp: false, extended: true),
        Key(VK_DELETE, keyUp: true, extended: true),
    ];

    public static void ClearLine() => Send(BuildClearLineInputs());

    /// <summary>A single Enter keystroke — sent after typing when <c>press_enter</c> is requested.</summary>
    public static void PressEnter() => Send(Key(VK_RETURN, keyUp: false), Key(VK_RETURN, keyUp: true));
}
