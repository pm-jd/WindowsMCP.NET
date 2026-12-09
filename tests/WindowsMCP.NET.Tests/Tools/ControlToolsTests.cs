using System.Text.Json;
using WindowsMcpNet.Config;
using WindowsMcpNet.Services;
using WindowsMcpNet.Tests.TestSupport;
using WindowsMcpNet.Tools;
using Xunit;

namespace WindowsMcpNet.Tests.Tools;

public class ControlToolsTests
{
    private sealed class FakeClock { public TimeSpan Now = TimeSpan.FromSeconds(100); }

    private static (ControlGuard Guard, FakeClock Clock) Active()
    {
        var clock = new FakeClock();
        var guard = new ControlGuard(new ControlConfig(), () => clock.Now);
        guard.SetHooksRunning(true, null);
        return (guard, clock);
    }

    [Fact]
    public void Markdown_WhileTheAiActs()
    {
        var (guard, clock) = Active();
        guard.Enter();
        clock.Now += TimeSpan.FromSeconds(4);
        Assert.Equal("owner: ai (since 4 s) · user idle — · wait 0 s · idle timeout 10 s · auto-release 60 s · guard active",
            ControlTools.ControlStatus(guard).Text());
    }

    [Fact]
    public void Markdown_WhileTheUserHasTheDesktop()
    {
        var (guard, clock) = Active();
        guard.OnUserButtonKeyOrWheel();
        clock.Now += TimeSpan.FromSeconds(3);
        Assert.StartsWith("owner: user (since 3 s) · user idle 3 s · wait 7 s", ControlTools.ControlStatus(guard).Text());
    }

    [Fact]
    public void Release_FreesControl()
    {
        var (guard, _) = Active();
        guard.Enter();
        var text = ControlTools.ControlStatus(guard, release: true).Text();
        Assert.StartsWith("Released.\nowner: free", text);
        Assert.Equal(ControlOwner.Free, guard.Snapshot().Owner);
    }

    [Fact]
    public void Json_HasTheDocumentedFields()
    {
        var (guard, _) = Active();
        guard.Enter();
        using var doc = JsonDocument.Parse(ControlTools.ControlStatus(guard, format: OutputFormat.Json).Text());
        var root = doc.RootElement;
        Assert.Equal("ai", root.GetProperty("owner").GetString());
        Assert.Equal(0, root.GetProperty("since_seconds").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("user_idle_seconds").ValueKind);
        Assert.Equal(0, root.GetProperty("wait_seconds").GetInt32());
        Assert.Equal(10, root.GetProperty("idle_timeout_seconds").GetInt32());
        Assert.Equal(60, root.GetProperty("auto_release_seconds").GetInt32());
        Assert.True(root.GetProperty("enabled").GetBoolean());
        Assert.True(root.GetProperty("active").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("inactive_reason").ValueKind);
        Assert.False(root.GetProperty("released").GetBoolean());
    }

    [Fact]
    public void GuardOff_SaysWhy()
        => Assert.EndsWith("guard off: switched off in the configuration", ControlTools.ControlStatus(ControlGuard.Off).Text());

    [Fact]
    public void Config_IsClamped()
    {
        var guard = new ControlGuard(new ControlConfig { IdleTimeoutSeconds = 5000, AutoReleaseSeconds = 1 });
        Assert.Equal(600, guard.IdleTimeoutSeconds);
        Assert.Equal(5, guard.AutoReleaseSeconds);
    }
}
