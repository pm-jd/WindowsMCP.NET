using WindowsMcpNet.Native;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

public class InputBuildersTests
{
    private const ushort VkReturn = 0x0D;
    private const ushort VkTab = 0x09;

    [Fact]
    public void BuildTextInputs_Newline_BecomesEnterKeystroke()
    {
        var inputs = InputFactory.BuildTextInputs("a\nb");

        Assert.Equal(6, inputs.Length);
        Assert.Equal('a', (char)inputs[0].U.ki.wScan);
        Assert.Equal(VkReturn, inputs[2].U.ki.wVk);
        Assert.Equal(0u, inputs[2].U.ki.dwFlags & User32.KEYEVENTF_UNICODE);
        Assert.Equal(VkReturn, inputs[3].U.ki.wVk);
        Assert.NotEqual(0u, inputs[3].U.ki.dwFlags & User32.KEYEVENTF_KEYUP);
        Assert.Equal('b', (char)inputs[4].U.ki.wScan);
    }

    [Fact]
    public void BuildTextInputs_CrLf_IsSingleEnter()
    {
        var inputs = InputFactory.BuildTextInputs("\r\n");

        Assert.Equal(2, inputs.Length);
        Assert.All(inputs, i => Assert.Equal(VkReturn, i.U.ki.wVk));
    }

    [Fact]
    public void BuildClearLineInputs_IsHomeShiftEndDelete_WithoutCtrlA()
    {
        const ushort vkShift = 0x10, vkEnd = 0x23, vkHome = 0x24, vkDelete = 0x2E, vkControl = 0x11, vkA = 0x41;

        var inputs = InputFactory.BuildClearLineInputs();

        Assert.Equal(
            new (ushort Vk, bool Up)[]
            {
                (vkHome, false), (vkHome, true),
                (vkShift, false), (vkEnd, false), (vkEnd, true), (vkShift, true),
                (vkDelete, false), (vkDelete, true),
            },
            inputs.Select(i => (i.U.ki.wVk, (i.U.ki.dwFlags & User32.KEYEVENTF_KEYUP) != 0)).ToArray());
        Assert.DoesNotContain(inputs, i => i.U.ki.wVk is vkControl or vkA);
        // Navigation-block keys are sent as extended keys, so with NumLock on they are not read as number-pad digits.
        Assert.All(inputs.Where(i => i.U.ki.wVk != vkShift),
            i => Assert.NotEqual(0u, i.U.ki.dwFlags & User32.KEYEVENTF_EXTENDEDKEY));
    }

    [Fact]
    public void BuildShortcutInputs_PressesInOrderAndReleasesInReverse()
    {
        var inputs = InputFactory.BuildShortcutInputs([0x11, 0x10, 0x53]);

        Assert.Equal(
            new (ushort, bool)[] { (0x11, false), (0x10, false), (0x53, false), (0x53, true), (0x10, true), (0x11, true) },
            inputs.Select(i => (i.U.ki.wVk, (i.U.ki.dwFlags & User32.KEYEVENTF_KEYUP) != 0)).ToArray());
    }

    [Theory]
    [InlineData(0u, new ushort[0])]                      // nothing inserted: nothing pressed
    [InlineData(1u, new ushort[] { 0x11 })]              // ctrl down only
    [InlineData(3u, new ushort[] { 0x53, 0x10, 0x11 })]  // all down, none up: release last pressed first
    [InlineData(4u, new ushort[] { 0x10, 0x11 })]        // s released
    [InlineData(5u, new ushort[] { 0x11 })]              // s and shift released
    [InlineData(6u, new ushort[0])]                      // complete
    public void KeysStillDown_AfterPartialSend_AreTheKeysWhoseUpWasNotSent(uint sent, ushort[] expected)
    {
        Assert.Equal(expected, InputFactory.KeysStillDown([0x11, 0x10, 0x53], sent));
    }

    [Fact]
    public void BuildTextInputs_Tab_BecomesTabKeystroke()
    {
        var inputs = InputFactory.BuildTextInputs("\t");

        Assert.Equal(2, inputs.Length);
        Assert.Equal(VkTab, inputs[0].U.ki.wVk);
    }

    [Theory]
    [InlineData("ctrl+c", new ushort[] { 0x11, 0x43 })]
    [InlineData("ctrl+shift+s", new ushort[] { 0x11, 0x10, 0x53 })]
    [InlineData("alt+f4", new ushort[] { 0x12, 0x73 })]
    [InlineData("ctrl++", new ushort[] { 0x11, 0xBB })]
    [InlineData("ctrl+plus", new ushort[] { 0x11, 0xBB })]
    [InlineData("ctrl+-", new ushort[] { 0x11, 0xBD })]
    [InlineData("win+printscreen", new ushort[] { 0x5B, 0x2C })]
    [InlineData("ctrl+numpad1", new ushort[] { 0x11, 0x61 })]
    [InlineData("shift+F12", new ushort[] { 0x10, 0x7B })]
    public void ParseShortcut_MapsNamesAndSymbols(string shortcut, ushort[] expected)
    {
        Assert.Equal(expected, InputTools.ParseShortcut(shortcut));
    }

    [Theory]
    [InlineData("ctrl+bogus")]
    [InlineData("")]
    [InlineData("+")]
    public void ParseShortcut_UnknownKey_Throws(string shortcut)
    {
        Assert.Throws<ArgumentException>(() => InputTools.ParseShortcut(shortcut));
    }
}
