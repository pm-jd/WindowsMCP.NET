using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

public class OutputCapTests
{
    // --- KeepHeadAndTail ---

    [Fact]
    public void KeepHeadAndTail_WithinBudget_ReturnsTextUnchanged()
    {
        Assert.Equal("0123456789", ToolHelpers.KeepHeadAndTail("0123456789", maxChars: 10));
    }

    [Fact]
    public void KeepHeadAndTail_OverBudget_KeepsBeginningAndEndWithCount()
    {
        var result = ToolHelpers.KeepHeadAndTail("AAAAA-middle-ZZZZZ", maxChars: 10);

        Assert.Equal("AAAAA\n[… 8 characters omitted …]\nZZZZZ", result);
    }

    [Fact]
    public void KeepHeadAndTail_NeverSplitsASurrogatePair()
    {
        // U+1F600 is two chars; the cut points fall inside the pairs at both ends.
        var text = "abcd\U0001F600" + new string('-', 20) + "\U0001F600wxyz";

        var result = ToolHelpers.KeepHeadAndTail(text, maxChars: 10);

        Assert.StartsWith("abcd\n", result);
        Assert.EndsWith("\nwxyz", result);
        Assert.Contains("[… 24 characters omitted …]", result);
    }

    [Fact]
    public void OmissionMarker_UsesInvariantThousandsSeparator()
    {
        Assert.Equal("\n[… 1,234,567 characters omitted …]\n", ToolHelpers.OmissionMarker(1_234_567));
    }

    // --- HeadTailBuffer ---

    [Fact]
    public void HeadTailBuffer_WithinBudget_KeepsEverything()
    {
        var buffer = new HeadTailBuffer(100);
        buffer.AppendLine("one");
        buffer.AppendLine("two");

        Assert.Equal("one\ntwo\n", buffer.ToString());
        Assert.Equal(8, buffer.TotalChars);
    }

    [Fact]
    public void HeadTailBuffer_LongStream_KeepsFirstAndLastLines()
    {
        var buffer = new HeadTailBuffer(40);
        buffer.AppendLine("FIRST");
        for (var i = 0; i < 10_000; i++)
            buffer.AppendLine($"line {i}");
        buffer.AppendLine("LAST ERROR");

        var result = buffer.ToString();

        Assert.StartsWith("FIRST\n", result);
        Assert.EndsWith("LAST ERROR\n", result);
        Assert.Contains("characters omitted", result);
        Assert.Contains(ToolHelpers.OmissionMarker(buffer.TotalChars - 40), result);
    }

    [Fact]
    public void HeadTailBuffer_SmallerBudgetWithoutDrops_StillKeepsTheEnd()
    {
        var buffer = new HeadTailBuffer(1000);
        buffer.AppendLine("BEGIN" + new string('.', 100) + "END");

        var result = buffer.ToString(20);

        Assert.StartsWith("BEGIN", result);
        Assert.EndsWith("END\n", result);
    }

    [Fact]
    public void HeadTailBuffer_SmallerBudgetAfterDrops_CountsAllOmittedChars()
    {
        var buffer = new HeadTailBuffer(100);
        for (var i = 0; i < 1000; i++)
            buffer.AppendLine("0123456789");

        var result = buffer.ToString(20);

        Assert.Contains(ToolHelpers.OmissionMarker(buffer.TotalChars - 20), result);
    }

    // --- PowerShell tool (live) ---

    [Fact]
    public async Task PowerShell_LargeOutput_KeepsBeginningAndEndWithinDefaultBudget()
    {
        var result = await SystemTools.PowerShell("'BEGIN' + ('x' * 100000); 'END'", timeout: 60, ct: TestContext.Current.CancellationToken);

        Assert.StartsWith("BEGIN", result);
        Assert.EndsWith("END", result);
        Assert.Contains("characters omitted", result);
        Assert.InRange(result.Length, 30_000, 30_100);
    }

    [Fact]
    public async Task PowerShell_MaxOutput_RaisesTheBudget()
    {
        var result = await SystemTools.PowerShell("'x' * 1200000", timeout: 60, max_output: 1_000_000,
            ct: TestContext.Current.CancellationToken);

        Assert.Contains("characters omitted", result);
        Assert.InRange(result.Length, 1_000_000, 1_000_100);
    }

    [Fact]
    public async Task PowerShell_ModuleAutoloadProgressAndErrors_ComeBackWithoutClixml()
    {
        // Write-Progress and the first use of a module write progress records; Write-Error/Write-Warning
        // records. None of them may surface as CLIXML.
        var result = await SystemTools.PowerShell(
            "Write-Progress -Activity 'busy'; Get-FileHash -LiteralPath $env:ComSpec | Out-Null; Write-Warning 'careful'; Write-Error 'broken'; 'done'",
            timeout: 60, ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain("CLIXML", result);
        Assert.DoesNotContain("<Objs", result);
        Assert.StartsWith("done", result);
        Assert.Contains("[stderr]", result);
        Assert.Contains("WARNING: careful", result);
        Assert.Contains("broken", result);
    }
}
