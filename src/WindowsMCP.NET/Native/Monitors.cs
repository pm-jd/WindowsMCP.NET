using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WindowsMcpNet.Services;

namespace WindowsMcpNet.Native;

/// <summary>The session's monitors and the virtual screen, read from Win32 (physical pixels: the process is
/// per-monitor DPI aware, see app.manifest).</summary>
internal static partial class Monitors
{
    private const uint MonitorInfoFPrimary = 1;
    private const int MdtEffectiveDpi = 0;

    public static Rectangle VirtualScreen() => new(
        User32.GetSystemMetrics(User32.SM_XVIRTUALSCREEN),
        User32.GetSystemMetrics(User32.SM_YVIRTUALSCREEN),
        User32.GetSystemMetrics(User32.SM_CXVIRTUALSCREEN),
        User32.GetSystemMetrics(User32.SM_CYVIRTUALSCREEN));

    /// <summary>All monitors in <c>EnumDisplayMonitors</c> order. A monitor whose details cannot be read keeps its
    /// rectangle (from the enumeration) with an empty device name and 96 dpi.</summary>
    public static List<DisplayInfo> Enumerate()
    {
        var displays = new List<DisplayInfo>();
        User32.EnumDisplayMonitors(nint.Zero, nint.Zero, (hMonitor, _, ref rect, _) =>
        {
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            var info = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            var hasInfo = GetMonitorInfoW(hMonitor, ref info);
            var dpi = GetDpiForMonitor(hMonitor, MdtEffectiveDpi, out var dpiX, out _) == 0 ? (int)dpiX : 96;

            displays.Add(hasInfo
                ? new DisplayInfo(displays.Count, DeviceName(info.szDevice), bounds,
                    Rectangle.FromLTRB(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
                    (info.dwFlags & MonitorInfoFPrimary) != 0, dpi)
                : new DisplayInfo(displays.Count, "", bounds, bounds, bounds.Contains(0, 0), dpi));
            return true;
        }, nint.Zero);
        return displays;
    }

    private static string DeviceName(DeviceNameBuffer buffer)
    {
        // ushort, not char: char fields are not blittable for LibraryImport
        ReadOnlySpan<char> chars = MemoryMarshal.Cast<ushort, char>((ReadOnlySpan<ushort>)buffer);
        var end = chars.IndexOf('\0');
        return new string(end < 0 ? chars : chars[..end]);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint hMonitor, ref MONITORINFOEXW lpmi);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        public DeviceNameBuffer szDevice;
    }

    [InlineArray(32)] // CCHDEVICENAME
    private struct DeviceNameBuffer
    {
        private ushort _first;
    }
}
