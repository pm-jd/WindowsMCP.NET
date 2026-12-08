using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WindowsMcpNet.Native;
using WindowsMcpNet.Services;

namespace WindowsMcpNet.Tools;

[McpServerToolType]
public static class DisplayTools
{
    [McpServerTool(Name = "DisplayInventory", ReadOnly = true, Idempotent = true)]
    [Description("Lists the displays: index (the 'display' of Screenshot/Snapshot), device name, bounds and work area " +
                 "(without taskbar) as [left, top, right, bottom], resolution, primary flag, effective DPI, scale and " +
                 "orientation, plus the virtual screen. All in physical pixels, the coordinates Click/Move and 'region' use.")]
    public static CallToolResult DisplayInventory(
        [Description("Output format. markdown (default): one line per display. json: {\"virtual_screen\":{left,top,right,bottom}," +
                     "\"displays\":[{index,device,primary,left,top,right,bottom,width,height,work_area:{left,top,right,bottom}," +
                     "dpi,scale_percent,orientation}]}")] OutputFormat format = OutputFormat.Markdown)
    {
        try
        {
            var displays = Monitors.Enumerate();
            var virtualScreen = Monitors.VirtualScreen();
            return format == OutputFormat.Json
                ? ToolHelpers.JsonResult(Envelope(displays, virtualScreen))
                : ToolHelpers.TextResult(DisplayLayout.Describe(displays, virtualScreen));
        }
        catch (Exception ex)
        {
            return ToolHelpers.ErrorResult(ex);
        }
    }

    internal static object Envelope(IReadOnlyList<DisplayInfo> displays, System.Drawing.Rectangle virtualScreen) => new
    {
        virtual_screen = Ltrb(virtualScreen),
        displays = displays.Select(d => new
        {
            index = d.Index,
            device = d.Device,
            primary = d.Primary,
            left = d.Bounds.Left,
            top = d.Bounds.Top,
            right = d.Bounds.Right,
            bottom = d.Bounds.Bottom,
            width = d.Bounds.Width,
            height = d.Bounds.Height,
            work_area = Ltrb(d.WorkArea),
            dpi = d.Dpi,
            scale_percent = d.ScalePercent,
            orientation = d.Orientation,
        }).ToList(),
    };

    private static object Ltrb(System.Drawing.Rectangle r) => new { left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom };
}
