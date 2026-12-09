using WindowsMcpNet.Native;
using Xunit;

namespace WindowsMcpNet.Tests.Native;

public class InputTagTests
{
    [Fact]
    public void Tag_SpellsWmcp() => Assert.Equal((nuint)0x574D4350, InputTag.Value);

    [Fact]
    public void EveryBuilder_TagsItsEvents()
    {
        Assert.Equal(InputTag.Value, InputFactory.Mouse(0).U.mi.dwExtraInfo);
        Assert.Equal(InputTag.Value, InputFactory.Key(0x41, false).U.ki.dwExtraInfo);
        Assert.Equal(InputTag.Value, InputFactory.UnicodeKey('a', false).U.ki.dwExtraInfo);
        Assert.All(InputFactory.BuildTextInputs("a\n\t"), i => Assert.Equal(InputTag.Value, i.U.ki.dwExtraInfo));
        Assert.All(InputFactory.BuildShortcutInputs([0x11, 0x43]), i => Assert.Equal(InputTag.Value, i.U.ki.dwExtraInfo));
    }
}
