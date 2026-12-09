using System.Text.Json.Serialization;

namespace WindowsMcpNet.Config;

public sealed class AppConfig
{
    public string Transport { get; set; } = "http";
    public string Host { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 8000;
    public string? AdvertiseHost { get; set; }
    public string? ApiKey { get; set; }
    public HttpsConfig Https { get; set; } = new();
    public List<string> AllowedIps { get; set; } = [];
    public string LogLevel { get; set; } = "Information";
    public ControlConfig Control { get; set; } = new();
}

/// <summary>Control status: refuse AI actions while the person at the machine uses the desktop, and show an
/// overlay while the AI controls it.</summary>
public sealed class ControlConfig
{
    public bool Enabled { get; set; } = true;
    public int IdleTimeoutSeconds { get; set; } = 10;
    public int AutoReleaseSeconds { get; set; } = 60;
    public bool Overlay { get; set; } = true;

    /// <summary>Exclude the overlay from every screen capture (<c>WDA_EXCLUDEFROMCAPTURE</c>) instead of hiding it
    /// for each of the server's own captures. Then it is invisible through remote support too (TeamViewer, mirrored
    /// RDP, Teams sharing). Default false; a config.json without the field gives false.</summary>
    public bool OverlayExcludeFromCapture { get; set; }
}

public sealed class HttpsConfig
{
    public bool Enabled { get; set; }
    public string CertPath { get; set; } = "cert.pfx";
    public string? CertPassword { get; set; }
}

[JsonSerializable(typeof(AppConfig))]
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
public partial class AppConfigJsonContext : JsonSerializerContext;
