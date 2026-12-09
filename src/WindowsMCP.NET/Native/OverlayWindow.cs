using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WindowsMcpNet.Native;

/// <summary>
/// The "AI is controlling this PC" overlay for one display: a coloured frame at the edges and,
/// optionally, a bar at the top. Layered, click-through (<c>WS_EX_TRANSPARENT</c>), never activated,
/// no taskbar entry, no title. Visible to every screen capture — remote-support tools (TeamViewer, mirrored RDP,
/// Teams sharing) show the person a captured picture, so a window excluded from capture would be invisible to them;
/// the server hides it for its own captures instead (<c>CaptureSuspension</c>). Only on request
/// (<c>overlayExcludeFromCapture</c>) is it excluded from capture with <c>WDA_EXCLUDEFROMCAPTURE</c>. Create and use
/// it on one STA thread with a message loop.
/// </summary>
internal sealed partial class OverlayWindow : IDisposable
{
    public const string Text = "AI is controlling this PC — use the mouse or keyboard to take over";
    private static readonly Color FrameColor = Color.FromArgb(0xE8, 0x59, 0x0C);
    private static readonly Color KeyColor = Color.FromArgb(0xFF, 0x00, 0xFF);
    private const int FrameWidth = 4;

    private readonly OverlayForm _form;

    public OverlayWindow(Rectangle bounds, bool withBar, bool excludeFromCapture)
    {
        _form = new OverlayForm(bounds, withBar, excludeFromCapture);
        _ = _form.Handle; // create the window now, on this thread
    }

    public nint Handle => _form.Handle;

    /// <summary>Whether <c>SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)</c> was asked for and succeeded. In that
    /// mode never show a window for which it did not: before Windows 10 2004 the flag acts as <c>WDA_MONITOR</c>
    /// (black in captures).</summary>
    public bool ExcludedFromCapture => _form.ExcludedFromCapture;

    public void Show() => _form.Visible = true;

    public void Hide() => _form.Visible = false;

    public void Dispose() => _form.Dispose();

    private sealed class OverlayForm : Form
    {
        private readonly bool _withBar;
        private readonly bool _excludeFromCapture;

        public bool ExcludedFromCapture { get; private set; }

        public OverlayForm(Rectangle bounds, bool withBar, bool excludeFromCapture)
        {
            _withBar = withBar;
            _excludeFromCapture = excludeFromCapture;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            BackColor = KeyColor;
            TransparencyKey = KeyColor;
            TopMost = true;
            Text = "";
            DoubleBuffered = true;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!_excludeFromCapture) return;
            // Windows 10 2004+. Before that the flag acts as WDA_MONITOR (the window is black in captures),
            // which is why ControlHost does not create the overlay there and ControlOverlay checks the result.
            ExcludedFromCapture = SetWindowDisplayAffinity(Handle, WDA_EXCLUDEFROMCAPTURE);
        }

        // Never take the mouse, even where the frame is opaque.
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST) { m.Result = HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var w = ClientSize.Width;
            var h = ClientSize.Height;
            using var frame = new SolidBrush(FrameColor);
            g.FillRectangle(frame, 0, 0, w, FrameWidth);
            g.FillRectangle(frame, 0, h - FrameWidth, w, FrameWidth);
            g.FillRectangle(frame, 0, 0, FrameWidth, h);
            g.FillRectangle(frame, w - FrameWidth, 0, FrameWidth, h);
            if (!_withBar) return;

            using var font = new Font("Segoe UI", 10f, FontStyle.Bold);
            var size = TextRenderer.MeasureText(g, OverlayWindow.Text, font);
            var bar = new Rectangle((w - size.Width) / 2 - 12, 0, size.Width + 24, size.Height + 8);
            g.FillRectangle(frame, bar);
            TextRenderer.DrawText(g, OverlayWindow.Text, font, bar, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_NCHITTEST = 0x0084;
    private static readonly nint HTTRANSPARENT = -1;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);
}
