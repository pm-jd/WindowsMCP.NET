using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WindowsMcpNet.Services;

namespace WindowsMcpNet.Tools;

[McpServerToolType]
public static class SnapshotTools
{
    [McpServerTool(Name = "Snapshot", ReadOnly = true, Idempotent = true)]
    [Description("Capture screenshot and build numbered UI element tree for label-based interaction.")]
    public static IList<ContentBlock> Snapshot(
        UiTreeService uiTreeService,
        ScreenCaptureService captureService,
        [Description("Overlay element labels on the screenshot")] bool use_annotation = true,
        [Description("Capture screenshot (set false to skip image)")] bool use_vision = true,
        [Description("Build UI element tree (set false to skip)")] bool use_dom = true,
        [Description("Display index from DisplayInventory (null = primary)")] int? display = null,
        [Description("Screen rectangle [left, top, right, bottom] in physical pixels to capture instead of a whole display " +
                     "(takes precedence over display; one outside the screen is an error, see DisplayInventory)")] int[]? region = null)
    {
        try
        {
            var result = new List<ContentBlock>();

            if (use_dom)
            {
                uiTreeService.InvalidateCache();
                var tree = uiTreeService.BuildAnnotatedTree();
                result.Add(new TextContentBlock { Text = tree.ToText() });
            }

            if (use_vision)
            {
                result.InsertRange(0, Capture(uiTreeService, captureService, use_annotation, display, region));
            }

            return result;
        }
        catch (Exception ex)
        {
            return new List<ContentBlock>
            {
                new TextContentBlock { Text = $"[ERROR] {ex.GetType().Name}: {ex.Message}" }
            };
        }
    }

    [McpServerTool(Name = "Screenshot", ReadOnly = true, Idempotent = true)]
    [Description("Fast screenshot with the element labels of the last Snapshot or Context, if there are any. Captures the primary display, another one (display) " +
                 "or a rectangle (region) — a region saves tokens when you know which area matters. When the image " +
                 "does not start at screen (0, 0) a text block gives its screen area: add its left/top to image coordinates.")]
    public static IList<ContentBlock> Screenshot(
        UiTreeService uiTreeService,
        ScreenCaptureService captureService,
        [Description("Overlay the labels of the last Snapshot or Context (never reads the UI tree itself)")] bool use_annotation = true,
        [Description("Display index from DisplayInventory (null = primary)")] int? display = null,
        [Description("Screen rectangle [left, top, right, bottom] in physical pixels to capture instead of a whole display " +
                     "(takes precedence over display; one outside the screen is an error, see DisplayInventory)")] int[]? region = null)
    {
        try
        {
            return Capture(uiTreeService, captureService, use_annotation, display, region);
        }
        catch (Exception ex)
        {
            return new List<ContentBlock>
            {
                new TextContentBlock { Text = $"[ERROR] {ex.GetType().Name}: {ex.Message}" }
            };
        }
    }

    /// <summary>The captured area with the labels that lie in it (moved into image coordinates), then the notes.</summary>
    private static List<ContentBlock> Capture(UiTreeService uiTreeService, ScreenCaptureService captureService,
        bool annotate, int? display, int[]? region)
    {
        var capture = captureService.CaptureScreenWithNote(display, region);
        var png = capture.Png;
        if (annotate)
        {
            var points = uiTreeService.GetAnnotationPoints().Select(p => (p.X, p.Y, p.Label));
            png = captureService.AnnotateScreenshot(png, DisplayLayout.ToImage(points, capture.Bounds));
        }

        var blocks = ImageBlocks(png, capture.Note);
        if (DisplayLayout.OriginNote(capture.Bounds) is { } origin)
            blocks.Insert(1, new TextContentBlock { Text = origin });
        return blocks;
    }

    /// <summary>The screenshot, followed by the composited-capture note when there is one: a picture assembled
    /// from the windows lacks minimized windows and can show stale parts, and the caller has to know that.</summary>
    internal static List<ContentBlock> ImageBlocks(byte[] png, string? note)
    {
        var blocks = new List<ContentBlock> { ImageContentBlock.FromBytes(png, "image/png") };
        if (note is not null)
            blocks.Add(new TextContentBlock { Text = note });
        return blocks;
    }
}
