using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using WindowsMcpNet.Config;
using WindowsMcpNet.Services;

namespace WindowsMcpNet.Server;

/// <summary>Central MCP server registration shared by the stdio and HTTP hosts.</summary>
public static class McpServerSetup
{
    /// <summary>
    /// Serializer options for tool arguments and schemas. The SDK defaults carry a global
    /// <see cref="JsonStringEnumConverter"/> without a naming policy, and options-level converters
    /// take precedence over type-level <c>[JsonConverter]</c> attributes. Left in place, every tool
    /// enum would be advertised and parsed as PascalCase and inputs like "read_base64" or "ui_tree"
    /// would be rejected. Removing it lets each enum's own attribute define the wire format.
    /// Protocol enums are unaffected because they come from the SDK's source-generated context.
    /// </summary>
    public static JsonSerializerOptions ToolSerializerOptions { get; } = CreateToolSerializerOptions();

    private static JsonSerializerOptions CreateToolSerializerOptions()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        for (var i = options.Converters.Count - 1; i >= 0; i--)
        {
            if (options.Converters[i] is JsonStringEnumConverter)
                options.Converters.RemoveAt(i);
        }
        options.MakeReadOnly();
        return options;
    }

    /// <summary>
    /// Sent to every client in the initialize response, so any MCP client learns the efficient
    /// workflow — not only Claude Code sessions that happen to read this repository's CLAUDE.md.
    /// </summary>
    public const string Instructions = """
        WindowsMCP.NET drives a Windows desktop remotely. Efficient workflow:
        - Start with Context (default: active window + screenshot). Include "ui_tree" to get numbered element labels, then target labels in Click/Type/Perform instead of raw coordinates.
        - Batch UI steps with Perform (click, type, shortcut, scroll, move, wait in one call). It returns per-step results plus a screenshot taken once the screen has stopped changing — do not append a wait step for that.
        - Click, Type, Scroll, Shortcut and Perform take look=image|state|both: the result then contains the screen after the action (state = like Observe, with element ids for the next action), so no separate Wait, Screenshot or Observe call is needed.
        - For precise UI work call Observe (compact state of the foreground app with stable element ids) and pass ids as "element" to Click/Type/Perform; results report effect=changed/unchanged.
        - To wait for the UI (a dialog, a text, an element becoming enabled, the window settling) call WaitFor instead of repeated Wait + Screenshot/Observe: it checks on the server and returns as soon as the condition holds, or [TIMEOUT after Ns] with the last state.
        - Screenshot/Snapshot capture the primary display; pass display=<index> for another or region=[left, top, right, bottom] for just the area that matters (fewer tokens). DisplayInventory lists the displays with bounds, work area and DPI. An image not starting at screen (0, 0) comes with a note giving its screen area.
        - Focus or start an application with App(mode="ensure", name="<process name>"); App(mode="status") only checks. No screenshot round-trip needed.
        - List tools (FileSystem list/search, Process list, Registry list) paginate with offset/limit and report has_more/next_offset. Pass format="json" for machine-readable output.
        - Prefer the FileSystem/Registry/Process tools over PowerShell for simple operations. PowerShell returns up to 30,000 characters by default (max_output, up to 1,000,000), keeping the beginning and the end.
        - Failures return isError=true with text starting "[ERROR] <ExceptionType>: <message>".
        - While the person at the machine uses the mouse or keyboard, acting tools (Click, Type, Scroll, Move, Shortcut, MultiSelect, MultiEdit, Perform, App except status) are refused with "[ERROR] ControlException: the user took over the desktop …" and nothing is done; wait the stated seconds, do not retry at once. ControlStatus shows who has the desktop; call ControlStatus(release=true) when you are done or before waiting on the user. Control also ends by itself after a minute without an action.
        """;

    /// <summary>
    /// Desktop/UI singletons the tools receive as method parameters. Registering them is also what
    /// makes the SDK inject them instead of exposing them in the tool input schema.
    /// </summary>
    public static IServiceCollection AddWindowsMcpServices(this IServiceCollection services)
    {
        services.AddSingleton<DesktopService>();
        services.AddSingleton<CaptureSuspension>();
        services.AddSingleton<ScreenCaptureService>();
        services.AddSingleton<ScreenSettler>();
        services.AddSingleton<UiAutomationService>();
        services.AddSingleton<UiTreeService>();
        services.AddSingleton<ObservationService>();
        services.AddSingleton<ObservationStore>();
        services.AddSingleton<ActionLook>();
        services.AddSingleton<IInputDriver, InputDriver>();
        services.AddSingleton<ActionExecutor>();
        services.AddSingleton(sp => sp.GetService<AppConfig>()?.Control ?? new ControlConfig());
        services.AddSingleton<ControlGuard>();
        services.AddSingleton<ControlHost>();
        services.AddHostedService(sp => sp.GetRequiredService<ControlHost>());
        return services;
    }

    public static IMcpServerBuilder AddWindowsMcpServer(this IServiceCollection services, string version)
    {
#pragma warning disable IL2026 // WithToolsFromAssembly relies on reflection; this app is neither trimmed nor AOT-compiled.
        return services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "WindowsMCP.NET", Version = version };
                o.ServerInstructions = Instructions;
            })
            .WithToolsFromAssembly(typeof(McpServerSetup).Assembly, ToolSerializerOptions)
            .WithRequestFilters(filters =>
            {
                filters.AddCallToolFilter(next => async (ctx, ct) =>
                    ErrorFlagFilter.Apply(await next(ctx, ct)));
            });
#pragma warning restore IL2026
    }
}
