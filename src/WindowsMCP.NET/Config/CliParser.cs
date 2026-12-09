namespace WindowsMcpNet.Config;

public sealed record CliOptions
{
    public string? Command { get; init; }
    public string? Transport { get; init; }
    public string? Host { get; init; }
    public int? Port { get; init; }
    public string? AdvertiseHost { get; init; }
    public string? ApiKey { get; init; }
    public string? CertPath { get; init; }
    public string? CertPassword { get; init; }
    public List<string> AllowIps { get; init; } = [];
    public string? LogLevel { get; init; }
    public bool ShowHelp { get; init; }
    public bool ShowVersion { get; init; }
    public bool NewKey { get; init; }
    public bool NewCert { get; init; }
    public bool NoControl { get; init; }
    public int? ControlIdleTimeout { get; init; }
    public bool NoOverlay { get; init; }

    /// <summary>
    /// Applies every option that was given on the command line on top of the loaded config.
    /// Options that were not passed leave the config value untouched. Passing --cert implies HTTPS.
    /// </summary>
    public void ApplyTo(AppConfig config)
    {
        if (Transport is not null) config.Transport = Transport;
        if (Host is not null) config.Host = Host;
        if (Port.HasValue) config.Port = Port.Value;
        if (AdvertiseHost is not null) config.AdvertiseHost = AdvertiseHost;
        if (ApiKey is not null) config.ApiKey = ApiKey;
        if (AllowIps.Count > 0) config.AllowedIps = AllowIps;
        if (LogLevel is not null) config.LogLevel = LogLevel;

        if (CertPath is not null)
        {
            config.Https.CertPath = CertPath;
            config.Https.Enabled = true;
        }
        if (CertPassword is not null) config.Https.CertPassword = CertPassword;

        if (NoControl) config.Control.Enabled = false;
        if (ControlIdleTimeout.HasValue) config.Control.IdleTimeoutSeconds = ControlIdleTimeout.Value;
        if (NoOverlay) config.Control.Overlay = false;
    }
}

public static class CliParser
{
    public static CliOptions Parse(string[] args)
    {
        string? command = null;
        string? transport = null;
        string? host = null;
        int? port = null;
        string? advertiseHost = null;
        string? apiKey = null;
        string? certPath = null;
        string? certPassword = null;
        var allowIps = new List<string>();
        string? logLevel = null;
        bool showHelp = false;
        bool showVersion = false;
        bool newKey = false;
        bool newCert = false;
        bool noControl = false;
        int? controlIdleTimeout = null;
        bool noOverlay = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "setup":
                case "info":
                    command = args[i];
                    break;
                case "--transport" when i + 1 < args.Length:
                    transport = args[++i];
                    break;
                case "--host" when i + 1 < args.Length:
                    host = args[++i];
                    break;
                case "--advertise-host" when i + 1 < args.Length:
                    advertiseHost = args[++i];
                    break;
                case "--port" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out var parsedPort))
                        port = parsedPort;
                    else
                        Console.Error.WriteLine($"Warning: Invalid port value '{args[i]}', ignoring.");
                    break;
                case "--api-key" when i + 1 < args.Length:
                    apiKey = args[++i];
                    break;
                case "--cert" when i + 1 < args.Length:
                    certPath = args[++i];
                    break;
                case "--cert-password" when i + 1 < args.Length:
                    certPassword = args[++i];
                    break;
                case "--allow-ip" when i + 1 < args.Length:
                    allowIps.Add(args[++i]);
                    break;
                case "--log-level" when i + 1 < args.Length:
                    logLevel = args[++i];
                    break;
                case "--help" or "-h":
                    showHelp = true;
                    break;
                case "--version" or "-v":
                    showVersion = true;
                    break;
                case "--new-key":
                    newKey = true;
                    break;
                case "--new-cert":
                    newCert = true;
                    break;
                case "--no-control":
                    noControl = true;
                    break;
                case "--control-idle-timeout" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out var idle) && idle >= 0)
                        controlIdleTimeout = idle;
                    else
                        Console.Error.WriteLine($"Warning: Invalid idle timeout '{args[i]}', ignoring.");
                    break;
                case "--no-overlay":
                    noOverlay = true;
                    break;
            }
        }

        return new CliOptions
        {
            Command = command,
            Transport = transport,
            Host = host,
            Port = port,
            AdvertiseHost = advertiseHost,
            ApiKey = apiKey,
            CertPath = certPath,
            CertPassword = certPassword,
            AllowIps = allowIps,
            LogLevel = logLevel,
            ShowHelp = showHelp,
            ShowVersion = showVersion,
            NewKey = newKey,
            NewCert = newCert,
            NoControl = noControl,
            ControlIdleTimeout = controlIdleTimeout,
            NoOverlay = noOverlay,
        };
    }

    public static void PrintHelp()
    {
        Console.Error.WriteLine("""
            WindowsMCP.NET — Windows Desktop Automation MCP Server

            Usage: WindowsMCP.NET.exe [command] [options]

            Commands:
              setup                         Run setup wizard
              info                          Show Claude Code config snippet

            Transport:
              --transport <stdio|http>      Transport mode (default: http)
              --host <host>                 Bind address (default: 0.0.0.0)
              --port <port>                 Port (default: 8000)
              --advertise-host <ip|host>    Address shown in the setup snippet
                                            (overrides auto-detection;
                                            alt: WMCP_ADVERTISE_HOST env)

            Security (HTTP mode):
              --api-key <key>               API key (alt: WMCP_API_KEY env)
              --cert <path>                 TLS certificate path (.pfx)
              --cert-password <pw>          Certificate password
              --allow-ip <ip>               Allowed IPs (repeatable)

            Control status (refuse AI actions while the user has the desktop):
              --no-control                  Switch it off (actions always run)
              --control-idle-timeout <s>    Seconds without user input before the
                                            AI may act again (default: 10)
              --no-overlay                  No "AI is controlling this PC" overlay

            Setup:
              --new-key                     Generate new API key (with setup)
              --new-cert                    Generate new certificate (with setup)

            General:
              --log-level <level>           Log level (default: Information)
              --version                     Show version
              --help                        Show help
            """);
    }
}
