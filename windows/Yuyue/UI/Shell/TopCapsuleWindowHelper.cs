using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using SystemCompositor = Windows.UI.Composition.Compositor;
using SystemCompositionColorBrush = Windows.UI.Composition.CompositionColorBrush;
using SystemDispatcherQueue = Windows.System.DispatcherQueue;

namespace Yuyue.UI.Shell;

/// <summary>
/// Per-pixel transparent <see cref="SystemBackdrop"/> for frameless WinUI 3 overlay windows.
/// Combines a zero-alpha composition backdrop brush, DWM frame/blur-behind setup, Win32
/// <c>WS_POPUP</c> non-client frame removal (<c>WM_NCCALCSIZE</c> / <c>WM_NCPAINT</c> /
/// <c>WM_STYLECHANGING</c>), and immediate black-brush GDI surface clearing so custom shapes
/// composite over the desktop with zero white border or rectangular system frame.
/// </summary>
internal sealed class TransparentWindowBackdrop : SystemBackdrop
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const uint WS_POPUP_U = 0x80000000u;
    private const uint WS_CAPTION_U = 0x00C00000u;
    private const uint WS_THICKFRAME_U = 0x00040000u;
    private const uint WS_BORDER_U = 0x00800000u;
    private const uint WS_DLGFRAME_U = 0x00400000u;
    private const uint WS_SYSMENU_U = 0x00080000u;
    private const uint WS_MINIMIZEBOX_U = 0x00020000u;
    private const uint WS_MAXIMIZEBOX_U = 0x00010000u;
    private const uint FrameStyleMaskU =
        WS_CAPTION_U | WS_THICKFRAME_U | WS_BORDER_U | WS_DLGFRAME_U | WS_SYSMENU_U | WS_MINIMIZEBOX_U | WS_MAXIMIZEBOX_U;

    private const uint WS_EX_DLGMODALFRAME_U = 0x00000001u;
    private const uint WS_EX_WINDOWEDGE_U = 0x00000100u;
    private const uint WS_EX_CLIENTEDGE_U = 0x00000200u;
    private const uint WS_EX_STATICEDGE_U = 0x00020000u;
    private const uint FrameExStyleMaskU =
        WS_EX_DLGMODALFRAME_U | WS_EX_WINDOWEDGE_U | WS_EX_CLIENTEDGE_U | WS_EX_STATICEDGE_U;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private const uint WM_SIZE = 0x0005;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_STYLECHANGING = 0x007C;
    private const uint WM_NCDESTROY = 0x0082;
    private const uint WM_NCCALCSIZE = 0x0083;
    private const uint WM_NCPAINT = 0x0085;
    private const uint WM_DWMCOMPOSITIONCHANGED = 0x031E;

    private const int BLACK_BRUSH = 4;
    private const uint DWM_BB_ENABLE = 0x00000001;
    private const uint DWM_BB_BLURREGION = 0x00000002;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DEFAULT = 0;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    private const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
    private const int DQTYPE_THREAD_CURRENT = 2;
    private const int DQTAT_COM_STA = 2;
    private const nuint BackdropSubclassId = 0x5959_5443;

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;
        public int apartmentType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_BLURBEHIND
    {
        public uint dwFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fEnable;
        public IntPtr hRgnBlur;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fTransitionOnMaximized;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STYLESTRUCT
    {
        public uint styleOld;
        public uint styleNew;
    }

    private delegate IntPtr SubclassProc(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam,
        nuint uIdSubclass,
        nuint dwRefData);

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(
        DispatcherQueueOptions options,
        out IntPtr dispatcherQueueController);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(IntPtr hWnd, ref DWM_BLURBEHIND pBlurBehind);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int i);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    private static readonly SubclassProc s_subclassDelegate = SubclassWndProc;
    private static IntPtr s_dispatcherQueueController;
    private static SystemCompositor? s_compositor;

    private readonly IntPtr _hwnd;
    private SystemCompositionColorBrush? _brush;
    private bool _subclassAttached;

    public TransparentWindowBackdrop(IntPtr hwnd)
    {
        _hwnd = hwnd;
    }

    private static SystemCompositor EnsureSystemCompositor()
    {
        if (s_compositor is not null) return s_compositor;
        if (SystemDispatcherQueue.GetForCurrentThread() is null)
        {
            var opts = new DispatcherQueueOptions
            {
                dwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
                threadType = DQTYPE_THREAD_CURRENT,
                apartmentType = DQTAT_COM_STA,
            };
            _ = CreateDispatcherQueueController(opts, out s_dispatcherQueueController);
        }
        s_compositor = new SystemCompositor();
        return s_compositor;
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target,
        XamlRoot xamlRoot)
    {
        if (target is not null)
            base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        if (_hwnd != IntPtr.Zero)
        {
            if (!_subclassAttached)
                _subclassAttached = SetWindowSubclass(_hwnd, s_subclassDelegate, BackdropSubclassId, 0);
            ApplyFramelessStyles(_hwnd);
            ApplyDwmTransparency(_hwnd);
        }

        try
        {
            var compositor = EnsureSystemCompositor();
            _brush?.Dispose();
            _brush = compositor.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
            connectedTarget.SystemBackdrop = _brush;
        }
        catch { }

        base.OnTargetConnected(connectedTarget, xamlRoot);

        if (_hwnd != IntPtr.Zero)
            ClearClientDc(_hwnd);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        if (_hwnd != IntPtr.Zero)
        {
            if (_subclassAttached)
            {
                RemoveWindowSubclass(_hwnd, s_subclassDelegate, BackdropSubclassId);
                _subclassAttached = false;
            }
            RestoreDefaultDwmChrome(_hwnd);
        }

        try
        {
            var prev = disconnectedTarget.SystemBackdrop;
            disconnectedTarget.SystemBackdrop = null;
            if (!ReferenceEquals(prev, _brush))
                prev?.Dispose();
        }
        catch { }
        try { _brush?.Dispose(); } catch { }
        _brush = null;
        base.OnTargetDisconnected(disconnectedTarget);
    }

    /// <summary>
    /// Strips all standard Win32 window borders/frames and switches to <c>WS_POPUP</c> so the
    /// non-client area is strictly 0 pixels on all four sides.
    /// </summary>
    internal static void ApplyFramelessStyles(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            uint style = unchecked((uint)GetWindowLongPtr(hwnd, GWL_STYLE));
            uint nextStyle = (style & ~FrameStyleMaskU) | WS_POPUP_U;
            if (nextStyle != style)
                SetWindowLongPtr(hwnd, GWL_STYLE, (nint)nextStyle);

            uint ex = unchecked((uint)GetWindowLongPtr(hwnd, GWL_EXSTYLE));
            uint nextEx = ex & ~FrameExStyleMaskU;
            if (nextEx != ex)
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)nextEx);

            SetWindowPos(
                hwnd,
                IntPtr.Zero,
                0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        catch { }
    }

    /// <summary>
    /// Restores the saved frame style bits when returning from frameless mode to standard card chrome.
    /// </summary>
    internal static void RestoreFramedStyles(IntPtr hwnd, uint savedFrameStyleBits, uint savedFrameExBits)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            uint style = unchecked((uint)GetWindowLongPtr(hwnd, GWL_STYLE));
            uint nextStyle = (style & ~WS_POPUP_U) | (savedFrameStyleBits & FrameStyleMaskU);
            if (nextStyle != style)
                SetWindowLongPtr(hwnd, GWL_STYLE, (nint)nextStyle);

            uint ex = unchecked((uint)GetWindowLongPtr(hwnd, GWL_EXSTYLE));
            uint nextEx = (ex & ~FrameExStyleMaskU) | (savedFrameExBits & FrameExStyleMaskU);
            if (nextEx != ex)
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)nextEx);

            SetWindowPos(
                hwnd,
                IntPtr.Zero,
                0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        catch { }
    }

    internal static (uint StyleBits, uint ExStyleBits) CaptureFrameStyleBits(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return (0u, 0u);
        try
        {
            uint style = unchecked((uint)GetWindowLongPtr(hwnd, GWL_STYLE));
            uint ex = unchecked((uint)GetWindowLongPtr(hwnd, GWL_EXSTYLE));
            return (style & FrameStyleMaskU, ex & FrameExStyleMaskU);
        }
        catch
        {
            return (0u, 0u);
        }
    }

    /// <summary>
    /// Fills the HWND client GDI surface with pure black (interpreted as alpha 0 under DWM
    /// blur-behind composition) so newly created or resized regions never show a white backing.
    /// </summary>
    internal static void ClearClientDc(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        IntPtr hdc = GetDC(hwnd);
        if (hdc == IntPtr.Zero) return;
        try
        {
            if (GetClientRect(hwnd, out var rc))
                FillRect(hdc, ref rc, GetStockObject(BLACK_BRUSH));
        }
        catch { }
        finally
        {
            ReleaseDC(hwnd, hdc);
        }
    }

    internal static void ApplyDwmTransparency(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var margins = new MARGINS();
            _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            IntPtr emptyRgn = CreateRectRgn(-2, -2, -1, -1);
            try
            {
                var bb = new DWM_BLURBEHIND
                {
                    dwFlags = DWM_BB_ENABLE | DWM_BB_BLURREGION,
                    fEnable = true,
                    hRgnBlur = emptyRgn,
                    fTransitionOnMaximized = false,
                };
                _ = DwmEnableBlurBehindWindow(hwnd, ref bb);
            }
            finally
            {
                if (emptyRgn != IntPtr.Zero) DeleteObject(emptyRgn);
            }

            int noRound = DWMWCP_DONOTROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, sizeof(int));

            int noBorder = DWMWA_COLOR_NONE;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
        }
        catch { }
    }

    internal static void RestoreDefaultDwmChrome(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var bb = new DWM_BLURBEHIND
            {
                dwFlags = DWM_BB_ENABLE,
                fEnable = false,
                hRgnBlur = IntPtr.Zero,
                fTransitionOnMaximized = false,
            };
            _ = DwmEnableBlurBehindWindow(hwnd, ref bb);

            int defCorner = DWMWCP_DEFAULT;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref defCorner, sizeof(int));

            int defBorder = DWMWA_COLOR_DEFAULT;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref defBorder, sizeof(int));
        }
        catch { }
    }

    private static IntPtr SubclassWndProc(
        IntPtr hWnd,
        uint uMsg,
        IntPtr wParam,
        IntPtr lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        if (uMsg == WM_NCCALCSIZE)
        {
            // Keep the entire window rectangle as client area with 0px non-client frame on all 4 sides.
            return IntPtr.Zero;
        }
        if (uMsg == WM_NCPAINT)
        {
            return IntPtr.Zero;
        }
        if (uMsg == WM_STYLECHANGING && lParam != IntPtr.Zero)
        {
            int idx = unchecked((int)wParam.ToInt64());
            if (idx == GWL_STYLE)
            {
                var ss = Marshal.PtrToStructure<STYLESTRUCT>(lParam);
                ss.styleNew = (ss.styleNew & ~FrameStyleMaskU) | WS_POPUP_U;
                Marshal.StructureToPtr(ss, lParam, fDeleteOld: false);
            }
            else if (idx == GWL_EXSTYLE)
            {
                var ss = Marshal.PtrToStructure<STYLESTRUCT>(lParam);
                ss.styleNew &= ~FrameExStyleMaskU;
                Marshal.StructureToPtr(ss, lParam, fDeleteOld: false);
            }
        }
        else if (uMsg == WM_SIZE)
        {
            IntPtr res = DefSubclassProc(hWnd, uMsg, wParam, lParam);
            ClearClientDc(hWnd);
            return res;
        }
        else if (uMsg == WM_ERASEBKGND)
        {
            if (GetClientRect(hWnd, out var rc))
                FillRect(wParam, ref rc, GetStockObject(BLACK_BRUSH));
            return (IntPtr)1;
        }
        else if (uMsg == WM_DWMCOMPOSITIONCHANGED)
        {
            ApplyDwmTransparency(hWnd);
            ClearClientDc(hWnd);
        }
        else if (uMsg == WM_NCDESTROY)
        {
            RemoveWindowSubclass(hWnd, s_subclassDelegate, uIdSubclass);
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }
}

