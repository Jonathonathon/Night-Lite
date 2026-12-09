using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using WinForms = System.Windows.Forms;

namespace NightLite.App.Helpers;

public static class DwmHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;
    private const int DwmwcpRoundSmall = 3;

    public static void ApplyWindows11Chrome(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = 1;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

            int round = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
        }
        catch
        {
            // Safe fallback on older Windows builds
        }
    }

    public static void ApplyWindows11MenuChrome(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

            int roundSmall = DwmwcpRoundSmall;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref roundSmall, sizeof(int));

            // COLORREF (0x00BBGGRR) for #2E4163 obsidian glass border
            int borderColor = 0x0063412E;
            DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
        }
        catch
        {
            // Safe fallback on older Windows builds
        }
    }

    /// <summary>
    /// Loads the embedded state-tinted Night Lite tray icon (amber warm, cool cyan daylight, or silver paused).
    /// </summary>
    public static Icon CreateTrayIcon(bool isWarmActive, bool isPaused)
    {
        string assetName = isPaused
            ? "tray-paused.ico"
            : isWarmActive
                ? "tray-warm.ico"
                : "tray-cool.ico";

        try
        {
            var uri = new Uri($"pack://application:,,,/Assets/{assetName}", UriKind.Absolute);
            var streamInfo = System.Windows.Application.GetResourceStream(uri);
            if (streamInfo?.Stream is not null)
            {
                using var s = streamInfo.Stream;
                return new Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
            }
        }
        catch
        {
            // Fall through to procedural fallback if resource lookup fails
        }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        Color fill = isPaused
            ? Color.FromArgb(255, 148, 163, 184) // Muted silver when paused
            : isWarmActive
                ? Color.FromArgb(255, 255, 162, 71) // Warm amber when active
                : Color.FromArgb(255, 92, 225, 230); // Cool cyan when daylight/off

        // Outer soft ring
        using (var ringPen = new Pen(Color.FromArgb(110, fill), 2.2f))
        {
            g.DrawEllipse(ringPen, 3, 3, 26, 26);
        }

        // Crescent moon via region subtraction
        using var moonPath = new GraphicsPath();
        moonPath.AddEllipse(7, 7, 18, 18);

        using var cutout = new GraphicsPath();
        cutout.AddEllipse(13, 5, 16, 16);

        using var region = new Region(moonPath);
        region.Exclude(cutout);

        using var brush = new SolidBrush(fill);
        g.FillRegion(brush, region);

        IntPtr hIcon = bmp.GetHicon();
        using var temp = Icon.FromHandle(hIcon);
        var cloned = (Icon)temp.Clone();
        DestroyIcon(hIcon);
        return cloned;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}

/// <summary>
/// Custom dark obsidian-glass renderer for the system tray right-click ContextMenuStrip,
/// matching Night Lite's dark palette, rounded hover pills, and amber/red accents.
/// </summary>
public sealed class DarkTrayMenuRenderer : WinForms.ToolStripProfessionalRenderer
{
    private static readonly Color BgColor = Color.FromArgb(14, 21, 37);           // #0E1525
    private static readonly Color BorderColor = Color.FromArgb(46, 65, 99);       // #2E4163
    private static readonly Color SeparatorColor = Color.FromArgb(36, 52, 82);    // #243452
    private static readonly Color TextColor = Color.FromArgb(241, 245, 249);      // #F1F5F9
    private static readonly Color AccentTextColor = Color.FromArgb(255, 214, 165);// #FFD6A5
    private static readonly Color DangerTextColor = Color.FromArgb(252, 165, 165);// #FCA5A5
    private static readonly Color HoverFill = Color.FromArgb(34, 50, 79);         // #22324F
    private static readonly Color HoverBorder = Color.FromArgb(130, 255, 158, 68);// Amber glow
    private static readonly Color DangerHoverFill = Color.FromArgb(62, 27, 38);   // Subtle crimson
    private static readonly Color DangerHoverBorder = Color.FromArgb(150, 248, 113, 113);

    public DarkTrayMenuRenderer() : base(new DarkTrayColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(BgColor);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
    {
        var rect = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        using var pen = new Pen(BorderColor, 1f);
        e.Graphics.DrawRectangle(pen, rect);
    }

    protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
            return;

        bool isDanger = string.Equals(e.Item.Tag as string, "danger", StringComparison.OrdinalIgnoreCase);
        var rect = new Rectangle(6, 1, e.Item.Width - 12, e.Item.Height - 3);

        var prevSmoothing = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        try
        {
            using var path = CreateRoundedRect(rect, 6);
            using var fill = new SolidBrush(isDanger ? DangerHoverFill : HoverFill);
            using var pen = new Pen(isDanger ? DangerHoverBorder : HoverBorder, 1f);
            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(pen, path);
        }
        finally
        {
            e.Graphics.SmoothingMode = prevSmoothing;
        }
    }

    protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
    {
        bool isDanger = string.Equals(e.Item.Tag as string, "danger", StringComparison.OrdinalIgnoreCase);
        bool isAccent = string.Equals(e.Item.Tag as string, "accent", StringComparison.OrdinalIgnoreCase);

        Color color = isDanger
            ? DangerTextColor
            : (isAccent || e.Item.Selected) ? AccentTextColor : TextColor;

        var rect = new Rectangle(16, 0, e.Item.Width - 28, e.Item.Height);
        WinForms.TextRenderer.DrawText(
            e.Graphics,
            e.Text,
            e.TextFont,
            rect,
            color,
            WinForms.TextFormatFlags.Left | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.SingleLine | WinForms.TextFormatFlags.NoPrefix);
    }

    protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(SeparatorColor, 1f);
        e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class DarkTrayColorTable : WinForms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => BgColor;
        public override Color MenuBorder => BorderColor;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => HoverFill;
        public override Color ImageMarginGradientBegin => BgColor;
        public override Color ImageMarginGradientMiddle => BgColor;
        public override Color ImageMarginGradientEnd => BgColor;
        public override Color SeparatorDark => SeparatorColor;
        public override Color SeparatorLight => SeparatorColor;
    }
}
