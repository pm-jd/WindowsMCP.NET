using System.Text.Json;
using WindowsMcpNet.Config;
using Xunit;

namespace WindowsMcpNet.Tests.Config;

public class AppConfigTests
{
    [Fact]
    public void DefaultConfig_HasExpectedValues()
    {
        var config = new AppConfig();

        Assert.Equal("http", config.Transport);
        Assert.Equal("0.0.0.0", config.Host);
        Assert.Equal(8000, config.Port);
        Assert.Null(config.ApiKey);
        Assert.False(config.Https.Enabled);
        Assert.Empty(config.AllowedIps);
        Assert.True(config.Control.Enabled);
        Assert.Equal(10, config.Control.IdleTimeoutSeconds);
        Assert.Equal(60, config.Control.AutoReleaseSeconds);
        Assert.True(config.Control.Overlay);
        Assert.False(config.Control.OverlayExcludeFromCapture);
    }

    [Fact]
    public void OverlayExcludeFromCapture_MissingInAnOldConfig_IsFalse_AndRoundTrips()
    {
        var old = JsonSerializer.Deserialize(
            """{"control":{"enabled":true,"idleTimeoutSeconds":10,"autoReleaseSeconds":60,"overlay":true}}""",
            AppConfigJsonContext.Default.AppConfig)!;
        Assert.False(old.Control.OverlayExcludeFromCapture);

        var json = JsonSerializer.Serialize(new AppConfig { Control = { OverlayExcludeFromCapture = true } },
            AppConfigJsonContext.Default.AppConfig);
        Assert.Contains("\"overlayExcludeFromCapture\": true", json);
        Assert.True(JsonSerializer.Deserialize(json, AppConfigJsonContext.Default.AppConfig)!.Control.OverlayExcludeFromCapture);
    }

    [Fact]
    public void ControlSection_RoundTrips_AndMissingSectionKeepsDefaults()
    {
        var config = new AppConfig { Control = { Enabled = false, IdleTimeoutSeconds = 5, Overlay = false } };
        var json = JsonSerializer.Serialize(config, AppConfigJsonContext.Default.AppConfig);
        Assert.Contains("\"control\"", json);
        Assert.Contains("\"idleTimeoutSeconds\": 5", json);
        var back = JsonSerializer.Deserialize(json, AppConfigJsonContext.Default.AppConfig)!;
        Assert.False(back.Control.Enabled);
        Assert.Equal(5, back.Control.IdleTimeoutSeconds);
        Assert.Equal(60, back.Control.AutoReleaseSeconds);
        Assert.False(back.Control.Overlay);

        var old = JsonSerializer.Deserialize("""{"transport":"stdio"}""", AppConfigJsonContext.Default.AppConfig)!;
        Assert.True(old.Control.Enabled);
        Assert.Equal(10, old.Control.IdleTimeoutSeconds);
    }

    [Fact]
    public void Config_SerializesAndDeserializes()
    {
        var config = new AppConfig
        {
            Transport = "stdio",
            Port = 9000,
            ApiKey = "wmcp_testkey123"
        };

        var json = JsonSerializer.Serialize(config, AppConfigJsonContext.Default.AppConfig);
        var deserialized = JsonSerializer.Deserialize(json, AppConfigJsonContext.Default.AppConfig);

        Assert.NotNull(deserialized);
        Assert.Equal("stdio", deserialized.Transport);
        Assert.Equal(9000, deserialized.Port);
        Assert.Equal("wmcp_testkey123", deserialized.ApiKey);
    }
}

public class ConfigManagerTests
{
    [Fact]
    public void LoadConfig_ReturnsDefault_WhenFileNotExists()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);
        try
        {
            var manager = new ConfigManager(tempDir);
            var config = manager.Load();

            Assert.Equal("http", config.Transport);
            Assert.Equal(8000, config.Port);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTrips()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);
        try
        {
            var manager = new ConfigManager(tempDir);
            var config = new AppConfig
            {
                Port = 9999,
                ApiKey = "wmcp_test",
                Control = { IdleTimeoutSeconds = 7, OverlayExcludeFromCapture = true },
            };
            manager.Save(config);

            var loaded = manager.Load();
            Assert.Equal(9999, loaded.Port);
            Assert.Equal("wmcp_test", loaded.ApiKey);
            Assert.Equal(7, loaded.Control.IdleTimeoutSeconds);
            Assert.True(loaded.Control.OverlayExcludeFromCapture);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}
