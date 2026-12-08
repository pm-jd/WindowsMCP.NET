using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

public class PowerShellOutputTests
{
    private const string Objs = """<Objs Version="1.1.0.1" xmlns="http://schemas.microsoft.com/powershell/2004/04">""";

    // Recorded from powershell.exe -NonInteractive -EncodedCommand with stderr redirected (PC-JANDIEROLF):
    // marker first, a line written straight to stderr, then progress, warning, error and verbose records.
    private const string Recorded =
        "#< CLIXML\r\n" +
        "plain err line\r\n" +
        Objs +
        """<Obj S="progress" RefId="0"><TN RefId="0"><T>System.Management.Automation.PSCustomObject</T><T>System.Object</T></TN><MS><I64 N="SourceId">1</I64><PR N="Record"><AV>Module werden für erstmalige Verwendung vorbereitet.</AV><AI>0</AI><Nil /><PI>-1</PI><PC>-1</PC><T>Completed</T><SR>-1</SR><SD> </SD></PR></MS></Obj>""" +
        """<S S="warning">achtung &lt;xml&gt; &amp; co</S>""" +
        """<S S="Error">Write-Error 'kaputt' : kaputt_x000D__x000A_</S>""" +
        """<S S="Error">    + CategoryInfo          : NotSpecified: (:) [Write-Error], WriteErrorException_x000D__x000A_</S>""" +
        """<S S="Error"> _x000D__x000A_</S>""" +
        """<S S="verbose">verb</S></Objs>""" + "\r\n";

    [Fact]
    public void CleanStderr_RecordedClixml_BecomesReadableText()
    {
        var result = PowerShellOutput.CleanStderr(Recorded);

        Assert.Equal(
            "plain err line\n" +
            "WARNING: achtung <xml> & co\n" +
            "Write-Error 'kaputt' : kaputt\n" +
            "    + CategoryInfo          : NotSpecified: (:) [Write-Error], WriteErrorException\n" +
            "\n" +
            "VERBOSE: verb",
            result);
    }

    [Fact]
    public void CleanStderr_ErrorEchoingTheScript_LeavesOutTheProgressPrefix()
    {
        // Measured: Write-Error at the top level quotes the whole script, the prefix line included.
        var stderr = "#< CLIXML\r\n" + Objs +
                     """<S S="Error">$ProgressPreference='SilentlyContinue'_x000D__x000A_</S>""" +
                     """<S S="Error">Write-Error 'broken'; 'done' : broken_x000D__x000A_</S></Objs>""";

        Assert.Equal("Write-Error 'broken'; 'done' : broken", PowerShellOutput.CleanStderr(stderr));
    }

    [Fact]
    public void CleanStderr_ProgressOnly_IsEmpty()
    {
        var stderr = "#< CLIXML\r\n" + Objs +
                     """<Obj S="progress" RefId="0"><MS><PR N="Record"><AV>Module werden für erstmalige Verwendung vorbereitet.</AV></PR></MS></Obj></Objs>""" + "\r\n";

        Assert.Equal("", PowerShellOutput.CleanStderr(stderr));
    }

    [Fact]
    public void CleanStderr_LinesBeforeTheMarker_AreKept()
    {
        var stderr = "first\r\nsecond\r\n#< CLIXML\r\n" + Objs + """<S S="Error">boom_x000D__x000A_</S></Objs>""";

        Assert.Equal("first\nsecond\nboom", PowerShellOutput.CleanStderr(stderr));
    }

    [Fact]
    public void CleanStderr_WithoutClixml_IsUnchangedButTrimmed()
    {
        Assert.Equal("native tool error\r\nline 2", PowerShellOutput.CleanStderr("native tool error\r\nline 2\r\n"));
    }

    [Fact]
    public void CleanStderr_CutSerializedLine_KeepsTheCompleteRecords()
    {
        // A line cut by the output budget: the complete record survives, the broken rest is dropped.
        var stderr = "#< CLIXML\n" + Objs + """<S S="Error">kept_x000D__x000A_</S><S S="Error">cut off he""";

        Assert.Equal("kept", PowerShellOutput.CleanStderr(stderr));
    }

    [Theory]
    [InlineData("Get-Date")]
    [InlineData("  Write-Output 'param(x)'")]
    public void PrepareCommand_PrefixesProgressSilencing(string command)
    {
        Assert.Equal("$ProgressPreference='SilentlyContinue'\n" + command, PowerShellOutput.PrepareCommand(command));
    }

    [Theory]
    [InlineData("using namespace System.Text\n[StringBuilder]::new()")]
    [InlineData("#Requires -Version 5\nGet-Date")]
    [InlineData("param($Name = 'x')\n$Name")]
    [InlineData("\n  [CmdletBinding()]\nparam()\n'x'")]
    public void PrepareCommand_StatementsThatMustComeFirst_LeaveTheScriptUnchanged(string command)
    {
        Assert.Equal(command, PowerShellOutput.PrepareCommand(command));
    }

    [Theory]
    [InlineData(100, 50, 1000, 100, 50)]       // both fit
    [InlineData(5000, 200, 1000, 800, 200)]    // short stderr is kept whole
    [InlineData(5000, 5000, 1000, 500, 500)]   // both long: stderr at most half
    [InlineData(100, 5000, 1000, 100, 900)]    // short stdout leaves the rest to stderr
    public void SplitBudget_KeepsTheTotalWithinTheLimit(long stdout, int stderr, int max, int expectedStdout, int expectedStderr)
    {
        var (o, e) = PowerShellOutput.SplitBudget(stdout, stderr, max);

        Assert.Equal(expectedStdout, o);
        Assert.Equal(expectedStderr, e);
    }
}