/// <summary>
/// Computed physical-pixel placement for the fixed-envelope top capsule overlay and the
/// active visible capsule rect inside it.
/// </summary>
internal readonly record struct TopCapsuleEnvelopeLayout(
    int EnvelopeX,
    int EnvelopeY,
    int EnvelopeWidth,
    int EnvelopeHeight,
    int CapsuleOffsetX,
    int CapsuleOffsetY,
    int CapsuleWidth,
    int CapsuleHeight,
    int ShoulderPx)
{
    internal int ScreenLeft => EnvelopeX + CapsuleOffsetX;
    internal int ScreenTop => EnvelopeY + CapsuleOffsetY;
    internal int ScreenRight => EnvelopeX + CapsuleOffsetX + CapsuleWidth;
    internal int ScreenBottom => EnvelopeY + CapsuleOffsetY + CapsuleHeight;
}

/// <summary>
/// Unified geometry and window-region helpers for the top-docked hanging capsule silhouette
/// (concave quarter-circle top shoulders tangent to the monitor bezel + rounded bottom corners).
/// </summary>
internal static class TopCapsuleShapeGeometry
{
    internal const double ShoulderSizeDip = 12.0;
    internal const double MaxEnvelopeWidthDip = 496.0;
    internal const double MaxEnvelopeHeightDip = 336.0;
    internal const double FloatingTopOffsetDip = 8.0;

