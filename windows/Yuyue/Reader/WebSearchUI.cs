using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Yuyue.Core;
using Yuyue.Design;

namespace Yuyue.Reader;

/// <summary>
/// 自定义搜索引擎查词 UI 辅助（清透纯图标品牌圆点，不使用暖纸与重黑胶囊）。
/// </summary>
public static class WebSearchUI
{
    public readonly record struct BrandStyle(string Glyph, Color Tint, bool Serif);

    private const int MaxFaviconBytes = 512 * 1024;
    private const int MaxHtmlBytes = 64 * 1024;
    private static readonly System.TimeSpan FaviconDiskTtl = System.TimeSpan.FromDays(14);
    private const string FaviconUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    private static readonly HttpClient s_faviconHttp = new() { Timeout = System.TimeSpan.FromSeconds(5) };
    private static readonly ConcurrentDictionary<string, byte[]> s_faviconMem = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> s_faviconFailed = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Task<byte[]?>> s_faviconInFlight = new(StringComparer.Ordinal);

    /// <summary>网站图标加载前或离线时的通用首字占位样式（不硬编码特定网站）。</summary>
    public static BrandStyle StyleFor(WebSearchEngine engine, bool dark)
    {
        _ = dark;
        Color[] palette =
        [
            Color.FromArgb(255, 37, 99, 235),
            Color.FromArgb(255, 14, 165, 164),
            Color.FromArgb(255, 99, 102, 241),
            Color.FromArgb(255, 5, 150, 105),
            Color.FromArgb(255, 225, 29, 72),
            Color.FromArgb(255, 124, 58, 237),
        ];
        int idx = (int)(Fnv1a64(engine.Id) % (ulong)palette.Length);
        string trimmedName = (engine.Name ?? "").Trim();
        string first = trimmedName.Length == 0
            ? "?"
            : StringInfo.GetNextTextElement(trimmedName, 0).ToUpperInvariant();
        return new(first, palette[idx], false);
    }

