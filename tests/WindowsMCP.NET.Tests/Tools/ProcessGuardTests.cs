using WindowsMcpNet.Tests.TestSupport;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

public class ProcessGuardTests
{
    [Theory]
    [InlineData(0, "Idle")]
    [InlineData(4, "System")]
    [InlineData(700, "csrss")]
    [InlineData(800, "wininit")]
    [InlineData(900, "winlogon")]
    [InlineData(1000, "lsass")]
    [InlineData(1100, "services")]
    [InlineData(1200, "LSASS")]
    public void IsProtected_CriticalSystemProcesses_ReturnsTrue(int pid, string name)
    {
        Assert.True(ProcessGuard.IsProtected(pid, name));
    }

    [Fact]
    public void IsProtected_OwnProcess_ReturnsTrue()
    {
        Assert.True(ProcessGuard.IsProtected(Environment.ProcessId, "anything"));
    }

    [Theory]
    [InlineData("notepad")]
    [InlineData("chrome")]
    [InlineData("powershell")]
    public void IsProtected_OrdinaryProcesses_ReturnsFalse(string name)
    {
        // Never a fixed pid: the test host itself is protected, and on CI it once ran as pid 4244.
        // Windows pids are multiples of 4, so this one belongs to no process — least of all the test host.
        var pid = Environment.ProcessId + 1;

        Assert.False(ProcessGuard.IsProtected(pid, name));
    }

    [Fact]
    public void ProcessKill_SystemPid_IsRefused()
    {
        var result = SystemTools.ProcessTool(ProcessMode.Kill, pid: 4, force: true);

        Assert.True(result.IsError);
        Assert.Contains("protected", result.Text(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProcessKill_OwnProcess_IsRefused()
    {
        var result = SystemTools.ProcessTool(ProcessMode.Kill, pid: Environment.ProcessId);

        Assert.True(result.IsError);
        Assert.Contains("protected", result.Text(), StringComparison.OrdinalIgnoreCase);
    }
}