    private const int RGN_OR = 2;

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr hrgnDst, IntPtr hrgnSrc1, IntPtr hrgnSrc2, int iMode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, [MarshalAs(UnmanagedType.Bool)] bool bRedraw);

    /// <summary>
    /// Computes the fixed centered envelope bounds on a monitor and the exact window-relative
    /// and screen-space bounds of the currently visible capsule inside that envelope.
    /// </summary>
    internal static TopCapsuleEnvelopeLayout ComputeEnvelopeLayout(
        RectInt32 monitorOuterBounds,
        double scale,
        double capsuleTotalWidthDip,
        double capsuleHeightDip,
        double shoulderDip,
        double topOffsetDip)
    {
        double safeScale = scale > 0.25 ? scale : 1.0;
        double envWDip = Math.Max(MaxEnvelopeWidthDip, capsuleTotalWidthDip + 4.0);
        double envHDip = Math.Max(MaxEnvelopeHeightDip, capsuleHeightDip + topOffsetDip + 8.0);

        int envW = Math.Min(Math.Max(64, monitorOuterBounds.Width), Math.Max(64, (int)Math.Round(envWDip * safeScale)));
        int envH = Math.Min(Math.Max(32, monitorOuterBounds.Height), Math.Max(32, (int)Math.Round(envHDip * safeScale)));
        int envX = monitorOuterBounds.X + Math.Max(0, (monitorOuterBounds.Width - envW) / 2);
        int envY = monitorOuterBounds.Y;

        int capW = Math.Clamp((int)Math.Round(capsuleTotalWidthDip * safeScale), 24, envW);
        int capH = Math.Clamp((int)Math.Ceiling(capsuleHeightDip * safeScale), 4, envH);
        int offX = Math.Max(0, (envW - capW) / 2);
        int offY = Math.Clamp((int)Math.Round(topOffsetDip * safeScale), 0, Math.Max(0, envH - capH));
        int shPx = shoulderDip > 0.0 ? Math.Max(0, (int)Math.Round(shoulderDip * safeScale)) : 0;

        return new TopCapsuleEnvelopeLayout(envX, envY, envW, envH, offX, offY, capW, capH, shPx);
    }

    /// <summary>
    /// Clamps shoulder and bottom corner radii so the hanging outline never self-intersects
    /// at compact heights or narrow widths.
    /// </summary>
    internal static (double Shoulder, double BottomRadius) ClampRadii(
        double totalWidth,
        double height,
        double shoulderRadius,
        double bottomRadius)
    {
        if (totalWidth <= 0 || height <= 0) return (0.0, 0.0);
        double s = shoulderRadius <= 0.0
            ? 0.0
            : Math.Min(shoulderRadius, Math.Min(totalWidth * 0.25, height * 0.45));
        double bodyWidth = Math.Max(0.0, totalWidth - 2.0 * s);
        double maxBottomR = Math.Min(bodyWidth * 0.5, Math.Max(0.0, height - s));
        double r = Math.Clamp(bottomRadius, 0.0, maxBottomR);
        return (s, r);
    }

    /// <summary>
    /// Builds a single seamless closed <see cref="PathGeometry"/> spanning <paramref name="totalWidth"/>
    /// by <paramref name="height"/> with top-flush concave shoulders (when <paramref name="shoulderRadius"/> &gt; 0)
    /// and rounded bottom corners, avoiding subpixel DPI seams between shoulders and body.
    /// </summary>
    internal static PathGeometry BuildNotchOutlineGeometry(
        double totalWidth,
        double height,
        double shoulderRadius,
        double bottomRadius)
    {
        var (s, r) = ClampRadii(totalWidth, height, shoulderRadius, bottomRadius);
        var fig = new PathFigure
        {
            StartPoint = new Point(0, 0),
            IsClosed = true,
            IsFilled = true,
        };

        fig.Segments.Add(new LineSegment { Point = new Point(totalWidth, 0) });

        if (s > 0.01)
        {
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(totalWidth - s, s),
                Size = new Size(s, s),
                SweepDirection = SweepDirection.Counterclockwise,
                IsLargeArc = false,
            });
        }

        fig.Segments.Add(new LineSegment { Point = new Point(totalWidth - s, height - r) });

        if (r > 0.01)
        {
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(totalWidth - s - r, height),
                Size = new Size(r, r),
                SweepDirection = SweepDirection.Clockwise,
                IsLargeArc = false,
            });
        }

        fig.Segments.Add(new LineSegment { Point = new Point(s + r, height) });

        if (r > 0.01)
        {
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(s, height - r),
                Size = new Size(r, r),
                SweepDirection = SweepDirection.Clockwise,
                IsLargeArc = false,
            });
        }

        fig.Segments.Add(new LineSegment { Point = new Point(s, s) });

        if (s > 0.01)
        {
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(0, 0),
                Size = new Size(s, s),
                SweepDirection = SweepDirection.Counterclockwise,
                IsLargeArc = false,
            });
        }

        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        return geom;
    }

    /// <summary>
    /// Builds an open bottom-and-shoulder rim geometry (explicitly omitting the <c>y = 0</c> top edge)
    /// so light-colored hanging notches show a crisp rim without painting a line across the monitor bezel.
    /// </summary>
    internal static PathGeometry BuildNotchOpenRimGeometry(
        double totalWidth,
        double height,
        double shoulderRadius,
        double bottomRadius)
    {
        var (s, r) = ClampRadii(totalWidth, height, shoulderRadius, bottomRadius);
        double insetBottom = Math.Max(0.5, height - 0.5);
        double rClamped = Math.Min(r, Math.Max(0.0, insetBottom - s));

        var fig = new PathFigure
        {
            StartPoint = new Point(totalWidth, 0.5),
            IsClosed = false,
            IsFilled = false,
        };

        if (s > 0.01)
        {
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(totalWidth - s, s),
                Size = new Size(s, s),
                SweepDirection = SweepDirection.Counterclockwise,
                IsLargeArc = false,
            });
        }

        fig.Segments.Add(new LineSegment { Point = new Point(totalWidth - s, insetBottom - rClamped) });

        if (rClamped > 0.01)
        {
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(totalWidth - s - rClamped, insetBottom),
                Size = new Size(rClamped, rClamped),
                SweepDirection = SweepDirection.Clockwise,
                IsLargeArc = false,
            });
        }

        fig.Segments.Add(new LineSegment { Point = new Point(s + rClamped, insetBottom) });

        if (rClamped > 0.01)
        {
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(s, insetBottom - rClamped),
                Size = new Size(rClamped, rClamped),
                SweepDirection = SweepDirection.Clockwise,
                IsLargeArc = false,
            });
        }

        fig.Segments.Add(new LineSegment { Point = new Point(s, s) });

        if (s > 0.01)
        {
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(0, 0.5),
                Size = new Size(s, s),
                SweepDirection = SweepDirection.Counterclockwise,
                IsLargeArc = false,
            });
        }

        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        return geom;
    }

    /// <summary>
    /// Restricts the fixed-envelope HWND hit-test and clipping region strictly to the active
    /// capsule silhouette so all surrounding transparent space passes clicks cleanly to apps below.
    /// </summary>
    internal static void ApplyCapsuleWindowRegion(IntPtr hwnd, TopCapsuleEnvelopeLayout layout)
    {
        if (hwnd == IntPtr.Zero) return;
        int x0 = layout.CapsuleOffsetX;
        int y0 = layout.CapsuleOffsetY;
        int x1 = x0 + layout.CapsuleWidth;
        int y1 = y0 + layout.CapsuleHeight;
        int s = layout.ShoulderPx;

        if (s > 0 && layout.CapsuleWidth > s * 2 && layout.CapsuleHeight > s + 2)
        {
            IntPtr topStrip = IntPtr.Zero;
            IntPtr bodyRect = IntPtr.Zero;
            IntPtr combined = IntPtr.Zero;
            try
            {
                topStrip = CreateRectRgn(x0, y0, x1, y0 + s + 1);
                bodyRect = CreateRectRgn(x0 + s, y0, x1 - s, y1);
                if (topStrip == IntPtr.Zero || bodyRect == IntPtr.Zero) return;

                combined = CreateRectRgn(0, 0, 0, 0);
                if (combined == IntPtr.Zero) return;

                int res = CombineRgn(combined, topStrip, bodyRect, RGN_OR);
                if (res == 0)
                {
                    DeleteObject(combined);
                    combined = IntPtr.Zero;
                    return;
                }

                if (SetWindowRgn(hwnd, combined, true) != 0)
                    combined = IntPtr.Zero;
            }
            catch { }
            finally
            {
                if (topStrip != IntPtr.Zero) DeleteObject(topStrip);
                if (bodyRect != IntPtr.Zero) DeleteObject(bodyRect);
                if (combined != IntPtr.Zero) DeleteObject(combined);
            }
            return;
        }

        IntPtr rectRgn = IntPtr.Zero;
        try
        {
            rectRgn = CreateRectRgn(x0, y0, x1, y1);
            if (rectRgn != IntPtr.Zero && SetWindowRgn(hwnd, rectRgn, true) != 0)
                rectRgn = IntPtr.Zero;
        }
        catch { }
        finally
        {
            if (rectRgn != IntPtr.Zero) DeleteObject(rectRgn);
        }
    }

    internal static void ClearWindowRegion(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try { SetWindowRgn(hwnd, IntPtr.Zero, true); } catch { }
    }
}