    internal static bool LooksLikeRasterImage(byte[]? data)
    {
        if (data is null || data.Length < 8) return false;
        // PNG
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
            && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
            return true;
        // ICO
        if (data[0] == 0x00 && data[1] == 0x00 && data[2] == 0x01 && data[3] == 0x00)
            return true;
        // JPEG
        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return true;
        // GIF
        if (data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x38)
            return true;
        // BMP
        if (data[0] == 0x42 && data[1] == 0x4D)
            return true;
        // WEBP (RIFF....WEBP)
        if (data.Length >= 12
            && data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46
            && data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
            return true;
        return false;
    }

    private static (string Origin, string[] DirectUrls)? GetOriginAndCandidates(string urlTemplate)
    {
        try
        {
            var direct = YuyueCoreMethods.WebSearchFaviconUrls(urlTemplate);
            if (direct is null || direct.Length == 0) return null;
            string origin = direct[0].EndsWith("/apple-touch-icon.png", StringComparison.Ordinal)
                ? direct[0][..^"/apple-touch-icon.png".Length]
                : direct[0];
            return (origin, direct);
        }
        catch
        {
            return null;
        }
    }

    private static string GetFaviconDiskPath(string origin)
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Yuyue",
            "cache",
            "web-search-favicons");
        string key = Fnv1a64(origin).ToString("x16", CultureInfo.InvariantCulture);
        return Path.Combine(dir, $"{key}.img");
    }

    private static Task<byte[]?> LoadFaviconBytesAsync(string urlTemplate)
    {
        var parsed = GetOriginAndCandidates(urlTemplate);
        if (parsed is null) return Task.FromResult<byte[]?>(null);
        var (origin, directUrls) = parsed.Value;
        if (s_faviconMem.TryGetValue(origin, out var memHit))
            return Task.FromResult<byte[]?>(memHit);
        if (s_faviconFailed.ContainsKey(origin))
            return Task.FromResult<byte[]?>(null);

        return s_faviconInFlight.GetOrAdd(origin, _ => FetchFaviconInnerAsync(origin, directUrls));
    }

    private static async Task<byte[]?> FetchFaviconInnerAsync(string origin, string[] directUrls)
    {
        try
        {
            string diskPath = GetFaviconDiskPath(origin);
            try
            {
                if (File.Exists(diskPath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(diskPath) < FaviconDiskTtl)
                {
                    byte[] cached = await File.ReadAllBytesAsync(diskPath).ConfigureAwait(false);
                    if (LooksLikeRasterImage(cached))
                    {
                        if (s_faviconMem.Count >= 128) s_faviconMem.Clear();
                        s_faviconMem[origin] = cached;
                        return cached;
                    }
                }
            }
            catch { }

            // 1. Direct website origin icon candidates (apple-touch-icon.png, favicon.ico).
            foreach (string url in directUrls)
            {
                byte[]? data = await FetchIconBytesAsync(url).ConfigureAwait(false);
                if (LooksLikeRasterImage(data))
                {
                    CacheFavicon(origin, diskPath, data!);
                    return data;
                }
            }

            // 2. Fallback: inspect homepage HTML <link rel="icon" / "apple-touch-icon">.
            var page = await FetchHtmlHeadAsync($"{origin}/").ConfigureAwait(false);
            if (page is not null)
            {
                string[] htmlIcons;
                try { htmlIcons = YuyueCoreMethods.WebSearchExtractHtmlIcons(page.Value.Html, page.Value.FinalUrl); }
                catch { htmlIcons = []; }
                foreach (string url in htmlIcons.Take(4))
                {
                    byte[]? data = await FetchIconBytesAsync(url).ConfigureAwait(false);
                    if (LooksLikeRasterImage(data))
                    {
                        CacheFavicon(origin, diskPath, data!);
                        return data;
                    }
                }
            }

            s_faviconFailed[origin] = 1;
            return null;
        }
        finally
        {
            s_faviconInFlight.TryRemove(origin, out _);
        }
    }

    private static void CacheFavicon(string origin, string diskPath, byte[] data)
    {
        if (s_faviconMem.Count >= 128) s_faviconMem.Clear();
        s_faviconMem[origin] = data;
        try
        {
            string? dir = Path.GetDirectoryName(diskPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(diskPath, data);
        }
        catch { }
    }

    private static async Task<byte[]?> FetchIconBytesAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.TryAddWithoutValidation("User-Agent", FaviconUserAgent);
            req.Headers.TryAddWithoutValidation("Accept", "image/png,image/webp,image/x-icon,image/*;q=0.8,*/*;q=0.5");
            using var resp = await s_faviconHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            string ct = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (ct.Contains("html", StringComparison.OrdinalIgnoreCase)
                || ct.Contains("svg", StringComparison.OrdinalIgnoreCase))
                return null;
            if (resp.Content.Headers.ContentLength is > MaxFaviconBytes) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var ms = new MemoryStream();
            byte[] buf = new byte[8192];
            int n;
            while ((n = await stream.ReadAsync(buf).ConfigureAwait(false)) > 0)
            {
                if (ms.Length + n > MaxFaviconBytes) return null;
                ms.Write(buf, 0, n);
            }
            byte[] bytes = ms.ToArray();
            return bytes.Length > 0 ? bytes : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(string Html, string FinalUrl)?> FetchHtmlHeadAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.TryAddWithoutValidation("User-Agent", FaviconUserAgent);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml;q=0.9,*/*;q=0.5");
            using var resp = await s_faviconHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var ms = new MemoryStream();
            byte[] buf = new byte[8192];
            while (ms.Length < MaxHtmlBytes)
            {
                int toRead = (int)Math.Min(buf.Length, MaxHtmlBytes - ms.Length);
                int n = await stream.ReadAsync(buf.AsMemory(0, toRead)).ConfigureAwait(false);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
            }
            string html = Encoding.UTF8.GetString(ms.ToArray());
            string finalUrl = resp.RequestMessage?.RequestUri?.AbsoluteUri ?? url;
            return (html, finalUrl);
        }
        catch
        {
            return null;
        }
    }

    public static ulong Fnv1a64(string text)
    {
        ulong hash = 14_695_981_039_346_656_037UL;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= 1_099_511_628_211UL;
        }
        return hash;
    }

    public static string TryGetHost(string urlTemplate)
    {
        string sample = urlTemplate.Replace("{q}", "q").Replace("%s", "q");
        return Uri.TryCreate(sample, UriKind.Absolute, out var uri) ? uri.Host : urlTemplate;
    }

    public static string ScopeLabel(WebSearchScope scope) => scope switch
    {
        WebSearchScope.Chinese => L10n.T("中文优先"),
        WebSearchScope.Foreign => L10n.T("外文优先"),
        _ => L10n.T("通用"),
    };

    public static Border CreateBrandOrb(WebSearchEngine engine, bool dark, double size = 22, bool active = false)
    {
        var st = StyleFor(engine, dark);
        byte bgAlpha = active ? (byte)255 : (dark ? (byte)56 : (byte)30);
        byte borderAlpha = active ? (byte)255 : (dark ? (byte)92 : (byte)52);
        var bg = Color.FromArgb(bgAlpha, st.Tint.R, st.Tint.G, st.Tint.B);
        var stroke = Color.FromArgb(borderAlpha, st.Tint.R, st.Tint.G, st.Tint.B);
        var fg = active ? Colors.White : st.Tint;
        double corner = Math.Round(size * 0.28);

        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(corner),
            Background = new SolidColorBrush(bg),
            BorderBrush = new SolidColorBrush(stroke),
            BorderThickness = new Thickness(active ? 1 : 0.75),
            Child = new TextBlock
            {
                Text = st.Glyph,
                FontSize = Math.Round(size * 0.48),
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI"),
                Foreground = new SolidColorBrush(fg),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var dq = border.DispatcherQueue ?? Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (dq is not null)
        {
            _ = ApplyFaviconAsync(border, dq, engine.UrlTemplate, dark, size, active);
        }
        return border;
    }

    private static async Task ApplyFaviconAsync(
        Border border,
        Microsoft.UI.Dispatching.DispatcherQueue dq,
        string urlTemplate,
        bool dark,
        double size,
        bool active)
    {
        byte[]? bytes = await LoadFaviconBytesAsync(urlTemplate).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0) return;

        dq.TryEnqueue(async () =>
        {
            try
            {
                using var ms = new InMemoryRandomAccessStream();
                await ms.WriteAsync(bytes.AsBuffer());
                ms.Seek(0);
                var bmp = new BitmapImage();
                await bmp.SetSourceAsync(ms);

                var p = ThemeHelper.Palette(dark);
                var plate = dark ? Color.FromArgb(255, 242, 241, 237) : Colors.White;
                var borderColor = active
                    ? ThemeHelper.TintColors(App.CurrentApp?.Library?.Prefs.Tint ?? YYTints.Default, dark).Accent
                    : p.Line;
                double pad = Math.Max(1.5, Math.Round(size * 0.12));
                border.Background = new SolidColorBrush(plate);
                border.BorderBrush = new SolidColorBrush(borderColor);
                border.BorderThickness = new Thickness(active ? 1.25 : 0.75);
                border.Padding = new Thickness(pad);
                border.Child = new Image
                {
                    Source = bmp,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }
            catch { }
        });
    }

    public static UIElement? BuildSelectionOrbsStrip(
        LibraryService library,
        string query,
        bool dark,
        Action<WebSearchEngine> onPick) => BuildSelectionOrbsStrip(library, query, dark, onPick, out _);

    public static UIElement? BuildSelectionOrbsStrip(
        LibraryService library,
        string query,
        bool dark,
        Action<WebSearchEngine> onPick,
        out int rowCount,
        double trailingGutter = 30)
    {
        rowCount = 0;
        string trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;

        WebSearchEngine[] engines;
        try
        {
            engines = YuyueCoreMethods.RankWebSearchEngines(
                library.GetWebSearchEngines(),
                trimmed,
                library.Prefs.WebSearchSmartLang);
        }
        catch
        {
            return null;
        }
        if (engines.Length == 0) return null;

        const int columns = 5;
        rowCount = (engines.Length + columns - 1) / columns;

        var p = ThemeHelper.Palette(dark);
        var grid = new Grid
        {
            ColumnSpacing = 0,
            RowSpacing = 6,
            Padding = new Thickness(0, 4, 0, 4),
        };
        for (int c = 0; c < columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (trailingGutter > 0)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(trailingGutter) });
        for (int r = 0; r < rowCount; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < engines.Length; i++)
        {
            var engCap = engines[i];
            var cellStack = new StackPanel
            {
                Spacing = 3,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            cellStack.Children.Add(CreateBrandOrb(engCap, dark, size: 20));
            cellStack.Children.Add(new TextBlock
            {
                Text = engCap.Name,
                FontSize = 10,
                Foreground = ThemeHelper.Brush(p.T2),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            });
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 0,
                MinHeight = 44,
                Padding = new Thickness(2, 4, 2, 4),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = cellStack,
            };
            ToolTipService.SetToolTip(btn, $"{L10n.T("用")} {engCap.Name} {L10n.T("搜索")}");
            btn.Click += (_, _) => onPick(engCap);
            Grid.SetRow(btn, i / columns);
            Grid.SetColumn(btn, i % columns);
            grid.Children.Add(btn);
        }

        UIElement body = rowCount > 2
            ? new ScrollViewer
            {
                MaxHeight = 128,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = grid,
            }
            : grid;

        var wrap = new StackPanel { Spacing = 6 };
        wrap.Children.Add(new Border { Height = 1, Background = ThemeHelper.Brush(p.Line) });
        wrap.Children.Add(body);
        return wrap;
    }

    public static async Task OpenAsync(
        XamlRoot xamlRoot,
        LibraryService library,
        WebSearchEngine initialEngine,
        string query,
        bool dark,
        Action<string>? showFeedback = null)
    {
        string trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;

        if (string.Equals(library.Prefs.WebSearchOpenMode, "external", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string url = YuyueCoreMethods.ResolveWebSearchUrl(initialEngine.UrlTemplate, trimmed);
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    await Launcher.LaunchUriAsync(uri);
            }
            catch (Exception ex)
            {
                showFeedback?.Invoke(UserErrorFormatter.Format(ex, "无法打开搜索链接，请检查链接格式"));
            }
            return;
        }

        await ShowInAppPanelDialogAsync(xamlRoot, library, initialEngine, trimmed, dark, showFeedback);
    }

    private static async Task ShowInAppPanelDialogAsync(
        XamlRoot xamlRoot,
        LibraryService library,
        WebSearchEngine initialEngine,
        string query,
        bool dark,
        Action<string>? showFeedback)
    {
        var p = ThemeHelper.Palette(dark);
        WebSearchEngine activeEngine = initialEngine;
        WebSearchEngine[] ranked;
        try
        {
            ranked = YuyueCoreMethods.RankWebSearchEngines(
                library.GetWebSearchEngines(),
                query,
                library.Prefs.WebSearchSmartLang);
        }
        catch
        {
            ranked = [initialEngine];
        }
        if (ranked.Length == 0) ranked = [initialEngine];

        var web = new WebView2 { Height = 520, MinWidth = 760 };
        var titleText = new TextBlock
        {
            Text = $"{activeEngine.Name} · {query}",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeHelper.Brush(p.T1),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var switcherPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        string ResolveCurrentUrl()
        {
            try { return YuyueCoreMethods.ResolveWebSearchUrl(activeEngine.UrlTemplate, query); }
            catch { return ""; }
        }

        void RebuildSwitcher()
        {
            switcherPanel.Children.Clear();
            foreach (var eng in ranked)
            {
                bool on = eng.Id == activeEngine.Id;
                var engCap = eng;
                var inner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
                inner.Children.Add(CreateBrandOrb(engCap, dark, size: 18, active: on));
                inner.Children.Add(new TextBlock
                {
                    Text = engCap.Name,
                    FontSize = 11.5,
                    FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = ThemeHelper.Brush(on ? p.T1 : p.T2),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var b = new Button
                {
                    Padding = new Thickness(8, 4, 9, 4),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(on ? 1 : 0),
                    BorderBrush = on ? ThemeHelper.Brush(p.Line) : new SolidColorBrush(Colors.Transparent),
                    Background = on ? ThemeHelper.Brush(p.Inset) : new SolidColorBrush(Colors.Transparent),
                    Content = inner,
                };
                b.Click += (_, _) =>
                {
                    activeEngine = engCap;
                    titleText.Text = $"{activeEngine.Name} · {query}";
                    RebuildSwitcher();
                    string nextUrl = ResolveCurrentUrl();
                    if (Uri.TryCreate(nextUrl, UriKind.Absolute, out var u))
                        web.Source = u;
                };
                switcherPanel.Children.Add(b);
            }
        }

        RebuildSwitcher();

        var refreshBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYToolbarIconButtonStyle"],
            Content = YYIcons.Make("refresh", 13, ThemeHelper.Brush(p.T2)),
        };
        ToolTipService.SetToolTip(refreshBtn, L10n.T("刷新页面"));
        refreshBtn.Click += (_, _) =>
        {
            try { web.CoreWebView2?.Reload(); } catch { }
        };

        var externalBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYToolbarIconButtonStyle"],
            Content = YYIcons.Make("arrow-up-right", 13, ThemeHelper.Brush(p.T2)),
        };
        ToolTipService.SetToolTip(externalBtn, L10n.T("在浏览器中打开"));
        externalBtn.Click += async (_, _) =>
        {
            try
            {
                string? url = web.CoreWebView2?.Source;
                if (string.IsNullOrWhiteSpace(url)) url = ResolveCurrentUrl();
                if (Uri.TryCreate(url, UriKind.Absolute, out var u))
                    await Launcher.LaunchUriAsync(u);
            }
            catch (Exception ex)
            {
                showFeedback?.Invoke(UserErrorFormatter.Format(ex, "无法在浏览器中打开该链接"));
            }
        };

        var clipBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYToolbarIconButtonStyle"],
            Content = YYIcons.Make("copy", 13, ThemeHelper.Brush(p.T2)),
        };
        ToolTipService.SetToolTip(clipBtn, L10n.T("复制查词链接到剪贴板"));
        clipBtn.Click += (_, _) =>
        {
            string? url = web.CoreWebView2?.Source;
            if (string.IsNullOrWhiteSpace(url)) url = ResolveCurrentUrl();
            var dp = new DataPackage();
            dp.SetText($"[{activeEngine.Name}] {query}\n{url}");
            Clipboard.SetContent(dp);
            showFeedback?.Invoke(L10n.T("已复制查词链接"));
        };

        var header = new Grid { ColumnSpacing = 4 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(titleText);
        Grid.SetColumn(refreshBtn, 1);
        header.Children.Add(refreshBtn);
        Grid.SetColumn(externalBtn, 2);
        header.Children.Add(externalBtn);
        Grid.SetColumn(clipBtn, 3);
        header.Children.Add(clipBtn);

        var progressBar = new ProgressBar
        {
            IsIndeterminate = true,
            Height = 2,
            MinHeight = 2,
            Visibility = Visibility.Collapsed,
        };

        var body = new StackPanel { Spacing = 8, Width = 796 };
        body.Children.Add(header);
        body.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = switcherPanel,
        });
        body.Children.Add(new Border { Height = 1, Background = ThemeHelper.Brush(p.Line) });
        body.Children.Add(progressBar);
        body.Children.Add(web);

        bool closed = false;
        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
            CloseButtonText = L10n.T("关闭"),
            Content = body,
        };
        dlg.Resources["ContentDialogMinWidth"] = 820.0;
        dlg.Resources["ContentDialogMaxWidth"] = 880.0;
        dlg.Resources["ContentDialogMaxHeight"] = 740.0;
        dlg.Opened += async (_, _) =>
        {
            try
            {
                var core = await ReaderWebViewHost.EnsureInitializedCoreWebView2Async(web, library.DataDir);
                if (closed) return;
                core.NavigationStarting += (_, _) =>
                {
                    if (!closed) progressBar.Visibility = Visibility.Visible;
                };
                core.NavigationCompleted += (_, _) =>
                {
                    if (!closed) progressBar.Visibility = Visibility.Collapsed;
                };
                core.DocumentTitleChanged += (_, _) =>
                {
                    if (closed) return;
                    string docTitle = (core.DocumentTitle ?? "").Trim();
                    titleText.Text = string.IsNullOrEmpty(docTitle)
                        ? $"{activeEngine.Name} · {query}"
                        : $"{activeEngine.Name} · {docTitle}";
                };
                core.NewWindowRequested += (sender, args) =>
                {
                    args.Handled = true;
                    if (!closed && !string.IsNullOrWhiteSpace(args.Uri) && Uri.TryCreate(args.Uri, UriKind.Absolute, out _))
                        core.Navigate(args.Uri);
                };
                string startUrl = ResolveCurrentUrl();
                if (Uri.TryCreate(startUrl, UriKind.Absolute, out var u))
                    core.Navigate(u.AbsoluteUri);
            }
            catch { }
        };
        dlg.Closed += (_, _) =>
        {
            closed = true;
            try { web.Close(); } catch { }
        };
        await dlg.ShowAsync();
    }

    public static async Task<bool> ShowEditorDialogAsync(
        XamlRoot xamlRoot,
        LibraryService library,
        WebSearchEngine? existing,
        bool dark)
    {
        var p = ThemeHelper.Palette(dark);
        var chromeBg = ThemeHelper.Brush(dark ? Color.FromArgb(255, 22, 23, 25) : Color.FromArgb(255, 251, 250, 250));
        var cardBrush = ThemeHelper.Brush(p.Card);
        var insetBrush = ThemeHelper.Brush(p.Inset);
        var lineBrush = ThemeHelper.Brush(p.Line);
        var t1Brush = ThemeHelper.Brush(p.T1);
        var t2Brush = ThemeHelper.Brush(p.T2);
        var t3Brush = ThemeHelper.Brush(p.T3);
        var okBrush = ThemeHelper.Brush(p.Ok);
        var dangerBrush = ThemeHelper.Brush(p.Danger);

        bool changed = false;
        var currentEngines = library.GetWebSearchEngines();
        var existingIds = currentEngines.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingUrls = currentEngines.Select(x => x.UrlTemplate).ToHashSet(StringComparer.Ordinal);
        var allPresets = YuyueCoreMethods.WebSearchPresets();
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, Width = 440 };

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
            Background = chromeBg,
            BorderBrush = lineBrush,
            CornerRadius = new CornerRadius(8),
            CloseButtonText = L10n.T("关闭"),
            Content = host,
        };

        Button MakeCardAction(string text, SolidColorBrush foreground)
        {
            return new Button
            {
                Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Height = 36,
                MinHeight = 36,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(6),
                Background = cardBrush,
                BorderBrush = lineBrush,
                BorderThickness = new Thickness(1),
                Foreground = foreground,
                Content = new TextBlock { Text = text, FontSize = 12.5, Foreground = foreground, VerticalAlignment = VerticalAlignment.Center },
            };
        }

        UIElement BuildForm(bool isAddFlow, WebSearchEngine? presetSeed = null)
        {
            WebSearchEngine? seed = existing ?? presetSeed;
            var nameBox = new TextBox { Header = L10n.T("名称"), Text = seed?.Name ?? "", PlaceholderText = L10n.T("比如 汉典、豆瓣") };
            var urlBox = new TextBox { Text = seed?.UrlTemplate ?? "", PlaceholderText = "https://www.bing.com/search?q={q}" };
            var urlHeader = new Grid();
            urlHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            urlHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            urlHeader.Children.Add(new TextBlock { Text = L10n.T("搜索地址"), FontSize = 12.5, Foreground = t1Brush, VerticalAlignment = VerticalAlignment.Center });
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            foreach (string tok in new[] { "{q}", "%s", "@" })
            {
                string tokCap = tok;
                var chip = new Button
                {
                    Padding = new Thickness(6, 2, 6, 2),
                    MinHeight = 0,
                    MinWidth = 0,
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(0),
                    Background = insetBrush,
                    Content = new TextBlock { Text = tokCap, FontSize = 10.5, Foreground = t2Brush },
                };
                chip.Click += (_, _) => urlBox.Text += tokCap;
                chips.Children.Add(chip);
            }
            Grid.SetColumn(chips, 1);
            urlHeader.Children.Add(chips);

            var previewText = new TextBlock { FontSize = 11, Foreground = t3Brush, TextTrimming = TextTrimming.CharacterEllipsis };
            var errText = new TextBlock { FontSize = 11.5, Foreground = dangerBrush, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };

            var selectedScope = seed?.Scope ?? WebSearchScope.All;
            string scopeKey = selectedScope switch
            {
                WebSearchScope.Chinese => "chinese",
                WebSearchScope.Foreign => "foreign",
                _ => "all",
            };
            var scopeSeg = YYChrome.MakeSegmentedBar(
                [("all", L10n.T("通用")), ("chinese", L10n.T("中文")), ("foreign", L10n.T("外文"))],
                scopeKey,
                val => selectedScope = val switch
                {
                    "chinese" => WebSearchScope.Chinese,
                    "foreign" => WebSearchScope.Foreign,
                    _ => WebSearchScope.All,
                },
                dark,
                fontSize: 11.5,
                height: 28);

            var saveBtn = MakeCardAction(isAddFlow ? L10n.T("添加到搜索引擎") : L10n.T("保存更改"), okBrush);

            void UpdatePreview()
            {
                bool urlOk = false;
                try
                {
                    previewText.Text = YuyueCoreMethods.ResolveWebSearchUrl(urlBox.Text.Trim(), "fortune");
                    urlOk = true;
                }
                catch
                {
                    previewText.Text = L10n.T("在地址中放入 {q}、%s 或 @ 作为选中词占位符。");
                }
                saveBtn.IsEnabled = !string.IsNullOrWhiteSpace(nameBox.Text) && urlOk;
            }
            nameBox.TextChanged += (_, _) => UpdatePreview();
            urlBox.TextChanged += (_, _) => UpdatePreview();
            UpdatePreview();

            saveBtn.Click += (_, _) =>
            {
                try
                {
                    // Preserve existing engine ID on edit; on preset add, only reuse preset.Id if unused to prevent overwriting.
                    string saveId = existing?.Id
                        ?? (presetSeed is not null && !existingIds.Contains(presetSeed.Id) ? presetSeed.Id : "");
                    library.SaveWebSearchEngine(new WebSearchEngine(
                        saveId,
                        nameBox.Text.Trim(),
                        urlBox.Text.Trim(),
                        selectedScope,
                        existing?.Enabled ?? true));
                    changed = true;
                    dlg.Hide();
                }
                catch (Exception ex)
                {
                    errText.Text = UserErrorFormatter.Format(ex, "保存失败，请检查引擎名称与链接模板");
                    errText.Visibility = Visibility.Visible;
                }
            };

            var cardInner = new StackPanel { Spacing = 10 };
            cardInner.Children.Add(nameBox);
            cardInner.Children.Add(urlHeader);
            cardInner.Children.Add(urlBox);
            var scopeRow = new Grid();
            scopeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            scopeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            scopeRow.Children.Add(new TextBlock { Text = L10n.T("优先语种"), FontSize = 12.5, Foreground = t1Brush, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(scopeSeg, 1);
            scopeRow.Children.Add(scopeSeg);
            cardInner.Children.Add(scopeRow);

            var panel = new StackPanel { Spacing = 10 };
            if (isAddFlow)
            {
                var backBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                    Content = $"‹ {L10n.T("返回预设")}",
                    Padding = new Thickness(0, 2, 6, 2),
                };
                backBtn.Click += (_, _) => ShowPicker();
                panel.Children.Add(backBtn);
            }
            panel.Children.Add(new Border
            {
                Background = cardBrush,
                BorderBrush = lineBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Child = cardInner,
            });
            panel.Children.Add(previewText);
            panel.Children.Add(saveBtn);
            panel.Children.Add(errText);
            if (existing is not null)
            {
                var removeBtn = MakeCardAction($"{L10n.T("移除")} {existing.Name}", dangerBrush);
                removeBtn.Click += (_, _) =>
                {
                    library.RemoveWebSearchEngine(existing.Id);
                    changed = true;
                    dlg.Hide();
                };
                panel.Children.Add(removeBtn);
            }
            return panel;
        }

        void ShowPicker()
        {
            dlg.Title = L10n.T("添加搜索引擎");
            var searchBox = new TextBox
            {
                Style = (Style)Application.Current.Resources["YYSingleLineTextBoxStyle"],
                PlaceholderText = L10n.T("搜索网站或词典"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var groupsPanel = new StackPanel { Spacing = 12 };

            void RebuildGroups()
            {
                groupsPanel.Children.Clear();
                string q = searchBox.Text.Trim();
                var groups = new (WebSearchScope Scope, string Title)[]
                {
                    (WebSearchScope.Foreign, L10n.T("外文与词典")),
                    (WebSearchScope.Chinese, L10n.T("中文与百科")),
                    (WebSearchScope.All, L10n.T("综合搜索")),
                };
                int shown = 0;
                foreach (var (gScope, gTitle) in groups)
                {
                    var items = allPresets
                        .Where(x => x.Scope == gScope && (string.IsNullOrEmpty(q)
                            || x.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || x.UrlTemplate.Contains(q, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                    if (items.Count == 0) continue;
                    shown += items.Count;

                    groupsPanel.Children.Add(new TextBlock
                    {
                        Text = gTitle,
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = t3Brush,
                        Margin = new Thickness(4, 0, 0, -6),
                    });

                    var grid = new Grid { ColumnSpacing = 7, RowSpacing = 7 };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    int rowCount = (items.Count + 1) / 2;
                    for (int r = 0; r < rowCount; r++)
                        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                    for (int i = 0; i < items.Count; i++)
                    {
                        var preset = items[i];
                        bool added = existingIds.Contains(preset.Id) || existingUrls.Contains(preset.UrlTemplate);
                        var inner = new Grid { ColumnSpacing = 8 };
                        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        inner.Children.Add(CreateBrandOrb(preset, dark, size: 19));
                        var lbl = new TextBlock
                        {
                            Text = preset.Name,
                            FontSize = 12,
                            Foreground = t1Brush,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        };
                        Grid.SetColumn(lbl, 1);
                        inner.Children.Add(lbl);
                        if (added)
                        {
                            var chk = new TextBlock { Text = "✓", FontSize = 11, Foreground = t3Brush, VerticalAlignment = VerticalAlignment.Center };
                            Grid.SetColumn(chk, 2);
                            inner.Children.Add(chk);
                        }
                        var tile = new Button
                        {
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Stretch,
                            Height = 40,
                            Padding = new Thickness(10, 0, 10, 0),
                            CornerRadius = new CornerRadius(6),
                            Background = cardBrush,
                            BorderBrush = lineBrush,
                            BorderThickness = new Thickness(1),
                            IsEnabled = !added,
                            Opacity = added ? 0.56 : 1.0,
                            Content = inner,
                        };
                        tile.Click += (_, _) =>
                        {
                            if (existingIds.Contains(preset.Id) || existingUrls.Contains(preset.UrlTemplate)) return;
                            dlg.Title = preset.Name;
                            host.Content = BuildForm(isAddFlow: true, presetSeed: preset);
                        };
                        Grid.SetRow(tile, i / 2);
                        Grid.SetColumn(tile, i % 2);
                        grid.Children.Add(tile);
                    }
                    groupsPanel.Children.Add(grid);
                }
                if (shown == 0)
                {
                    groupsPanel.Children.Add(new TextBlock
                    {
                        Text = L10n.T("未找到匹配预设，可在下方自定义添加"),
                        FontSize = 11.5,
                        Foreground = t3Brush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 28, 0, 28),
                    });
                }
            }

            searchBox.TextChanged += (_, _) => RebuildGroups();
            RebuildGroups();

            var footerInner = new StackPanel { Spacing = 1 };
            footerInner.Children.Add(new TextBlock { Text = $"+  {L10n.T("自定义添加")}", FontSize = 12, Foreground = t1Brush });
            footerInner.Children.Add(new TextBlock { Text = L10n.T("支持 {q}、%s 或 @ 查询占位符"), FontSize = 10.5, Foreground = t3Brush });
            var customFooter = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 9, 12, 9),
                CornerRadius = new CornerRadius(6),
                Background = cardBrush,
                BorderBrush = lineBrush,
                BorderThickness = new Thickness(1),
                Content = footerInner,
            };
            customFooter.Click += (_, _) =>
            {
                dlg.Title = L10n.T("自定义添加");
                host.Content = BuildForm(isAddFlow: true);
            };

            var root = new StackPanel { Spacing = 11 };
            root.Children.Add(searchBox);
            root.Children.Add(new ScrollViewer { MaxHeight = 290, Content = groupsPanel });
            root.Children.Add(customFooter);
            host.Content = root;
        }

        if (existing is null)
        {
            ShowPicker();
        }
        else
        {
            dlg.Title = existing.Name;
            host.Content = BuildForm(isAddFlow: false);
        }

        await dlg.ShowAsync();
        return changed;
    }
}
