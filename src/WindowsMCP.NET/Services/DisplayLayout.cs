using System.Drawing;
using System.Globalization;

namespace WindowsMcpNet.Services;

/// <summary>One monitor of the session, in physical pixels of the virtual screen (the process is per-monitor DPI
/// aware). <see cref="Index"/> is its position in <c>EnumDisplayMonitors</c> order — the index the
/// <c>display</c> parameter of Screenshot/Snapshot takes.</summary>
public sealed record DisplayInfo(int Index, string Device, Rectangle Bounds, Rectangle WorkArea, bool Primary, int Dpi)
{
    /// <summary>Windows scale factor in percent (96 dpi = 100 %).</summary>
    public int ScalePercent => (int)Math.Round(Dpi * 100.0 / 96);

    public string Orientation => Bounds.Height > Bounds.Width ? "portrait" : "landscape";
}

/// <summary>Pure rules for what a screenshot covers and how its pixels map to screen coordinates.</summary>
public static class DisplayLayout
{
    /// <summary>The screen rectangle to capture. <paramref name="region"/> ([left, top, right, bottom], right and
    /// bottom exclusive) wins over <paramref name="display"/>; without either the primary monitor is taken.
    /// Anything that would capture something other than what was asked — a region that is malformed or reaches
    /// outside the virtual screen, a display index that does not exist — is an <see cref="ArgumentException"/>.</summary>
    public static Rectangle ResolveCaptureArea(IReadOnlyList<DisplayInfo> displays, Rectangle virtualScreen,
        int? display, int[]? region)
    {
        if (region is not null)
            return ResolveRegion(region, virtualScreen);

        if (display is int index)
        {
            if (index < 0 || index >= displays.Count)
                throw new ArgumentException(
                    $"display {index} does not exist; this session has {Count(displays.Count)} (0-{displays.Count - 1}, see DisplayInventory)");
            return displays[index].Bounds;
        }

        var primary = displays.FirstOrDefault(d => d.Primary) ?? displays.FirstOrDefault(d => d.Bounds.Contains(0, 0));
        if (primary is not null)
            return primary.Bounds;
        if (virtualScreen.Width <= 0 || virtualScreen.Height <= 0)
            throw new InvalidOperationException("No screen found.");
        return virtualScreen;
    }

    private static Rectangle ResolveRegion(int[] region, Rectangle virtualScreen)
    {
        if (region.Length != 4)
            throw new ArgumentException($"region needs 4 numbers [left, top, right, bottom], got {region.Length}");

        var rect = Rectangle.FromLTRB(region[0], region[1], region[2], region[3]);
        if (rect.Width <= 0 || rect.Height <= 0)
            throw new ArgumentException(
                $"region [{string.Join(", ", region)}] is empty: right must be greater than left and bottom greater than top");
        if (!virtualScreen.Contains(rect))
            throw new ArgumentException(
                $"region [{string.Join(", ", region)}] reaches outside the screen " +
                $"[{virtualScreen.Left}, {virtualScreen.Top}, {virtualScreen.Right}, {virtualScreen.Bottom}]");
        return rect;
    }

    /// <summary>Text for an image that does not start at screen (0, 0): without it, coordinates read off the picture
    /// would be clicked in the wrong place. Null when image and screen coordinates are the same.</summary>
    public static string? OriginNote(Rectangle area) =>
        area.Location == Point.Empty
            ? null
            : $"Image shows the screen area [{area.Left}, {area.Top}, {area.Right}, {area.Bottom}] ({area.Width}x{area.Height}); " +
              $"image pixel (x, y) is screen ({area.Left} + x, {area.Top} + y).";

    /// <summary>The borders of a maximized window reach this far outside its display (11 px at 150 %).</summary>
    private const int MaximizedBorder = 24;

    /// <summary>What a picture of some windows covers. On the primary display it starts at screen (0, 0) and ends at
    /// their right and lower edge: a coordinate read off it is the screen coordinate. Cut out on all sides it would be
    /// smaller still, but then the offset has to be added, and a model forgets that now and then (21 of 144 clicks
    /// missed in spite of <see cref="OriginNote"/>, none of 144 this way). Windows elsewhere are cut out.</summary>
    public static Rectangle PictureArea(Rectangle windows, Rectangle primary) =>
        Rectangle.Inflate(primary, MaximizedBorder, MaximizedBorder).Contains(windows)
            ? Rectangle.FromLTRB(primary.Left, primary.Top, Math.Min(windows.Right, primary.Right), Math.Min(windows.Bottom, primary.Bottom))
            : windows;

    /// <summary>Text for a picture of <see cref="PictureArea"/>; null for the whole primary display. A picture that is
    /// only cut off says so too: a model that knows the screen size takes it for a scaled-down screen otherwise and
    /// multiplies every coordinate.</summary>
    public static string? PictureNote(Rectangle area, Rectangle primary) =>
        area == primary ? null
        : area.Location != primary.Location ? OriginNote(area)
        : $"Image shows only the top left part of the screen, {area.Width}x{area.Height} of {primary.Width}x{primary.Height}, " +
          "not scaled: image pixel (x, y) is screen (x, y).";

    /// <summary>Annotation points (screen coordinates) moved into image coordinates of <paramref name="area"/>;
    /// points outside it are dropped.</summary>
    public static List<(int X, int Y, string Label)> ToImage(IEnumerable<(int X, int Y, string Label)> points, Rectangle area) =>
        points.Where(p => area.Contains(p.X, p.Y))
              .Select(p => (p.X - area.Left, p.Y - area.Top, p.Label))
              .ToList();

    /// <summary>One line per display, e.g.
    /// <c>#0 \\.\DISPLAY1 primary: 2560x1440 at [0, 0, 2560, 1440], work area [0, 0, 2560, 1400], 144 dpi (150 %), landscape</c>.</summary>
    public static string Describe(IReadOnlyList<DisplayInfo> displays, Rectangle virtualScreen)
    {
        var lines = displays.Select(d =>
            $"#{d.Index} {d.Device}{(d.Primary ? " primary" : "")}: {d.Bounds.Width}x{d.Bounds.Height} at {Ltrb(d.Bounds)}, " +
            $"work area {Ltrb(d.WorkArea)}, {d.Dpi} dpi ({d.ScalePercent} %), {d.Orientation}");
        return string.Join("\n", lines.Prepend(
            $"{Count(displays.Count)}; virtual screen {Ltrb(virtualScreen)} (physical pixels; " +
            "pass the index as display, or a rectangle [left, top, right, bottom] as region, to Screenshot/Snapshot)"));
    }

    private static string Ltrb(Rectangle r) =>
        string.Create(CultureInfo.InvariantCulture, $"[{r.Left}, {r.Top}, {r.Right}, {r.Bottom}]");

    private static string Count(int n) => n == 1 ? "1 display" : $"{n} displays";
}
