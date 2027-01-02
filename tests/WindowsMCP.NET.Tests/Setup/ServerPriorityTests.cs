using System.Diagnostics;
using WindowsMcpNet.Setup;
using Xunit;

namespace WindowsMcpNet.Tests.Setup;

public class ServerPriorityTests
{
    [Theory]
    [InlineData("http", ProcessPriorityClass.BelowNormal, true)]
    [InlineData("http", ProcessPriorityClass.Normal, false)]
    [InlineData("http", ProcessPriorityClass.AboveNormal, false)]
    [InlineData("http", ProcessPriorityClass.High, false)]
    [InlineData("http", ProcessPriorityClass.Idle, false)]
    [InlineData("stdio", ProcessPriorityClass.BelowNormal, false)] // inherited from the client, its choice
    public void Only_the_scheduled_task_default_of_the_http_server_is_raised(
        string transport, ProcessPriorityClass current, bool expected) =>
        Assert.Equal(expected, ServerPriority.MustRaise(transport, current));
}
