using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;
using Yuyue.Core;
using Yuyue.Design;
using Yuyue.Reader;

namespace Yuyue.UI.Shell;

/// <summary>
/// Borderless topmost non-activating Desktop Book-Lyrics window for Windows 11.
/// Renders the flippable hardcover card (<c>#FFFFFF</c> light / <c>#16171A</c> dark) with blind-deboss
/// spine crease, recessed paper fore-edge, click-to-flip utility tray (摘录 / 穿透 / 回原书 / 样式),
/// dedicated vertical <c>竖笺</c> (<c>margin</c>) side card, on-demand 4-column Quick Sheet,
/// 1:1 drag + <c>caption_clamp_frame</c> magnetic snap, <c>WS_EX_TRANSPARENT</c> click-through lock,
/// Cursor Dodge (16% fade), and Alt-key bilingual peek. Global <c>Alt+Shift+D/L/M/B</c> hotkeys are
/// registered on <see cref="SystemIntegrationService"/>'s resident message window so they remain active
/// even when this window is hidden.
/// </summary>
public sealed class DesktopCaptionWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const nint WS_EX_LAYERED = 0x00080000;
    private const nint WS_EX_TRANSPARENT = 0x00000020;
    private const nint WS_EX_TOOLWINDOW = 0x00000080;
    private const nint WS_EX_TOPMOST = 0x00000008;
    private const nint WS_EX_NOACTIVATE = 0x08000000;
    private const uint LWA_ALPHA = 0x00000002;
    private const int VK_MENU = 0x12;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref uint pvAttribute, int cbAttribute);

    private sealed class TransparentSystemBackdrop : SystemBackdrop
    {
        private global::Windows.UI.Composition.Compositor? _compositor;
        private global::Windows.UI.Composition.CompositionColorBrush? _brush;
        private nint _dispatcherQueueController;

        [StructLayout(LayoutKind.Sequential)]
        private struct DispatcherQueueOptions
        {
            internal int dwSize;
            internal int threadType;
            internal int apartmentType;
        }

        [DllImport("CoreMessaging.dll")]
        private static extern int CreateDispatcherQueueController(
            DispatcherQueueOptions options,
            out nint dispatcherQueueController);

        protected override void OnTargetConnected(
            Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop connectedTarget,
            XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);
            if (global::Windows.System.DispatcherQueue.GetForCurrentThread() is null)
            {
                var opts = new DispatcherQueueOptions
                {
                    dwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
                    threadType = 2,
                    apartmentType = 2,
                };
                CreateDispatcherQueueController(opts, out _dispatcherQueueController);
            }
            _compositor ??= new global::Windows.UI.Composition.Compositor();
            _brush ??= _compositor.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
            connectedTarget.SystemBackdrop = _brush;
        }

        protected override void OnTargetDisconnected(
            Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            disconnectedTarget.SystemBackdrop = null;
            _brush?.Dispose();
            _brush = null;
            _compositor?.Dispose();
            _compositor = null;
            base.OnTargetDisconnected(disconnectedTarget);
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private readonly LibraryService _library;
    private readonly DesktopCaptionService _service = DesktopCaptionService.Shared;
    private readonly Grid _root = new();
    private readonly Border _cardBorder = new();
    private readonly Grid _cardBody = new();
    private readonly Border _quickSheetHost = new();
    private readonly Grid _webHost = new();
    private readonly WebView2 _webView = new();
    private readonly Border _dragOverlay = new();
    private readonly DispatcherTimer _cursorTimer = new() { Interval = System.TimeSpan.FromMilliseconds(80) };

    private FrameworkElement? _coverFront;
    private FrameworkElement? _coverBack;
    private FrameworkElement? _cornerActions;
    private Button? _shelfCornerBtn;
    private readonly List<UIElement> _hoverChrome = [];
    private Image? _coverImage;
    private TextBlock? _coverFallbackTitle;
    private TextBlock? _coverFallbackAuthor;
    private Border? _coverSurface;
    private Border? _coverInsetFrame;
    private TextBlock? _kickerText;
    private TextBlock? _timeText;
    private Border? _progressFill;
    private Button? _playBtn;
    private Button? _prevBtn;
    private Button? _nextBtn;
    private Button? _speedBtn;
    private Button? _markTileBtn;
    private Button? _jumpTileBtn;
    private TextBlock? _jumpTileLabel;
    private Button? _verticalMarkBtn;

    private bool _webReady;
    private bool _closed;
    private bool? _builtVertical;
    private bool? _builtShowCover;
    private bool? _builtIdle;
    private CaptionBackdropPreset? _builtBackdrop;
    private bool _coverFlipped;
    private bool _hovered;
    private bool _quickSheetOpen;
    private bool _bookPickerOpen;
    private string _pickerQuery = "";
    private CaptionBookFilter _pickerFilter = CaptionBookFilter.All;
    private TextBox? _pickerSearchBox;
    private ScrollViewer? _pickerChipsScroll;
    private StackPanel? _pickerChipsHost;
    private StackPanel? _pickerListHost;
    private TextBlock? _pickerCountText;
    private bool _cursorDodging;
    private bool _dragging;
    private string? _loadedCoverPath;
    private POINT _dragStartCursor;
    private PointInt32 _dragStartWinPos;

    private bool HasOpenPopover => _quickSheetOpen || _bookPickerOpen;

    public DesktopCaptionWindow(LibraryService library)
    {
        _library = library;
        Title = L10n.T("语阅 · 桌面书词");
        _service.RefreshCatalogInBackground();

        BuildVisualTree();
        ConfigureWindowStyles();
        SyncGeometry(snap: false);
        RefreshCardChrome();
        BindServiceEvents();
        _service.SetOverlayOpen(true);

        _cursorTimer.Tick += OnCursorPollTick;
        _cursorTimer.Start();

        Closed += OnWindowClosed;
        _ = InitWebViewAsync();
    }

    public void ApplyAppearance()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            RebuildCardLayout(DesktopCaptionService.GetStyleMeta(_service.Settings.Style).IsVertical);
            if (_quickSheetOpen)
        {
            var sheetBg = IsDarkTheme ? Color.FromArgb(255, 22, 23, 26) : Colors.White;
            _quickSheetHost.Background = new SolidColorBrush(sheetBg);
            RebuildQuickSheet();
        }
            else if (_bookPickerOpen) RebuildBookPicker();
            RefreshCardChrome();
            PushFullState(animateLine: false);
        });
    }

    private bool IsDarkTheme => ThemeHelper.IsDark(_library.Prefs.ToElementTheme());

    private sealed record BackdropPalette(
        bool DarkSurface,
        Color Fill,
        Color Border,
        Color Ink,
        Color Muted,
        Color Pill,
        Color Hairline,
        Color Accent);

    private BackdropPalette ResolveBackdrop(bool hovered)
    {
        double baseOp = Math.Clamp(_service.BackdropOpacity, 0.45, 0.96);
        double op = Math.Clamp(hovered ? baseOp + 0.12 : baseOp, 0.45, 0.96);
        byte a = (byte)Math.Round(op * 255.0);
        bool sysDark = IsDarkTheme;

        return _service.Backdrop switch
        {
            CaptionBackdropPreset.Obsidian => new BackdropPalette(
                DarkSurface: true,
                Fill: Color.FromArgb(a, 18, 20, 26),
                Border: Color.FromArgb((byte)(hovered ? 44 : 28), 255, 255, 255),
                Ink: Color.FromArgb(255, 248, 250, 252),
                Muted: Color.FromArgb(168, 244, 244, 245),
                Pill: Color.FromArgb(36, 255, 255, 255),
                Hairline: Color.FromArgb(40, 255, 255, 255),
                Accent: Color.FromArgb(255, 243, 201, 105)),
            CaptionBackdropPreset.Paper => new BackdropPalette(
                DarkSurface: false,
                Fill: Color.FromArgb(a, 248, 243, 233),
                Border: Color.FromArgb((byte)(hovered ? 62 : 38), 124, 90, 56),
                Ink: Color.FromArgb(255, 38, 32, 25),
                Muted: Color.FromArgb(158, 58, 47, 36),
                Pill: Color.FromArgb(22, 58, 47, 36),
                Hairline: Color.FromArgb(34, 124, 90, 56),
                Accent: Color.FromArgb(255, 140, 94, 52)),
            CaptionBackdropPreset.Pine => new BackdropPalette(
                DarkSurface: true,
                Fill: Color.FromArgb(a, 21, 35, 29),
                Border: Color.FromArgb((byte)(hovered ? 56 : 36), 214, 236, 224),
                Ink: Color.FromArgb(255, 241, 240, 232),
                Muted: Color.FromArgb(168, 226, 232, 224),
                Pill: Color.FromArgb(34, 214, 236, 224),
                Hairline: Color.FromArgb(40, 214, 236, 224),
                Accent: Color.FromArgb(255, 110, 231, 183)),
            CaptionBackdropPreset.Indigo => new BackdropPalette(
                DarkSurface: true,
                Fill: Color.FromArgb(a, 22, 31, 47),
                Border: Color.FromArgb((byte)(hovered ? 56 : 36), 186, 216, 255),
                Ink: Color.FromArgb(255, 238, 245, 255),
                Muted: Color.FromArgb(168, 206, 222, 245),
                Pill: Color.FromArgb(34, 186, 216, 255),
                Hairline: Color.FromArgb(40, 186, 216, 255),
                Accent: Color.FromArgb(255, 125, 211, 252)),
            _ => sysDark
                ? new BackdropPalette(
                    DarkSurface: true,
                    Fill: Color.FromArgb(a, 26, 28, 35),
                    Border: Color.FromArgb((byte)(hovered ? 44 : 28), 255, 255, 255),
                    Ink: Color.FromArgb(255, 244, 244, 245),
                    Muted: Color.FromArgb(168, 244, 244, 245),
                    Pill: Color.FromArgb(36, 255, 255, 255),
                    Hairline: Color.FromArgb(40, 255, 255, 255),
                    Accent: Color.FromArgb(255, 92, 232, 167))
                : new BackdropPalette(
                    DarkSurface: false,
                    Fill: Color.FromArgb(a, 246, 246, 249),
                    Border: Color.FromArgb((byte)(hovered ? 34 : 21), 24, 24, 27),
                    Ink: Color.FromArgb(255, 20, 23, 31),
                    Muted: Color.FromArgb(158, 30, 31, 34),
                    Pill: Color.FromArgb(22, 24, 24, 27),
                    Hairline: Color.FromArgb(28, 24, 24, 27),
                    Accent: Color.FromArgb(255, 5, 150, 105)),
        };
    }

    private static Color SwatchColor(CaptionBackdropPreset preset) => preset switch
    {
        CaptionBackdropPreset.Obsidian => Color.FromArgb(255, 24, 27, 36),
        CaptionBackdropPreset.Paper => Color.FromArgb(255, 244, 237, 224),
        CaptionBackdropPreset.Pine => Color.FromArgb(255, 26, 44, 36),
        CaptionBackdropPreset.Indigo => Color.FromArgb(255, 26, 36, 54),
        _ => Color.FromArgb(255, 236, 240, 246),
    };

    private static (Color Surface, Color Ink, Color Frame) ClothToneForKey(string key)
    {
        (Color, Color, Color)[] palette =
        [
            (Color.FromArgb(255, 26, 36, 29), Color.FromArgb(242, 236, 234, 225), Color.FromArgb(56, 236, 234, 225)),
            (Color.FromArgb(255, 207, 196, 182), Color.FromArgb(242, 30, 26, 22), Color.FromArgb(60, 30, 26, 22)),
            (Color.FromArgb(255, 39, 50, 61), Color.FromArgb(242, 238, 240, 243), Color.FromArgb(56, 238, 240, 243)),
            (Color.FromArgb(255, 66, 30, 34), Color.FromArgb(242, 242, 235, 224), Color.FromArgb(56, 242, 235, 224)),
            (Color.FromArgb(255, 38, 40, 45), Color.FromArgb(242, 238, 239, 242), Color.FromArgb(56, 238, 239, 242)),
        ];
        // FNV-1a 64-bit deterministic hash (never process-random string.GetHashCode()).
        ulong hash = 14695981039346656037UL;
        foreach (byte b in Encoding.UTF8.GetBytes(string.IsNullOrEmpty(key) ? "yuyue" : key))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        return palette[hash % (ulong)palette.Length];
    }

    private void BuildVisualTree()
    {
        _root.Background = new SolidColorBrush(Colors.Transparent);
        _root.PointerEntered += (_, _) => SetHovered(true);
        _root.PointerExited += (_, _) => { if (!HasOpenPopover && !_coverFlipped) SetHovered(false); };

        _webView.DefaultBackgroundColor = Colors.Transparent;
        _dragOverlay.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        AttachDragHandlers(_dragOverlay);
        _webHost.Children.Add(_webView);
        _webHost.Children.Add(_dragOverlay);

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Spacing = 0,
            Padding = new Thickness(12, 8, 12, 14),
        };

        _quickSheetHost.Visibility = Visibility.Collapsed;
        _quickSheetHost.Margin = new Thickness(0, 0, 0, 12);
        _quickSheetHost.CornerRadius = new CornerRadius(18);
        _quickSheetHost.Padding = new Thickness(14);
        _quickSheetHost.Width = 420;
        _quickSheetHost.BorderThickness = new Thickness(1);
        RebuildQuickSheet();
        stack.Children.Add(_quickSheetHost);

        _cardBorder.CornerRadius = new CornerRadius(20);
        _cardBorder.BorderThickness = new Thickness(1);
        _cardBorder.Child = _cardBody;
        AttachDragHandlers(_cardBorder);
        stack.Children.Add(_cardBorder);

        _root.Children.Add(stack);
        Content = _root;
        RebuildCardLayout(DesktopCaptionService.GetStyleMeta(_service.Settings.Style).IsVertical);
    }

    private void RebuildCardLayout(bool vertical)
    {
        if (_webHost.Parent is Panel prevParent) prevParent.Children.Remove(_webHost);
        _cardBody.Children.Clear();
        _cardBody.RowDefinitions.Clear();
        _cardBody.ColumnDefinitions.Clear();
        _hoverChrome.Clear();
        _builtVertical = vertical;
        bool isIdle = !_service.IsSessionActive;
        _builtIdle = isIdle;
        bool showCover = _service.EffectiveShowCover;
        _builtShowCover = showCover;
        _builtBackdrop = _service.Backdrop;
        _coverFlipped = false;
        _markTileBtn = null;
        _jumpTileBtn = null;
        _jumpTileLabel = null;
        _verticalMarkBtn = null;
        _shelfCornerBtn = null;

        bool sysDark = IsDarkTheme;
        var pal = ResolveBackdrop(hovered: _hovered || HasOpenPopover || _coverFlipped || isIdle);
        bool dark = pal.DarkSurface;
        var sheetBg = sysDark ? Color.FromArgb(255, 22, 23, 26) : Colors.White;
        var sheetBorder = sysDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(24, 24, 24, 27);
        var ink = pal.Ink;
        var muted = pal.Muted;
        var pill = pal.Pill;
        var hairline = pal.Hairline;

        _quickSheetHost.Background = new SolidColorBrush(sheetBg);
        _quickSheetHost.BorderBrush = new SolidColorBrush(sheetBorder);

        if (isIdle)
        {
            _coverFront = null;
            _coverBack = null;
            _coverImage = null;
            _coverFallbackTitle = null;
            _coverFallbackAuthor = null;
            _coverSurface = null;
            _coverInsetFrame = null;
            _kickerText = null;
            _timeText = null;
            _progressFill = null;
            _playBtn = null;
            _prevBtn = null;
            _nextBtn = null;
            _speedBtn = null;
            _cornerActions = null;
            BuildIdleCardLayout(vertical, pal);
            UpdateChromeVisibility();
            return;
        }

        if (vertical)
        {
            _cardBorder.Padding = new Thickness(showCover ? 14 : 10, 12, showCover ? 14 : 10, 10);
            _cardBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(showCover ? 46 : 28) });
            _cardBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            _cardBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _cardBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(9) });
            _cardBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            if (showCover)
            {
                var headerCover = new Grid { ColumnSpacing = 8 };
                headerCover.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                headerCover.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                headerCover.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var miniCover = BuildCoverArt(width: 30, height: 42, cornerRight: 4, mini: true);
                miniCover.Tapped += (_, e) => { e.Handled = true; ToggleCoverFlip(); };
                ToolTipService.SetToolTip(miniCover, L10n.T("点击展开伴听工具"));
                headerCover.Children.Add(miniCover);

                var metaCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
                _kickerText = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(ink), TextTrimming = TextTrimming.CharacterEllipsis };
                _timeText = new TextBlock { FontSize = 10, Foreground = new SolidColorBrush(muted), TextTrimming = TextTrimming.CharacterEllipsis };
                metaCol.Children.Add(_kickerText);
                metaCol.Children.Add(_timeText);
                metaCol.Tapped += (_, e) => { e.Handled = true; ToggleBookPicker(); };
                ToolTipService.SetToolTip(metaCol, L10n.T("切换书籍 / 书单"));
                _hoverChrome.Add(metaCol);
                Grid.SetColumn(metaCol, 1);
                headerCover.Children.Add(metaCol);

                var closeBtn = MakeFlatIconBtn("✕", muted, 24, 10.5, L10n.T("隐藏桌面书词"), Close);
                _cornerActions = closeBtn;
                _hoverChrome.Add(closeBtn);
                Grid.SetColumn(closeBtn, 2);
                headerCover.Children.Add(closeBtn);

                var headerTools = new Grid { Visibility = Visibility.Collapsed };
                for (int i = 0; i < 5; i++)
                    headerTools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var vShelfBtn = MakeFlatIconBtn(
                    YYIcons.Make("shelf", size: 13.5, stroke: new SolidColorBrush(ink), filled: false),
                    28,
                    L10n.T("切换书籍 / 书单"),
                    ToggleBookPicker);
                Grid.SetColumn(vShelfBtn, 0);
                headerTools.Children.Add(vShelfBtn);
                (string Glyph, string Tip, Action Run)[] vTools =
                [
                    ("☆", L10n.T("金句划线"), () => _service.TriggerMarkHeard()),
                    ("🔒", L10n.T("锁定穿透"), () => _service.SetLocked(true)),
                    ("≡", L10n.T("样式与调校"), ToggleQuickSheet),
                    ("✕", L10n.T("返回封面"), ToggleCoverFlip),
                ];
                for (int i = 0; i < vTools.Length; i++)
                {
                    var tool = vTools[i];
                    var b = MakeFlatIconBtn(tool.Glyph, ink, 28, 11.5, tool.Tip, tool.Run);
                    if (i == 0) _verticalMarkBtn = b;
                    Grid.SetColumn(b, i + 1);
                    headerTools.Children.Add(b);
                }

                _coverFront = headerCover;
                _coverBack = headerTools;
                _cardBody.Children.Add(headerCover);
                _cardBody.Children.Add(headerTools);
            }
            else
            {
                _coverFront = null;
                _coverBack = null;
                _coverImage = null;
                _coverFallbackTitle = null;
                _coverFallbackAuthor = null;
                _coverSurface = null;
                _coverInsetFrame = null;
                _kickerText = null;
                _timeText = null;

                var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 2 };
                _shelfCornerBtn = MakeFlatIconBtn(
                    YYIcons.Make("shelf", size: 13.5, stroke: new SolidColorBrush(muted), filled: false),
                    24,
                    L10n.T("切换书籍 / 书单"),
                    ToggleBookPicker);
                bar.Children.Add(_shelfCornerBtn);
                bar.Children.Add(MakeFlatIconBtn("≡", muted, 24, 11.5, L10n.T("样式与调校"), ToggleQuickSheet));
                bar.Children.Add(MakeFlatIconBtn("✕", muted, 24, 10.5, L10n.T("隐藏桌面书词"), Close));
                _cornerActions = bar;
                _hoverChrome.Add(bar);
                _cardBody.Children.Add(bar);
            }

            var topRule = new Grid { Height = 2, VerticalAlignment = VerticalAlignment.Bottom };
            topRule.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(hairline) });
            _progressFill = new Border { Width = 72, Height = 2, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(1), Background = new SolidColorBrush(ink) };
            topRule.Children.Add(_progressFill);
            _hoverChrome.Add(topRule);
            Grid.SetRow(topRule, 1);
            _cardBody.Children.Add(topRule);

            _webHost.Margin = new Thickness(0, 4, 0, 4);
            Grid.SetRow(_webHost, 2);
            _cardBody.Children.Add(_webHost);

            var botLine = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(hairline) };
            _hoverChrome.Add(botLine);
            Grid.SetRow(botLine, 3);
            _cardBody.Children.Add(botLine);

            var foot = new Grid();
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var leftBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, HorizontalAlignment = showCover ? HorizontalAlignment.Left : HorizontalAlignment.Center };
            _prevBtn = MakeFlatIconBtn("⏮", muted, 24, 10.5, L10n.T("上一句"), () => _service.TriggerSkipPrevious());
            leftBtns.Children.Add(_prevBtn);
            _playBtn = MakePlayPillBtn(ink, pill, 28, 10.5);
            leftBtns.Children.Add(_playBtn);
            _nextBtn = MakeFlatIconBtn("⏭", muted, 24, 10.5, L10n.T("下一句"), () => _service.TriggerSkipNext());
            leftBtns.Children.Add(_nextBtn);
            if (showCover)
            {
                foot.Children.Add(leftBtns);
                _speedBtn = MakeSpeedPillBtn(ink, pill, compact: true);
                Grid.SetColumn(_speedBtn, 2);
                foot.Children.Add(_speedBtn);
            }
            else
            {
                _speedBtn = null;
                Grid.SetColumnSpan(leftBtns, 3);
                foot.Children.Add(leftBtns);
            }
            _hoverChrome.Add(foot);
            Grid.SetRow(foot, 4);
            _cardBody.Children.Add(foot);
            UpdateChromeVisibility();
            return;
        }

        // Horizontal frosted glass desktop lyrics + optional spotless standing hardcover
        _cardBorder.Padding = new Thickness(showCover ? 22 : 24, showCover ? 14 : 12, 24, showCover ? 12 : 10);
        _cardBody.ColumnSpacing = showCover ? 26 : 0;
        if (showCover)
        {
            _cardBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
            _cardBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var leftCol = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var bookStage = new Grid { Width = 113, Height = 152 };
            var front = BuildCoverArt(width: 110, height: 152, cornerRight: 6, mini: false);
            front.Tapped += (_, e) => { e.Handled = true; ToggleCoverFlip(); };
            ToolTipService.SetToolTip(front, L10n.T("点击翻转查看伴听工具"));
            var back = BuildBackUtilityFace(dark, ink, muted);
            back.Visibility = Visibility.Collapsed;
            _coverFront = front;
            _coverBack = back;
            bookStage.Children.Add(front);
            bookStage.Children.Add(back);
            leftCol.Children.Add(bookStage);

            // Pinpoint floor contact hairline strictly underneath the standing book
            var floorBrush = new RadialGradientBrush();
            floorBrush.GradientStops.Add(new GradientStop { Color = Color.FromArgb((byte)(dark ? 150 : 50), 0, 0, 0), Offset = 0 });
            floorBrush.GradientStops.Add(new GradientStop { Color = Colors.Transparent, Offset = 1 });
            leftCol.Children.Add(new Border
            {
                Width = 102,
                Height = 3,
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = floorBrush,
                IsHitTestVisible = false,
            });

            // Hover-only progress rule + timestamp underneath the cover
            var underCoverChrome = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
            var track = new Grid { Width = 112, Height = 2, Margin = new Thickness(0, 7, 0, 0) };
            track.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(hairline) });
            _progressFill = new Border
            {
                Width = 28,
                Height = 2,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(1),
                Background = new SolidColorBrush(ink),
            };
            track.Children.Add(_progressFill);
            underCoverChrome.Children.Add(track);

            _timeText = new TextBlock
            {
                Margin = new Thickness(0, 4, 0, 0),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(muted),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            underCoverChrome.Children.Add(_timeText);
            _hoverChrome.Add(underCoverChrome);
            leftCol.Children.Add(underCoverChrome);
            _cardBody.Children.Add(leftCol);
        }
        else
        {
            _coverFront = null;
            _coverBack = null;
            _coverImage = null;
            _coverFallbackTitle = null;
            _coverFallbackAuthor = null;
            _coverSurface = null;
            _coverInsetFrame = null;
            _progressFill = null;
            _timeText = null;
            _cardBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var rightCol = new Grid();
        rightCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        rightCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rightCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _kickerText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(muted),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var kickerBtn = new Button
        {
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Content = _kickerText,
        };
        ToolTipService.SetToolTip(kickerBtn, L10n.T("切换书籍 / 书单"));
        kickerBtn.Click += (_, _) => ToggleBookPicker();
        topRow.Children.Add(kickerBtn);
        var cornerBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        _shelfCornerBtn = MakeFlatIconBtn(
            YYIcons.Make("shelf", size: 13.5, stroke: new SolidColorBrush(muted), filled: false),
            24,
            L10n.T("切换书籍 / 书单"),
            ToggleBookPicker);
        cornerBar.Children.Add(_shelfCornerBtn);
        cornerBar.Children.Add(MakeFlatIconBtn("≡", muted, 24, 11.5, L10n.T("样式与调校"), ToggleQuickSheet));
        cornerBar.Children.Add(MakeFlatIconBtn("✕", muted, 24, 10.5, L10n.T("隐藏桌面书词"), Close));
        _cornerActions = cornerBar;
        Grid.SetColumn(cornerBar, 1);
        topRow.Children.Add(cornerBar);
        _hoverChrome.Add(topRow);
        rightCol.Children.Add(topRow);

        _webHost.Margin = new Thickness(0, 2, 0, 2);
        Grid.SetRow(_webHost, 1);
        rightCol.Children.Add(_webHost);

        var ctrl = new Grid();
        var transport = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = showCover ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            Margin = showCover ? new Thickness(-6, 0, 0, 0) : new Thickness(0),
        };
        _prevBtn = MakeFlatIconBtn("⏮", muted, 29, 12.5, L10n.T("上一句"), () => _service.TriggerSkipPrevious());
        transport.Children.Add(_prevBtn);
        _playBtn = MakePlayPillBtn(ink, pill, 32, 11.5);
        transport.Children.Add(_playBtn);
        _nextBtn = MakeFlatIconBtn("⏭", muted, 29, 12.5, L10n.T("下一句"), () => _service.TriggerSkipNext());
        transport.Children.Add(_nextBtn);
        ctrl.Children.Add(transport);
        _speedBtn = MakeSpeedPillBtn(ink, pill, compact: false);
        _speedBtn.HorizontalAlignment = HorizontalAlignment.Right;
        ctrl.Children.Add(_speedBtn);
        _hoverChrome.Add(ctrl);
        Grid.SetRow(ctrl, 2);
        rightCol.Children.Add(ctrl);

        if (showCover) Grid.SetColumn(rightCol, 1);
        _cardBody.Children.Add(rightCol);
        UpdateChromeVisibility();
    }

    private void UpdateChromeVisibility()
    {
        bool alwaysShow = !_service.IsSessionActive || HasOpenPopover;
        bool show = !_service.Locked && (_hovered || _coverFlipped || alwaysShow);
        var pal = ResolveBackdrop(hovered: show);
        _cardBorder.Background = new SolidColorBrush(pal.Fill);
        _cardBorder.BorderBrush = new SolidColorBrush(pal.Border);
        foreach (var el in _hoverChrome)
        {
            el.Opacity = show ? 1.0 : 0.0;
            el.IsHitTestVisible = show;
        }
        if (_cornerActions is not null)
        {
            _cornerActions.Opacity = show ? 1.0 : 0.0;
            _cornerActions.IsHitTestVisible = show;
        }
        if (_shelfCornerBtn is not null)
        {
            _shelfCornerBtn.Content = YYIcons.Make(
                "shelf",
                size: 13.5,
                stroke: new SolidColorBrush(_bookPickerOpen ? pal.Ink : pal.Muted),
                filled: _bookPickerOpen);
            _shelfCornerBtn.Background = new SolidColorBrush(_bookPickerOpen ? pal.Pill : Colors.Transparent);
        }
    }

    private void BuildIdleCardLayout(bool vertical, BackdropPalette pal)
    {
        bool hasBooks = _service.HasPlayableBooks;
        if (vertical)
        {
            _cardBorder.Padding = new Thickness(12);
            var col = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch,
                Spacing = 10,
            };
            var topBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 2 };
            topBar.Children.Add(MakeFlatIconBtn("≡", pal.Muted, 24, 11.5, L10n.T("样式与调校"), ToggleQuickSheet));
            topBar.Children.Add(MakeFlatIconBtn("✕", pal.Muted, 24, 10.5, L10n.T("隐藏桌面书词"), Close));
            col.Children.Add(topBar);
            col.Children.Add(new TextBlock
            {
                Text = hasBooks ? L10n.T("暂未朗读") : L10n.T("暂无书籍"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(pal.Ink),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 26, 0, 0),
            });
            var vBtn = new Button
            {
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(15),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = new SolidColorBrush(pal.Pill),
                BorderBrush = new SolidColorBrush(pal.Border),
                BorderThickness = new Thickness(0.85),
                Content = new TextBlock
                {
                    Text = hasBooks ? L10n.T("选书听书") : L10n.T("打开书架"),
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush(pal.Ink),
                },
            };
            vBtn.Click += (_, _) => { if (hasBooks) ToggleBookPicker(); else _service.TriggerJumpToSource(); };
            col.Children.Add(vBtn);
            _cardBody.Children.Add(col);
            return;
        }

        _cardBorder.Padding = new Thickness(22, 12, 22, 12);
        _cardBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
        _cardBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new TextBlock
        {
            Text = L10n.T("桌面书词"),
            FontSize = 11.5,
            Foreground = new SolidColorBrush(pal.Muted),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        actions.Children.Add(MakeFlatIconBtn("≡", pal.Muted, 24, 11.5, L10n.T("样式与调校"), ToggleQuickSheet));
        actions.Children.Add(MakeFlatIconBtn("✕", pal.Muted, 24, 10.5, L10n.T("隐藏桌面书词"), Close));
        Grid.SetColumn(actions, 1);
        top.Children.Add(actions);
        _cardBody.Children.Add(top);

        var hero = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var copyCol = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        copyCol.Children.Add(new TextBlock
        {
            Text = hasBooks ? L10n.T("暂未朗读") : L10n.T("书架还没有可朗读的书"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(pal.Ink),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        copyCol.Children.Add(new TextBlock
        {
            Text = hasBooks
                ? L10n.T("选一本书，不必打开阅读窗即可在桌面伴听")
                : L10n.T("导入书籍后，即可在桌面伴听并显示书词"),
            FontSize = 12,
            Foreground = new SolidColorBrush(pal.Muted),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        hero.Children.Add(copyCol);

        var ctaBtn = new Button
        {
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(pal.Pill),
            BorderBrush = new SolidColorBrush(pal.Border),
            BorderThickness = new Thickness(0.85),
            Content = new TextBlock
            {
                Text = hasBooks ? $"{L10n.T("选书听书")} ▾" : $"{L10n.T("打开书架")} ↗",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = new SolidColorBrush(pal.Ink),
            },
        };
        ctaBtn.Click += (_, _) => { if (hasBooks) ToggleBookPicker(); else _service.TriggerJumpToSource(); };
        Grid.SetColumn(ctaBtn, 1);
        hero.Children.Add(ctaBtn);

        Grid.SetRow(hero, 1);
        _cardBody.Children.Add(hero);
    }

    private Grid BuildCoverArt(double width, double height, double cornerRight, bool mini)
    {
        bool dark = IsDarkTheme;
        var wrap = new Grid { Width = width + (mini ? 2.5 : 3.5), Height = height };
        var coverBorder = dark ? Color.FromArgb(31, 255, 255, 255) : Color.FromArgb(26, 24, 24, 27);
        var edgeFill = dark ? Color.FromArgb(255, 44, 47, 54) : Color.FromArgb(255, 248, 247, 244);
        var edgeBorder = dark ? Color.FromArgb(41, 255, 255, 255) : Color.FromArgb(36, 24, 24, 27);

        // Tight solid recessed paper fore-edge (no detached dark overhang bracket)
        var pageEdge = new Border
        {
            Width = mini ? 3 : 4,
            Height = height - (mini ? 3 : 5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(width - 1, 0, 0, 0),
            CornerRadius = new CornerRadius(0, 2, 2, 0),
            Background = new SolidColorBrush(edgeFill),
            BorderBrush = new SolidColorBrush(edgeBorder),
            BorderThickness = new Thickness(0, 0.6, 0.6, 0.6),
        };
        wrap.Children.Add(pageEdge);

        var inner = new Grid();
        if (!mini)
        {
            _coverInsetFrame = new Border
            {
                Margin = new Thickness(7.5),
                CornerRadius = new CornerRadius(1.5),
                BorderThickness = new Thickness(0.65),
                IsHitTestVisible = false,
            };
            inner.Children.Add(_coverInsetFrame);
        }
        else
        {
            _coverInsetFrame = null;
        }

        var fallbackStack = new StackPanel
        {
            Padding = mini ? new Thickness(2, 0, 2, 0) : new Thickness(14, 16, 14, 13),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 6,
        };
        _coverFallbackTitle = new TextBlock
        {
            FontSize = mini ? 9.5 : 13.5,
            FontWeight = FontWeights.Medium,
            TextWrapping = mini ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxLines = mini ? 1 : 4,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        fallbackStack.Children.Add(_coverFallbackTitle);
        if (!mini)
        {
            _coverFallbackAuthor = new TextBlock
            {
                FontSize = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = 0.72,
            };
            fallbackStack.Children.Add(_coverFallbackAuthor);
        }
        else
        {
            _coverFallbackAuthor = null;
        }
        inner.Children.Add(fallbackStack);

        _coverImage = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        inner.Children.Add(_coverImage);

        // Single whisper-thin blind-deboss spine crease (zero wide plastic specular band)
        if (!mini)
        {
            var crease = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(6.5, 0, 0, 0),
                IsHitTestVisible = false,
            };
            crease.Children.Add(new Border { Width = 1, Background = new SolidColorBrush(Color.FromArgb(41, 0, 0, 0)) });
            crease.Children.Add(new Border { Width = 0.8, Background = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)) });
            inner.Children.Add(crease);
        }

        _coverSurface = new Border
        {
            Width = width,
            Height = height,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(mini ? 1.5 : 2.5, cornerRight, cornerRight, mini ? 1.5 : 2.5),
            BorderThickness = new Thickness(0.75),
            BorderBrush = new SolidColorBrush(coverBorder),
            Child = inner,
        };
        wrap.Children.Add(_coverSurface);
        return wrap;
    }

    private Border BuildBackUtilityFace(bool dark, Color ink, Color muted)
    {
        var backBg = dark ? Color.FromArgb(255, 31, 34, 42) : Color.FromArgb(255, 247, 246, 243);
        var tileBg = dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(228, 255, 255, 255);
        var borderCol = dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(20, 15, 23, 42);

        var root = new Grid { RowSpacing = 6 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var hd = new Grid();
        hd.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hd.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hd.Children.Add(new TextBlock { Text = L10n.T("伴听工具"), FontSize = 10, Foreground = new SolidColorBrush(muted), VerticalAlignment = VerticalAlignment.Center });
        var close = MakeFlatIconBtn("✕", muted, 18, 9, L10n.T("翻回封面"), ToggleCoverFlip);
        Grid.SetColumn(close, 1);
        hd.Children.Add(close);
        root.Children.Add(hd);

        var tiles = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tiles.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        tiles.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        (_markTileBtn, _) = AddBackTile(tiles, 0, 0, "☆", L10n.T("摘录"), tileBg, borderCol, ink, () => _service.TriggerMarkHeard());
        AddBackTile(tiles, 0, 1, YYIcons.Make("shelf", size: 13.5, stroke: new SolidColorBrush(ink), filled: false), L10n.T("换书"), tileBg, borderCol, ink, ToggleBookPicker);
        (_jumpTileBtn, _jumpTileLabel) = AddBackTile(tiles, 1, 0, "↗", _service.ShortJumpLabel, tileBg, borderCol, ink, () => _service.TriggerJumpToSource());
        AddBackTile(tiles, 1, 1, "🔒", L10n.T("穿透"), tileBg, borderCol, ink, () => _service.SetLocked(true));
        Grid.SetRow(tiles, 1);
        root.Children.Add(tiles);

        var hideCoverBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0, 2, 0, 2),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new TextBlock { Text = L10n.T("隐藏封面"), FontSize = 9.5, Foreground = new SolidColorBrush(muted), HorizontalAlignment = HorizontalAlignment.Center },
        };
        ToolTipService.SetToolTip(hideCoverBtn, L10n.T("隐藏封面（可在调校面板恢复）"));
        hideCoverBtn.Click += (_, _) => _service.SetShowCover(false);
        Grid.SetRow(hideCoverBtn, 2);
        root.Children.Add(hideCoverBtn);

        return new Border
        {
            Width = 110,
            Height = 152,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(6, 2.5, 2.5, 6),
            Padding = new Thickness(8, 9, 8, 8),
            Background = new SolidColorBrush(backBg),
            BorderBrush = new SolidColorBrush(borderCol),
            BorderThickness = new Thickness(0.75),
            Child = root,
        };
    }

    private static (Button Btn, TextBlock Label) AddBackTile(Grid parent, int row, int col, string icon, string label, Color bg, Color border, Color fg, Action onClick) =>
        AddBackTile(
            parent,
            row,
            col,
            new TextBlock { Text = icon, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(fg) },
            label,
            bg,
            border,
            fg,
            onClick);

    private static (Button Btn, TextBlock Label) AddBackTile(Grid parent, int row, int col, UIElement icon, string label, Color bg, Color border, Color fg, Action onClick)
    {
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        content.Children.Add(icon);
        var labelTb = new TextBlock { Text = label, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(fg) };
        content.Children.Add(labelTb);
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(bg),
            BorderBrush = new SolidColorBrush(border),
            BorderThickness = new Thickness(0.6),
            Content = content,
        };
        btn.Click += (_, _) => onClick();
        Grid.SetRow(btn, row);
        Grid.SetColumn(btn, col);
        parent.Children.Add(btn);
        return (btn, labelTb);
    }

    private static Button MakeFlatIconBtn(UIElement icon, double size, string tip, Action onClick)
    {
        var btn = new Button
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = icon,
        };
        ToolTipService.SetToolTip(btn, tip);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Button MakeFlatIconBtn(string glyph, Color fg, double size, double fontSize, string tip, Action onClick) =>
        MakeFlatIconBtn(
            new TextBlock { Text = glyph, FontSize = fontSize, Foreground = new SolidColorBrush(fg), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            size,
            tip,
            onClick);

    private Button MakePlayPillBtn(Color fg, Color bg, double size, double fontSize)
    {
        var btn = new Button
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Padding = new Thickness(0),
            Background = new SolidColorBrush(bg),
            BorderThickness = new Thickness(0),
            Content = new TextBlock { Text = _service.IsPlaying ? "❚❚" : "▶", FontSize = fontSize, Foreground = new SolidColorBrush(fg), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        ToolTipService.SetToolTip(btn, _service.IsSessionActive ? L10n.T("播放 / 暂停") : L10n.T("选书听书"));
        btn.Click += (_, _) => _service.TriggerTogglePlayPause();
        return btn;
    }

    private Button MakeSpeedPillBtn(Color fg, Color bg, bool compact)
    {
        bool darkSurface = ResolveBackdrop(hovered: true).DarkSurface;
        var borderCol = darkSurface ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(38, 24, 24, 27);
        var btn = new Button
        {
            Height = compact ? 24 : 26,
            Padding = new Thickness(compact ? 7 : 9, 0, compact ? 7 : 9, 0),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderBrush = new SolidColorBrush(borderCol),
            BorderThickness = new Thickness(0.75),
            Content = new TextBlock { Text = DesktopCaptionService.RateLabel(_service.PlaybackRate), FontSize = compact ? 10.5 : 11.5, FontWeight = FontWeights.Medium, Foreground = new SolidColorBrush(fg) },
        };
        ToolTipService.SetToolTip(btn, L10n.T("朗读倍速"));
        btn.Click += (_, _) => ShowSpeedMenu(btn);
        return btn;
    }

    /// <summary>The caption's only speed control: tap → preset menu, the rate in use ticked (as Apple's YYSpeedMenu).</summary>
    private void ShowSpeedMenu(FrameworkElement anchor)
    {
        var flyout = new MenuFlyout();
        double current = _service.PlaybackRate;
        foreach (double r in DesktopCaptionService.RatePresets)
        {
            double rate = r;
            var item = new ToggleMenuFlyoutItem
            {
                Text = DesktopCaptionService.RateLabel(rate),
                IsChecked = DesktopCaptionService.RateMatches(rate, current),
            };
            item.Click += (_, _) => _service.SetRate(rate);
            flyout.Items.Add(item);
        }
        flyout.ShowAt(anchor);
    }

    private void ToggleCoverFlip()
    {
        _coverFlipped = !_coverFlipped;
        if (_coverFront is not null) _coverFront.Visibility = _coverFlipped ? Visibility.Collapsed : Visibility.Visible;
        if (_coverBack is not null) _coverBack.Visibility = _coverFlipped ? Visibility.Visible : Visibility.Collapsed;
        UpdateChromeVisibility();
    }

    private void ToggleVerticalDockSide()
    {
        JsonObject obj;
        try { obj = JsonNode.Parse(_service.Settings.StyleParamsJson) as JsonObject ?? new JsonObject(); }
        catch { obj = new JsonObject(); }
        string cur = obj["dockSide"]?.GetValue<string>() ?? "right";
        obj["dockSide"] = cur == "left" ? "right" : "left";
        _service.UpdateSettings(s => s with { StyleParamsJson = obj.ToJsonString() });
    }

    private void RefreshCardChrome()
    {
        if (!_service.IsSessionActive)
        {
            UpdateChromeVisibility();
            if (_bookPickerOpen) PopulateBookPickerContent();
            return;
        }
        var active = _service.DisplayLine;
        string title = string.IsNullOrEmpty(active.BookTitle) ? L10n.T("语阅") : active.BookTitle;
        var tone = ClothToneForKey(title);
        var pal = ResolveBackdrop(hovered: _hovered || HasOpenPopover || _coverFlipped);
        var ruleInk = pal.Accent;

        if (_coverSurface is not null)
            _coverSurface.Background = new SolidColorBrush(tone.Surface);
        if (_coverInsetFrame is not null)
            _coverInsetFrame.BorderBrush = new SolidColorBrush(tone.Frame);
        if (_coverFallbackTitle is not null)
            _coverFallbackTitle.Foreground = new SolidColorBrush(tone.Ink);
        if (_coverFallbackAuthor is not null)
            _coverFallbackAuthor.Foreground = new SolidColorBrush(tone.Ink);
        if (_progressFill is not null)
            _progressFill.Background = new SolidColorBrush(ruleInk);

        if (_coverFallbackTitle is not null)
            _coverFallbackTitle.Text = _builtVertical == true ? DesktopCaptionService.SafeFirstTextElements(title, 2) : title;
        if (_coverFallbackAuthor is not null)
            _coverFallbackAuthor.Text = active.Author;

        string? coverPath = string.IsNullOrWhiteSpace(active.CoverPath) ? null : active.CoverPath;
        if (!string.Equals(coverPath, _loadedCoverPath, StringComparison.Ordinal))
        {
            _loadedCoverPath = coverPath;
            if (coverPath is not null && File.Exists(coverPath) && _coverImage is not null)
            {
                try
                {
                    var bmp = new BitmapImage { DecodePixelWidth = 300, UriSource = new Uri(coverPath) };
                    _coverImage.Source = bmp;
                    _coverImage.Visibility = Visibility.Visible;
                }
                catch
                {
                    _coverImage.Source = null;
                    _coverImage.Visibility = Visibility.Collapsed;
                }
            }
            else if (_coverImage is not null)
            {
                _coverImage.Source = null;
                _coverImage.Visibility = Visibility.Collapsed;
            }
        }
        else if (_coverImage is not null)
        {
            _coverImage.Visibility = _coverImage.Source is not null ? Visibility.Visible : Visibility.Collapsed;
        }

        double progress = _service.IsSessionActive ? _service.Progress : 0.0;
        if (_builtVertical == true)
        {
            if (_kickerText is not null) _kickerText.Text = title;
            if (_timeText is not null) _timeText.Text = !string.IsNullOrEmpty(active.TimeLabel) ? active.TimeLabel : (!string.IsNullOrEmpty(active.SeqLabel) ? active.SeqLabel : L10n.T("竖笺"));
        }
        else
        {
            if (_kickerText is not null)
                _kickerText.Text = string.IsNullOrEmpty(active.ChapterTitle) ? title : $"{title} · {active.ChapterTitle}";
            bool hasTime = !string.IsNullOrEmpty(active.TimeLabel);
            if (_timeText is not null)
                _timeText.Text = hasTime ? active.TimeLabel : (!string.IsNullOrEmpty(active.SeqLabel) ? active.SeqLabel : $"{(int)Math.Round(progress * 100)}%");
        }
        UpdateProgressBar(progress);
        UpdateChromeVisibility();

        bool activeSession = _service.IsSessionActive;
        bool playing = activeSession && _service.IsPlaying;
        if (_playBtn?.Content is TextBlock ptb) ptb.Text = playing ? "❚❚" : "▶";
        if (_playBtn is not null)
            ToolTipService.SetToolTip(_playBtn, activeSession ? L10n.T("播放 / 暂停") : _service.JumpActionLabel);
        if (_prevBtn is not null) { _prevBtn.IsEnabled = activeSession; _prevBtn.Opacity = activeSession ? 1.0 : 0.36; }
        if (_nextBtn is not null) { _nextBtn.IsEnabled = activeSession; _nextBtn.Opacity = activeSession ? 1.0 : 0.36; }
        bool canMark = _service.CanMarkHeard;
        if (_markTileBtn is not null)
        {
            _markTileBtn.IsEnabled = canMark;
            _markTileBtn.Opacity = canMark ? 1.0 : 0.42;
            ToolTipService.SetToolTip(_markTileBtn, canMark ? L10n.T("金句划线") : L10n.T("开始朗读后可一键金句划线"));
        }
        if (_verticalMarkBtn is not null)
        {
            _verticalMarkBtn.IsEnabled = canMark;
            _verticalMarkBtn.Opacity = canMark ? 1.0 : 0.38;
        }
        if (_jumpTileLabel is not null) _jumpTileLabel.Text = _service.ShortJumpLabel;
        if (_speedBtn?.Content is TextBlock stb) stb.Text = DesktopCaptionService.RateLabel(_service.PlaybackRate);
    }

    private void UpdateProgressBar(double progress)
    {
        if (_progressFill is not null)
        {
            double trackW = _builtVertical == true ? 164.0 : 112.0;
            _progressFill.Width = Math.Max(3.0, trackW * Math.Clamp(progress, 0.0, 1.0));
        }
    }

    private void RebuildQuickSheet()
    {
        bool dark = IsDarkTheme;
        var accent = _service.AppAccent(dark);
        var ink = dark ? Color.FromArgb(255, 243, 244, 246) : Color.FromArgb(255, 20, 23, 31);
        var ink2 = dark ? Color.FromArgb(255, 142, 150, 166) : Color.FromArgb(255, 100, 108, 122);

        var body = new StackPanel { Spacing = 8 };
        var curMeta = DesktopCaptionService.GetStyleMeta(_service.Settings.Style);
        body.Children.Add(new TextBlock
        {
            Text = $"{L10n.T("样式与调校")} · {L10n.T(curMeta.Name)} ({L10n.T(curMeta.Tag)})",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(ink),
        });

        // All styles in one 4-column grid (shared with the settings dialog)
        body.Children.Add(CaptionStylePicker.Build(dark, columns: 4, RebuildQuickSheet));

        // Curated 5 frosted-glass backdrop presets + opacity slider
        var bgHeader = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        bgHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bgHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bgHeader.Children.Add(new TextBlock { Text = L10n.T("背景材质"), FontSize = 11, Foreground = new SolidColorBrush(ink2) });
        var opLabel = new TextBlock
        {
            Text = $"{L10n.T("透明度")} {(int)Math.Round(_service.BackdropOpacity * 100)}%",
            FontSize = 11,
            Foreground = new SolidColorBrush(ink2),
        };
        Grid.SetColumn(opLabel, 1);
        bgHeader.Children.Add(opLabel);
        body.Children.Add(bgHeader);

        var swatchGrid = new Grid { ColumnSpacing = 6 };
        CaptionBackdropPreset[] presets =
        [
            CaptionBackdropPreset.Frost,
            CaptionBackdropPreset.Obsidian,
            CaptionBackdropPreset.Paper,
            CaptionBackdropPreset.Pine,
            CaptionBackdropPreset.Indigo,
        ];
        for (int i = 0; i < presets.Length; i++)
        {
            swatchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var preset = presets[i];
            bool selected = _service.Backdrop == preset;
            var stack = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(new Border
            {
                Width = 28,
                Height = 16,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(SwatchColor(preset)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                BorderThickness = new Thickness(0.75),
            });
            stack.Children.Add(new TextBlock
            {
                Text = DesktopCaptionService.BackdropName(preset),
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = new SolidColorBrush(selected ? ink : ink2),
            });
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0, 5, 0, 5),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(selected ? Color.FromArgb(24, 128, 128, 128) : Colors.Transparent),
                BorderBrush = new SolidColorBrush(selected ? accent : Color.FromArgb(30, 128, 128, 128)),
                BorderThickness = new Thickness(selected ? 1.2 : 0.75),
                Content = stack,
            };
            btn.Click += (_, _) =>
            {
                _service.SetBackdrop(preset);
                RebuildQuickSheet();
            };
            Grid.SetColumn(btn, i);
            swatchGrid.Children.Add(btn);
        }
        body.Children.Add(swatchGrid);

        var opRow = new Grid { ColumnSpacing = 8 };
        opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        opRow.Children.Add(new TextBlock { Text = L10n.T("清透"), FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(ink2) });
        var opSlider = new Slider
        {
            Minimum = 45,
            Maximum = 96,
            StepFrequency = 1,
            Value = Math.Round(_service.BackdropOpacity * 100),
            IsThumbToolTipEnabled = false,
        };
        opSlider.ValueChanged += (_, args) =>
        {
            opLabel.Text = $"{L10n.T("透明度")} {(int)Math.Round(args.NewValue)}%";
            _service.SetBackdropOpacity(args.NewValue / 100.0);
        };
        Grid.SetColumn(opSlider, 1);
        opRow.Children.Add(opSlider);
        var solidLbl = new TextBlock { Text = L10n.T("凝实"), FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(ink2) };
        Grid.SetColumn(solidLbl, 2);
        opRow.Children.Add(solidLbl);
        body.Children.Add(opRow);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };
        var fontSizeText = new TextBlock
        {
            Text = $"{_service.Settings.FontSize}",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(ink2),
        };
        footer.Children.Add(MakeSheetChip("A-", ink, () =>
        {
            _service.UpdateSettings(s => s with { FontSize = (ushort)Math.Clamp(s.FontSize - 2, 14, 56) });
            fontSizeText.Text = $"{_service.Settings.FontSize}";
        }));
        footer.Children.Add(fontSizeText);
        footer.Children.Add(MakeSheetChip("A+", ink, () =>
        {
            _service.UpdateSettings(s => s with { FontSize = (ushort)Math.Clamp(s.FontSize + 2, 14, 56) });
            fontSizeText.Text = $"{_service.Settings.FontSize}";
        }));
        footer.Children.Add(MakeSheetChip(_service.ShowCover ? L10n.T("封面：开") : L10n.T("封面：关"), ink, () =>
        {
            _service.SetShowCover(!_service.ShowCover);
            RebuildQuickSheet();
        }));
        footer.Children.Add(MakeSheetChip(_service.IsSessionActive ? L10n.T("换书") : L10n.T("选书"), ink, ToggleBookPicker));
        footer.Children.Add(MakeSheetChip(_service.JumpActionLabel, ink, () =>
            _service.TriggerJumpToSource()));
        footer.Children.Add(MakeSheetChip(L10n.T("完整设置"), accent, () =>
        {
            ClosePopovers();
            _service.OnOpenSettings?.Invoke();
        }, opens: true));
        body.Children.Add(footer);

        _quickSheetHost.Child = body;
    }

    private void RebuildBookPicker()
    {
        bool dark = IsDarkTheme;
        var accent = _service.AppAccent(dark);
        var ink = dark ? Color.FromArgb(255, 243, 244, 246) : Color.FromArgb(255, 20, 23, 31);
        var ink2 = dark ? Color.FromArgb(255, 142, 150, 166) : Color.FromArgb(255, 100, 108, 122);
        var borderCol = dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(24, 24, 24, 27);

        var body = new StackPanel { Spacing = 8 };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = _service.IsSessionActive ? L10n.T("切换伴听书籍") : L10n.T("选择朗读书籍"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(ink),
        });
        _pickerCountText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(ink2),
        };
        titleStack.Children.Add(_pickerCountText);
        header.Children.Add(titleStack);

        var closeBtn = MakeFlatIconBtn("✕", ink2, 24, 10.5, L10n.T("关闭"), ClosePopovers);
        Grid.SetColumn(closeBtn, 1);
        header.Children.Add(closeBtn);
        body.Children.Add(header);

        _pickerSearchBox = new TextBox
        {
            PlaceholderText = L10n.T("搜索书名或作者…"),
            Text = _pickerQuery,
            FontSize = 12,
        };
        _pickerSearchBox.TextChanged += (_, _) =>
        {
            _pickerQuery = _pickerSearchBox.Text ?? "";
            PopulateBookPickerContent();
            SyncGeometry(snap: false);
        };
        body.Children.Add(_pickerSearchBox);

        // Porcelain-capsule filter chips matching 笔记 & 生词本 (`ShelfFilterChip`)
        _pickerChipsHost = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _pickerChipsScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _pickerChipsHost,
        };
        body.Children.Add(_pickerChipsScroll);

        _pickerListHost = new StackPanel { Spacing = 4 };
        var listScroll = new ScrollViewer
        {
            MaxHeight = 232,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _pickerListHost,
        };
        body.Children.Add(listScroll);

        var footer = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(new TextBlock
        {
            Text = L10n.T("点选即后台伴听，不打开阅读窗"),
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(ink2),
        });
        var shelfBtn = MakeSheetChip(L10n.T("打开书架"), accent, () =>
        {
            ClosePopovers();
            App.CurrentApp?.ShowShelf();
        }, opens: true);
        Grid.SetColumn(shelfBtn, 1);
        footer.Children.Add(shelfBtn);
        body.Children.Add(footer);

        var palTheme = ThemeHelper.Palette(dark);
        _quickSheetHost.Background = ThemeHelper.Brush(palTheme.Bg);
        _quickSheetHost.BorderBrush = new SolidColorBrush(borderCol);
        _quickSheetHost.Child = body;
        PopulateBookPickerContent();
    }

    private void PopulateBookPickerContent()
    {
        if (_pickerChipsHost is null || _pickerListHost is null) return;
        bool dark = IsDarkTheme;
        var accent = _service.AppAccent(dark);
        var ink = dark ? Color.FromArgb(255, 243, 244, 246) : Color.FromArgb(255, 20, 23, 31);
        var ink2 = dark ? Color.FromArgb(255, 142, 150, 166) : Color.FromArgb(255, 100, 108, 122);

        var allBooks = _service.CatalogBooks;
        var collections = _service.CatalogCollections;
        int total = allBooks.Count;
        int readingCount = allBooks.Count(b => b.Status == ReadingStatus.Reading);
        int audioCount = allBooks.Count(b => b.Format == BookFormat.Audio);
        var p = ThemeHelper.Palette(dark);

        if (_pickerSearchBox is not null)
        {
            _pickerSearchBox.Visibility = (total > 0 || !string.IsNullOrEmpty(_pickerQuery))
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        _pickerChipsHost.Children.Clear();
        if (_pickerChipsScroll is not null)
            _pickerChipsScroll.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (total > 0)
        {
            var statusChips = new List<(string Label, int Count, CaptionBookFilter Filter)>
            {
                (L10n.T("全部"), total, CaptionBookFilter.All),
            };
            if (readingCount > 0) statusChips.Add((L10n.T("在读"), readingCount, CaptionBookFilter.Reading));
            if (audioCount > 0) statusChips.Add((L10n.T("有声书"), audioCount, CaptionBookFilter.Audiobook));

            var selectedBorder = dark ? Color.FromArgb(24, 255, 255, 255) : p.Line;
            var idleFill = dark ? Color.FromArgb(12, 255, 255, 255) : Color.FromArgb(11, 42, 43, 46);
            var countBadgeBg = dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(255, 241, 239, 234);
            var countBadgeFg = dark ? Color.FromArgb(255, 189, 185, 180) : Color.FromArgb(255, 94, 91, 87);

            void AddPorcelainChip(string label, int count, CaptionBookFilter filter)
            {
                bool active = _pickerFilter == filter;
                var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
                tabRow.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 11.5,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = ThemeHelper.Brush(active ? p.T1 : p.T2),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var countText = new TextBlock
                {
                    Text = count.ToString(),
                    FontSize = 10,
                    FontWeight = active ? FontWeights.Medium : FontWeights.Normal,
                    Foreground = new SolidColorBrush(active ? countBadgeFg : p.T3),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                tabRow.Children.Add(new Border
                {
                    MinWidth = 17,
                    MinHeight = 16,
                    Padding = new Thickness(5, 0, 5, 0),
                    CornerRadius = new CornerRadius(8),
                    Background = active ? new SolidColorBrush(countBadgeBg) : new SolidColorBrush(Colors.Transparent),
                    Child = countText,
                });
                var btn = new Button
                {
                    Height = 27,
                    MinHeight = 27,
                    Padding = new Thickness(12, 0, 8, 0),
                    CornerRadius = new CornerRadius(14),
                    Background = active ? ThemeHelper.Brush(p.Card) : new SolidColorBrush(idleFill),
                    BorderBrush = active ? new SolidColorBrush(selectedBorder) : new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(active ? 0.75 : 0),
                    UseSystemFocusVisuals = false,
                    Content = tabRow,
                };
                btn.Click += (_, _) =>
                {
                    _pickerFilter = active && filter != CaptionBookFilter.All ? CaptionBookFilter.All : filter;
                    PopulateBookPickerContent();
                    SyncGeometry(snap: false);
                };
                _pickerChipsHost.Children.Add(btn);
            }

            foreach (var (label, count, filter) in statusChips)
                AddPorcelainChip(label, count, filter);

            if (collections.Count > 0)
            {
                _pickerChipsHost.Children.Add(new Border
                {
                    Width = 1,
                    Height = 16,
                    Margin = new Thickness(2, 0, 2, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = ThemeHelper.Brush(p.Line),
                });
                foreach (var col in collections)
                    AddPorcelainChip(col.Name, col.Count, CaptionBookFilter.ForCollection(col.Id));
            }
        }

        var filtered = DesktopCaptionService.FilterCatalog(allBooks, _pickerFilter, _pickerQuery);
        if (_pickerCountText is not null)
            _pickerCountText.Text = $"{filtered.Count} {L10n.T("本")}";

        _pickerListHost.Children.Clear();
        if (filtered.Count == 0)
        {
            _pickerListHost.Children.Add(new TextBlock
            {
                Text = allBooks.Count == 0 ? L10n.T("书架还没有可朗读的书") : L10n.T("没有找到匹配的书籍"),
                FontSize = 12,
                Foreground = new SolidColorBrush(ink2),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 20),
            });
            return;
        }

        string? activeId = _service.ActiveBookId;
        foreach (var book in filtered)
        {
            var item = book;
            bool isActive = !string.IsNullOrEmpty(activeId) && string.Equals(activeId, item.Id, StringComparison.Ordinal);
            bool isPlaying = isActive && _service.IsPlaying;
            var tone = ClothToneForKey(string.IsNullOrEmpty(item.Title) ? item.Id : item.Title);

            var rowGrid = new Grid { ColumnSpacing = 9 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            UIElement thumb;
            if (!string.IsNullOrWhiteSpace(item.CoverPath) && File.Exists(item.CoverPath))
            {
                thumb = new Border
                {
                    Width = 28,
                    Height = 38,
                    CornerRadius = new CornerRadius(4),
                    Child = new Image { Source = new BitmapImage { DecodePixelWidth = 80, UriSource = new Uri(item.CoverPath) }, Stretch = Stretch.UniformToFill },
                };
            }
            else
            {
                thumb = new Border
                {
                    Width = 28,
                    Height = 38,
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(tone.Surface),
                    Child = new TextBlock
                    {
                        Text = DesktopCaptionService.SafeFirstTextElements(item.Title, 2),
                        FontSize = 9,
                        Foreground = new SolidColorBrush(tone.Ink),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
            }
            rowGrid.Children.Add(thumb);

            var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            textCol.Children.Add(new TextBlock
            {
                Text = isActive ? $"{item.Title} · {(isPlaying ? L10n.T("正在朗读") : L10n.T("已暂停"))}" : item.Title,
                FontSize = 12,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = new SolidColorBrush(isActive ? accent : ink),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            textCol.Children.Add(new TextBlock
            {
                Text = item.MetaLabel(),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(ink2),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(textCol, 1);
            rowGrid.Children.Add(textCol);

            var playGlyph = new TextBlock
            {
                Text = isPlaying ? "❚❚" : "▶",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(isActive ? accent : ink2),
            };
            Grid.SetColumn(playGlyph, 2);
            rowGrid.Children.Add(playGlyph);

            var rowBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(7, 5, 8, 5),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(isActive ? Color.FromArgb(24, accent.R, accent.G, accent.B) : Colors.Transparent),
                BorderBrush = new SolidColorBrush(isActive ? Color.FromArgb(90, accent.R, accent.G, accent.B) : Colors.Transparent),
                BorderThickness = new Thickness(isActive ? 0.8 : 0),
                Content = rowGrid,
            };
            rowBtn.Click += (_, _) =>
            {
                ClosePopovers();
                _service.SwitchToBook(item.Id);
            };
            _pickerListHost.Children.Add(rowBtn);
        }
    }

    private static Button MakeSheetChip(string label, Color fg, Action onClick, bool opens = false)
    {
        var brush = new SolidColorBrush(fg);
        var btn = new Button
        {
            Height = 28,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(18, 128, 128, 128)),
            BorderThickness = new Thickness(0),
            Content = opens
                ? YYChrome.MakeOpenContent(label, brush, iconSize: 8.5, fontSize: 11.5, explicitTextBrush: true)
                : new TextBlock { Text = label, FontSize = 11.5, Foreground = brush },
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void AttachDragHandlers(UIElement target)
    {
        target.PointerPressed += OnDragPointerPressed;
        target.PointerMoved += OnDragPointerMoved;
        target.PointerReleased += OnDragPointerReleased;
        target.DoubleTapped += (_, _) => HandleDoubleClick();
    }

    private void ConfigureWindowStyles()
    {
        try
        {
            SystemBackdrop = new TransparentSystemBackdrop();

            if (AppWindow?.Presenter is OverlappedPresenter op)
            {
                op.IsAlwaysOnTop = true;
                op.IsResizable = false;
                op.IsMaximizable = false;
                op.IsMinimizable = false;
                op.SetBorderAndTitleBar(false, false);
            }

            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd != IntPtr.Zero)
            {
                nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
                ex |= WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                if (_service.Locked) ex |= WS_EX_TRANSPARENT;
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, ex);
                SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);

                var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref margins);
                int cornerPref = DWMWCP_DONOTROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
                uint borderNone = DWMWA_COLOR_NONE;
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderNone, sizeof(uint));
            }
        }
        catch { }
    }

    private void ApplyLockStyle(bool locked)
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero) return;
            nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            ex = (locked || _pauseFaded) ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, ex);
            if (locked)
            {
                _quickSheetOpen = false;
                _bookPickerOpen = false;
                _quickSheetHost.Visibility = Visibility.Collapsed;
                if (_coverFlipped) ToggleCoverFlip();
                SetHovered(false);
                UpdateNoActivateStyle();
                SyncGeometry(snap: false);
            }
            else
            {
                SetCursorDodge(false);
            }
        }
        catch { }
    }

    private void SetCursorDodge(bool dodge)
    {
        if (_cursorDodging == dodge) return;
        _cursorDodging = dodge;
        ApplyWindowAlpha();
    }

    private void OnCursorPollTick(object? sender, object e)
    {
        bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        _service.SetAltPeek(altDown);

        if (!_service.Locked || !_service.Settings.CursorDodge)
        {
            SetCursorDodge(false);
            return;
        }
        IntPtr hwnd = WindowNative.GetWindowHandle(this);
        if (hwnd != IntPtr.Zero && GetCursorPos(out var pt) && GetWindowRect(hwnd, out var rc))
        {
            bool inside = pt.X >= rc.Left - 8 && pt.X <= rc.Right + 8 && pt.Y >= rc.Top - 8 && pt.Y <= rc.Bottom + 8;
            SetCursorDodge(inside);
        }
    }

    private void SetHovered(bool hovered)
    {
        if (_service.Locked) hovered = false;
        if (_hovered == hovered) return;
        _hovered = hovered;
        UpdateChromeVisibility();
        PushLit(_hovered || HasOpenPopover || _coverFlipped);
    }

    private bool PickerNeedsKeyboard =>
        _bookPickerOpen && !_service.Locked && _service.CatalogBooks.Count > 0;

    private void UpdateNoActivateStyle()
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero) return;
            nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            ex = PickerNeedsKeyboard
                ? (ex & ~WS_EX_NOACTIVATE)
                : (ex | WS_EX_NOACTIVATE);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, ex);
        }
        catch { }
    }

    private void ClosePopovers()
    {
        if (!HasOpenPopover) return;
        _quickSheetOpen = false;
        _bookPickerOpen = false;
        _quickSheetHost.Visibility = Visibility.Collapsed;
        UpdateNoActivateStyle();
        UpdateChromeVisibility();
        SyncGeometry(snap: false);
    }

    private void ToggleQuickSheet()
    {
        bool open = !_quickSheetOpen;
        _bookPickerOpen = false;
        _quickSheetOpen = open;
        if (_quickSheetOpen)
        {
            var sheetBg = IsDarkTheme ? Color.FromArgb(255, 22, 23, 26) : Colors.White;
            _quickSheetHost.Background = new SolidColorBrush(sheetBg);
            RebuildQuickSheet();
        }
        _quickSheetHost.Visibility = HasOpenPopover ? Visibility.Visible : Visibility.Collapsed;
        UpdateNoActivateStyle();
        UpdateChromeVisibility();
        SyncGeometry(snap: false);
    }

    private void ToggleBookPicker() => SetBookPickerOpen(!_bookPickerOpen);

    private void SetBookPickerOpen(bool open)
    {
        if (_service.Locked && open) return;
        _quickSheetOpen = false;
        _bookPickerOpen = open;
        if (_bookPickerOpen)
        {
            _service.RefreshCatalogInBackground();
            if (_pickerFilter.Kind == CaptionBookFilterKind.Collection &&
                !_service.CatalogCollections.Any(c => string.Equals(c.Id, _pickerFilter.CollectionId, StringComparison.Ordinal)))
            {
                _pickerFilter = CaptionBookFilter.All;
            }
            RebuildBookPicker();
        }
        _quickSheetHost.Visibility = HasOpenPopover ? Visibility.Visible : Visibility.Collapsed;
        UpdateNoActivateStyle();
        UpdateChromeVisibility();
        SyncGeometry(snap: false);
    }

    private void HandleDoubleClick()
    {
        if (!_service.IsSessionActive)
        {
            if (_service.HasPlayableBooks) SetBookPickerOpen(true);
            else _service.TriggerJumpToSource();
            return;
        }
        switch (_service.Settings.DoubleClick)
        {
            case CaptionDoubleClickAction.JumpToBook:
                _service.TriggerJumpToSource();
                break;
            case CaptionDoubleClickAction.MarkHeard:
                _service.TriggerMarkHeard();
                break;
            case CaptionDoubleClickAction.PlayPause:
                _service.TriggerTogglePlayPause();
                break;
        }
    }

    private void OnDragPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_service.Locked || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) return;
        if (AppWindow is null) return;
        _dragging = true;
        GetCursorPos(out _dragStartCursor);
        _dragStartWinPos = AppWindow.Position;
        if (sender is UIElement el) el.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnDragPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || AppWindow is null) return;
        GetCursorPos(out var cur);
        int dx = cur.X - _dragStartCursor.X;
        int dy = cur.Y - _dragStartCursor.Y;

        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double spanX = Math.Max(1.0, work.Width - AppWindow.Size.Width);
        double spanY = Math.Max(1.0, work.Height - AppWindow.Size.Height);
        double nx = Math.Clamp((_dragStartWinPos.X + dx - work.X) / spanX, 0.0, 1.0);
        double ny = Math.Clamp((_dragStartWinPos.Y + dy - work.Y) / spanY, 0.0, 1.0);
        _service.SavePosition(nx, ny);
        SyncGeometry(snap: true);
    }

    private void OnDragPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (sender is UIElement el) el.ReleasePointerCapture(e.Pointer);
    }

    private static (double Width, double Height) CardDimensions(CaptionSettings settings, bool showCover, bool isIdle)
    {
        if (isIdle)
        {
            if (DesktopCaptionService.GetStyleMeta(settings.Style).IsVertical)
                return (128.0, 224.0);
            return (Math.Clamp((double)settings.WidthPx, 556.0, 860.0), 128.0);
        }
        if (DesktopCaptionService.GetStyleMeta(settings.Style).IsVertical)
            return (showCover ? 176.0 : 116.0, 428.0);
        double w = Math.Clamp((double)settings.WidthPx, 556.0, 860.0);
        if (showCover)
        {
            double h = settings.Style switch
            {
                CaptionStyleId.Stage => 244.0,
                CaptionStyleId.Depth => 228.0,
                _ => 210.0,
            };
            return (w, h);
        }
        double compactH = settings.Style switch
        {
            CaptionStyleId.Stage => 204.0,
            CaptionStyleId.Depth => 184.0,
            _ => settings.Rows <= 1 ? 142.0 : 162.0,
        };
        return (w, compactH);
    }

    public void SyncGeometry(bool snap)
    {
        if (AppWindow is null) return;
        double scale = ThemeHelper.GetWindowScale(this);
        var (cardW, cardH) = CardDimensions(_service.Settings, _service.EffectiveShowCover, !_service.IsSessionActive);
        _cardBorder.Width = cardW;
        _cardBorder.Height = cardH;
        double popoverH = 0.0;
        if (_quickSheetOpen)
        {
            popoverH = 410.0;
        }
        else if (_bookPickerOpen)
        {
            var all = _service.CatalogBooks;
            if (all.Count == 0)
            {
                popoverH = 196.0;
            }
            else
            {
                int visibleCount = DesktopCaptionService.FilterCatalog(all, _pickerFilter, _pickerQuery).Count;
                double rowsH = visibleCount == 0 ? 72.0 : Math.Min(232.0, Math.Min(visibleCount, 5) * 52.0);
                popoverH = 184.0 + rowsH;
            }
        }
        double wDip = (HasOpenPopover ? Math.Max(cardW, 428.0) : cardW) + 24.0;
        double hDip = cardH + 22.0 + popoverH;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;

        var clamped = _service.ClampFrame(
            width: wDip * scale,
            height: hDip * scale,
            screenW: work.Width,
            screenH: work.Height,
            insetTop: 0,
            insetBottom: 0,
            snapCenter: snap);

        AppWindow.MoveAndResize(new RectInt32(
            work.X + (int)Math.Round(clamped.Left),
            work.Y + (int)Math.Round(clamped.Top),
            (int)Math.Round(clamped.Width),
            (int)Math.Round(clamped.Height)));
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            var core = await ReaderWebViewHost.EnsureInitializedCoreWebView2Async(_webView, _library.DataDir);
            if (_closed) return;
            string readerDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Reader");
            core.SetVirtualHostNameToFolderMapping(
                "yuyue-caption.local",
                readerDir,
                CoreWebView2HostResourceAccessKind.Allow);
            core.NavigationCompleted += (_, _) =>
            {
                if (_closed) return;
                _webReady = true;
                PushFullState(animateLine: false);
            };
            core.Navigate("https://yuyue-caption.local/caption.html");
        }
        catch { }
    }

    private void BindServiceEvents()
    {
        _service.StateUpdated += OnServiceStateUpdated;
        _service.CatalogUpdated += OnServiceCatalogUpdated;
        _service.ProgressUpdated += OnServiceProgressUpdated;
        _service.LockChanged += OnServiceLockChanged;
        _service.AltPeekChanged += OnServiceAltPeekChanged;
        _service.OnRequestBookPicker = () => DispatcherQueue.TryEnqueue(() => { if (!_closed) SetBookPickerOpen(true); });
    }

    private void OnServiceCatalogUpdated()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || !_bookPickerOpen) return;
            PopulateBookPickerContent();
            UpdateNoActivateStyle();
            SyncGeometry(snap: false);
        });
    }

    private void OnServiceStateUpdated(bool animateLine)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            bool isVert = DesktopCaptionService.GetStyleMeta(_service.Settings.Style).IsVertical;
            bool isIdle = !_service.IsSessionActive;
            if (_builtVertical != isVert || _builtShowCover != _service.EffectiveShowCover || _builtBackdrop != _service.Backdrop || _builtIdle != isIdle)
            {
                RebuildCardLayout(isVert);
                if (_quickSheetOpen)
        {
            var sheetBg = IsDarkTheme ? Color.FromArgb(255, 22, 23, 26) : Colors.White;
            _quickSheetHost.Background = new SolidColorBrush(sheetBg);
            RebuildQuickSheet();
        }
                else if (_bookPickerOpen) RebuildBookPicker();
            }
            RefreshCardChrome();
            SyncGeometry(snap: false);
            PushFullState(animateLine);
            ApplyPauseFade();
        });
    }

    // 暂停 8 秒淡隐: fade the window out (and let clicks through) while paused; back on play.
    private bool _pauseFaded;
    private double _fadeAlpha = 1.0;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _fadeTimer;

    private void ApplyPauseFade()
    {
        bool faded = _service.PausedAutoFaded;
        if (_pauseFaded == faded) return;
        _pauseFaded = faded;
        if (faded)
        {
            _quickSheetOpen = false;
            _bookPickerOpen = false;
            _quickSheetHost.Visibility = Visibility.Collapsed;
            UpdateNoActivateStyle();
            SetHovered(false);
        }
        ApplyTransparentFlag();
        double target = faded ? 0.0 : 1.0;
        double step = faded ? 1.0 / 18 : 1.0 / 7; // ~600ms out, ~230ms back
        _fadeTimer?.Stop();
        _fadeTimer = DispatcherQueue.CreateTimer();
        _fadeTimer.Interval = System.TimeSpan.FromMilliseconds(33);
        _fadeTimer.Tick += (t, _) =>
        {
            if (_closed) { t.Stop(); return; }
            _fadeAlpha = faded ? Math.Max(target, _fadeAlpha - step) : Math.Min(target, _fadeAlpha + step);
            ApplyWindowAlpha();
            if (Math.Abs(_fadeAlpha - target) < 0.001) t.Stop();
        };
        _fadeTimer.Start();
    }

    private void ApplyTransparentFlag()
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero) return;
            nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            ex = (_service.Locked || _pauseFaded) ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, ex);
        }
        catch { }
    }

    /// <summary>Window alpha = pause fade × cursor dodge (16%).</summary>
    private void ApplyWindowAlpha()
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero) return;
            double a = _fadeAlpha * (_cursorDodging ? 41.0 / 255.0 : 1.0);
            SetLayeredWindowAttributes(hwnd, 0, (byte)Math.Round(Math.Clamp(a, 0.0, 1.0) * 255), LWA_ALPHA);
        }
        catch { }
    }

    private void OnServiceProgressUpdated(double p)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            UpdateProgressBar(p);
            if (!_webReady) return;
            try
            {
                _ = _webView.CoreWebView2?.ExecuteScriptAsync(
                    $"window.yyCaption&&window.yyCaption.setProgress({p.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)});");
            }
            catch { }
        });
    }

    private void OnServiceLockChanged(bool locked) =>
        DispatcherQueue.TryEnqueue(() => { if (!_closed) ApplyLockStyle(locked); });

    private void OnServiceAltPeekChanged(bool peek)
    {
        if (!_webReady || _closed) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || !_webReady) return;
            try
            {
                _ = _webView.CoreWebView2?.ExecuteScriptAsync(
                    $"window.yyCaption&&window.yyCaption.setAltPeek({(peek ? "true" : "false")});");
            }
            catch { }
        });
    }

    private void PushLit(bool lit)
    {
        if (!_webReady || _closed) return;
        try
        {
            _ = _webView.CoreWebView2?.ExecuteScriptAsync(
                $"window.yyCaption&&window.yyCaption.setLit({(lit ? "true" : "false")});");
        }
        catch { }
    }

    private void PushFullState(bool animateLine)
    {
        if (!_webReady || _closed || !_service.IsSessionActive) return;
        bool activeSession = _service.IsSessionActive;
        bool isVert = DesktopCaptionService.GetStyleMeta(_service.Settings.Style).IsVertical;
        var pal = ResolveBackdrop(hovered: _hovered || HasOpenPopover || _coverFlipped);
        string json = _service.BuildBridgeJson(
            lightBg: !pal.DarkSurface,
            lit: _hovered || HasOpenPopover || _coverFlipped,
            altPeek: _service.AltPeek,
            animateLine: animateLine,
            centered: !_service.EffectiveShowCover && !isVert,
            overrideProgress: activeSession ? _service.Progress : 0.0,
            overridePlaying: activeSession && _service.IsPlaying);
        try
        {
            _ = _webView.CoreWebView2?.ExecuteScriptAsync(
                $"window.yyCaption&&window.yyCaption.updateState({json});window.yyCaption&&window.yyCaption.setDemo(false);");
        }
        catch { }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _webReady = false;
        _service.OnRequestBookPicker = null;
        _service.SetOverlayOpen(false);
        _cursorTimer.Stop();
        try { _fadeTimer?.Stop(); _fadeTimer = null; } catch { }
        _service.StateUpdated -= OnServiceStateUpdated;
        _service.CatalogUpdated -= OnServiceCatalogUpdated;
        _service.ProgressUpdated -= OnServiceProgressUpdated;
        _service.LockChanged -= OnServiceLockChanged;
        _service.AltPeekChanged -= OnServiceAltPeekChanged;
        try { _webView.Close(); } catch { }
    }
}
