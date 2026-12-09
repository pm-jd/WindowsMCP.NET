using System.ComponentModel;
using System.Globalization;
using System.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WindowsMcpNet.Services;

namespace WindowsMcpNet.Tools;

[McpServerToolType]
public static class ControlTools
{
    [McpServerTool(Name = "ControlStatus", ReadOnly = false, Idempotent = true)]
    [Description("Who has the desktop: free, ai (an acting tool ran within the auto-release time) or user (the person at the " +
                 "machine used the mouse or keyboard). While the user's last input is less than the idle timeout ago, acting tools " +
                 "are refused with [ERROR] ControlException and 'wait' says how many seconds remain. release=true hands control " +
                 "back (and hides the 'AI is controlling this PC' overlay): call it when done or before waiting on the user. " +
                 "The overlay (orange frame and bar) is shown while the owner is ai; it is visible through remote support " +
                 "(TeamViewer, RDP, Teams) and hidden for the server's own screenshots, so it never appears in them " +
                 "(config control.overlayExcludeFromCapture=true excludes it from every capture instead).")]
    public static CallToolResult ControlStatus(
        ControlGuard control,
        [Description("Hand control back to the user")] bool release = false,
        [Description("Output format. markdown (default): one line. json: {owner, since_seconds, user_idle_seconds, wait_seconds, " +
                     "idle_timeout_seconds, auto_release_seconds, enabled, active, inactive_reason, released}; " +
                     "since_seconds/user_idle_seconds are null when unknown")] OutputFormat format = OutputFormat.Markdown)
    {
        try
        {
            if (release) control.Release();
            var s = control.Snapshot();
            return format == OutputFormat.Json
                ? ToolHelpers.JsonResult(new
                {
                    owner = Owner(s.Owner),
                    since_seconds = Seconds(s.SinceOwnerChange),
                    user_idle_seconds = Seconds(s.UserIdle),
                    wait_seconds = (int)Math.Ceiling(s.Wait.TotalSeconds),
                    idle_timeout_seconds = s.IdleTimeoutSeconds,
                    auto_release_seconds = s.AutoReleaseSeconds,
                    enabled = s.Enabled,
                    active = s.Active,
                    inactive_reason = s.InactiveReason,
                    released = release,
                })
                : ToolHelpers.TextResult(Describe(s, release));
        }
        catch (Exception ex)
        {
            return ToolHelpers.ErrorResult(ex);
        }
    }

    internal static string Describe(ControlSnapshot s, bool released)
    {
        var sb = new StringBuilder();
        if (released) sb.Append("Released.\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"owner: {Owner(s.Owner)}{(Seconds(s.SinceOwnerChange) is { } since ? $" (since {since} s)" : "")}");
        sb.Append(CultureInfo.InvariantCulture, $" · user idle {(Seconds(s.UserIdle) is { } idle ? $"{idle} s" : "—")}");
        sb.Append(CultureInfo.InvariantCulture, $" · wait {(int)Math.Ceiling(s.Wait.TotalSeconds)} s");
        sb.Append(CultureInfo.InvariantCulture, $" · idle timeout {s.IdleTimeoutSeconds} s · auto-release {s.AutoReleaseSeconds} s");
        sb.Append(s.Active ? " · guard active" : $" · guard off: {s.InactiveReason ?? "unknown"}");
        return sb.ToString();
    }

    private static string Owner(ControlOwner owner) => owner switch
    {
        ControlOwner.Ai => "ai",
        ControlOwner.User => "user",
        _ => "free",
    };

    private static int? Seconds(TimeSpan? t) => t is { } v ? (int)Math.Floor(v.TotalSeconds) : null;
}