/// <summary>
/// Snapshot of a visible top-level window on the target monitor, ordered front-to-back in Z-order.
/// </summary>
internal readonly record struct TopCapsuleWindowSnapshot(
    int Left,
    int Top,
    int Right,
    int Bottom,
    string ClassName,
    bool IsZoomed,
    bool IsFramed,
    bool IsTopmost,
    bool IsSnapped,
    bool IsOwnProcess = false);

/// <summary>
/// Evaluated screen occlusion state for the monitor hosting the top capsule.
/// </summary>
internal readonly record struct TopCapsuleMonitorState(bool IsFullscreen, bool IsMaximizedOrSnapped);

/// <summary>
/// Accurate Z-order monitor state detector covering fullscreen video/games (including F11 browsers),
/// third-party maximized and top-center snapped windows, small floating dialogs/PiP overlays, and
/// Win+D Show Desktop elevation.
/// </summary>
internal static class TopCapsuleScreenState
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const nint WS_CAPTION = 0x00C00000;
    private const nint WS_THICKFRAME = 0x00040000;
    private const nint WS_EX_TOPMOST = 0x00000008;
    private const nint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int DWMWA_CLOAKED = 14;

    private static volatile bool s_isWindowArrangedUnavailable;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowArranged(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out uint pvAttribute, int cbAttribute);

    internal static TopCapsuleMonitorState QueryMonitorScreenState(IntPtr selfHwnd, RectInt32 monitorOuterBounds)
    {
        if (selfHwnd == IntPtr.Zero || monitorOuterBounds.Width <= 0 || monitorOuterBounds.Height <= 0)
            return default;

        IntPtr targetMonitor = MonitorFromWindow(selfHwnd, MONITOR_DEFAULTTONEAREST);
        if (targetMonitor == IntPtr.Zero) return default;

        uint selfPid = unchecked((uint)Environment.ProcessId);
        var list = new List<TopCapsuleWindowSnapshot>(24);
        var classBuf = new StringBuilder(64);
        try
        {
            EnumWindows((hwnd, lParam) =>
            {
                if (hwnd == selfHwnd) return true;
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out uint cloaked, sizeof(uint)) == 0 && cloaked != 0)
                    return true;
                if (MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) != targetMonitor)
                    return true;
                if (!GetWindowRect(hwnd, out var rc) || rc.Right <= rc.Left || rc.Bottom <= rc.Top)
                    return true;

                classBuf.Clear();
                int len = GetClassName(hwnd, classBuf, classBuf.Capacity);
                string cls = len > 0 ? classBuf.ToString() : string.Empty;

                nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
                bool isDesktop = IsDesktopShellClass(cls);
                if (!isDesktop && (ex & WS_EX_TOOLWINDOW) != 0)
                    return true;

                nint style = GetWindowLongPtr(hwnd, GWL_STYLE);
                bool isFramed = (style & (WS_CAPTION | WS_THICKFRAME)) != 0;
                bool isTopmost = (ex & WS_EX_TOPMOST) != 0;
                bool isZoomed = !isDesktop && IsZoomed(hwnd);
                bool isSnapped = !isDesktop && SafeIsWindowArranged(hwnd);
                GetWindowThreadProcessId(hwnd, out uint pid);
                bool isOwnProcess = !isDesktop && pid == selfPid;

                list.Add(new TopCapsuleWindowSnapshot(
                    rc.Left, rc.Top, rc.Right, rc.Bottom,
                    cls, isZoomed, isFramed, isTopmost, isSnapped, isOwnProcess));
                return true;
            }, IntPtr.Zero);
        }
        catch { }

        return EvaluateScreenState(
            list,
            monitorOuterBounds.X,
            monitorOuterBounds.Y,
            monitorOuterBounds.X + monitorOuterBounds.Width,
            monitorOuterBounds.Y + monitorOuterBounds.Height);
    }

    internal static TopCapsuleMonitorState EvaluateScreenState(
        IReadOnlyList<TopCapsuleWindowSnapshot> windowsInZOrder,
        int monLeft,
        int monTop,
        int monRight,
        int monBottom)
    {
        if (windowsInZOrder.Count == 0 || monRight <= monLeft || monBottom <= monTop)
            return default;

        int midX = monLeft + (monRight - monLeft) / 2;
        bool foundFrontApp = false;
        bool isFullscreen = false;
        bool isMaximizedOrSnapped = false;

        foreach (var w in windowsInZOrder)
        {
            if (IsDesktopShellClass(w.ClassName))
            {
                if (w.Left <= monLeft + 4 && w.Top <= monTop + 4 && w.Right >= monRight - 4 && w.Bottom >= monBottom - 4)
                    break;
                continue;
            }
            if (IsTaskbarShellClass(w.ClassName)) continue;

            bool coversMonitor = w.Left <= monLeft + 2
                && w.Top <= monTop + 2
                && w.Right >= monRight - 2
                && w.Bottom >= monBottom - 2;
            bool exactMonitor = w.Left <= monLeft
                && w.Top <= monTop
                && w.Right >= monRight
                && w.Bottom >= monBottom;

            if (!foundFrontApp)
            {
                if (!w.IsTopmost || coversMonitor)
                {
                    foundFrontApp = true;
                    isFullscreen = coversMonitor && (!w.IsZoomed || (!w.IsFramed && exactMonitor));
                    // When the user is actively interacting with Yuyue's own maximized window
                    // (e.g. configuring Top Capsule in Settings), do not squash the capsule into a slim line.
                    if (w.IsOwnProcess && !isFullscreen)
                        return new TopCapsuleMonitorState(false, false);
                }
            }

            if (w.IsOwnProcess)
                continue;

            if (w.IsZoomed || coversMonitor)
            {
                isMaximizedOrSnapped = true;
            }
            else if (w.IsSnapped
                && w.Top <= monTop + 16
                && w.Left < midX + 40
                && w.Right > midX - 40)
            {
                isMaximizedOrSnapped = true;
            }
        }

        return new TopCapsuleMonitorState(isFullscreen, isMaximizedOrSnapped);
    }

    private static bool IsDesktopShellClass(string className) =>
        string.Equals(className, "Progman", StringComparison.OrdinalIgnoreCase)
        || string.Equals(className, "WorkerW", StringComparison.OrdinalIgnoreCase);

    private static bool IsTaskbarShellClass(string className) =>
        string.Equals(className, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
        || string.Equals(className, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase)
        || string.Equals(className, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase);

    private static bool SafeIsWindowArranged(IntPtr hwnd)
    {
        if (s_isWindowArrangedUnavailable) return false;
        try
        {
            return IsWindowArranged(hwnd);
        }
        catch (EntryPointNotFoundException)
        {
            s_isWindowArrangedUnavailable = true;
            return false;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Deterministic hover-dwell and post-dismiss suppression state machine for the top capsule.
/// Fires once after the pointer stays inside the top hover zone for the dwell period, resets on
/// exit, and suppresses immediate re-expansion after manual collapse until the pointer leaves.
/// </summary>
internal sealed class TopCapsuleHoverDwell
{
    private long? _enteredAtMs;
    private bool _fired;
    private bool _blockedUntilLeave;

    internal bool IsBlockedUntilLeave => _blockedUntilLeave;

    internal void BlockUntilLeave()
    {
        _blockedUntilLeave = true;
        _enteredAtMs = null;
        _fired = false;
    }

    internal void Reset()
    {
        _enteredAtMs = null;
        _fired = false;
        _blockedUntilLeave = false;
    }

    internal bool Update(bool inside, long nowMs, long dwellMs)
    {
        if (!inside)
        {
            _enteredAtMs = null;
            _fired = false;
            _blockedUntilLeave = false;
            return false;
        }
        if (_blockedUntilLeave || _fired)
            return false;

        if (_enteredAtMs is null)
        {
            _enteredAtMs = nowMs;
            if (dwellMs <= 0)
            {
                _fired = true;
                return true;
            }
            return false;
        }

        if (nowMs - _enteredAtMs.Value >= dwellMs)
        {
            _fired = true;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Evaluates whether a screen-space pointer sits inside the top capsule hover target,
    /// extending all the way up to <paramref name="monitorTop"/> so top-edge pointer slams
    /// reliably reach floating or slim-dodged capsules.
    /// </summary>
    internal static bool IsPointInTopHoverZone(
        int px,
        int py,
        int winLeft,
        int winTop,
        int winRight,
        int winBottom,
        int monitorTop,
        int horizontalPaddingPx = 8)
    {
        int topBound = Math.Min(monitorTop, winTop);
        return px >= winLeft - horizontalPaddingPx
            && px <= winRight + horizontalPaddingPx
            && py >= topBound
            && py <= winBottom + 6;
    }
}
