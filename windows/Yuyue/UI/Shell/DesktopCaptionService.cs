using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Windows.UI;
using Yuyue.Core;
using Yuyue.Design;

namespace Yuyue.UI.Shell;

public enum CaptionSourceKind
{
    Book,
    Audiobook,
    Podcast,
    Pdf,
}

public enum CaptionBackdropPreset
{
    Frost,
    Obsidian,
    Paper,
    Pine,
    Indigo,
}

public sealed record CaptionStyleMeta(
    CaptionStyleId Id,
    string JsKey,
    string Name,
    string Tag,
    bool IsVertical = false,
    uint Signature = 0xFF5B7E9E);

public sealed record CaptionPresetMeta(
    string Id,
    string Name,
    string Subtitle,
    Func<CaptionSettings, CaptionSettings> Apply);

public sealed record CaptionLiveLine(
    CaptionSourceKind Source,
    string? BookId,
    string BookTitle,
    string ChapterTitle,
    string Text,
    string PrevText = "",
    string NextText = "",
    string Translation = "",
    string Speaker = "",
    string SpeakerSide = "left",
    string TimeLabel = "",
    string SeqLabel = "",
    int LineIndex = 0,
    string Author = "",
    string? CoverPath = null);

/// <summary>
/// Cross-window coordinator for Windows 11 Desktop Book-Lyrics.
/// Bridges synced <see cref="CaptionSettings"/>, Rust <c>caption_token_timings</c> /
/// <c>caption_clamp_frame</c> / <c>caption_speaker_color_hex</c>, and <see cref="IMiniPlayerSource"/>
/// to <see cref="DesktopCaptionWindow"/> and <see cref="UI.Settings.DesktopCaptionDialog"/>.
/// </summary>
public sealed class DesktopCaptionService
{
    public static DesktopCaptionService Shared { get; } = new();

    public static readonly IReadOnlyList<CaptionStyleMeta> AllStyles =
    [
        new(CaptionStyleId.Classic, "classic", "歌行", "渐层扫色", Signature: 0xFF31C27C),
        new(CaptionStyleId.Glow, "glow", "浮光", "流体辉光", Signature: 0xFFF3C969),
        new(CaptionStyleId.Depth, "depth", "景深", "三行景深", Signature: 0xFF94A3B8),
        new(CaptionStyleId.Stagger, "stagger", "对行", "左右双行", Signature: 0xFF7DD3FC),
        new(CaptionStyleId.Quote, "quote", "留白", "书页引语", Signature: 0xFF5B7E9E),
        new(CaptionStyleId.Cinema, "cinema", "胶片", "35mm 胶片", Signature: 0xFFFB923C),
        new(CaptionStyleId.Typewriter, "typewriter", "打字机", "复古光标", Signature: 0xFF5B7E9E),
        new(CaptionStyleId.Marker, "marker", "荧光", "书页荧光", Signature: 0xFFF3C969),
        new(CaptionStyleId.Wave, "wave", "声潮", "声波基线", Signature: 0xFF7DD3FC),
        new(CaptionStyleId.Swiss, "swiss", "焦段", "粗细对比", Signature: 0xFF5B7E9E),
        new(CaptionStyleId.Matrix, "matrix", "点阵", "像素点阵", Signature: 0xFF4ADE80),
        new(CaptionStyleId.Mist, "mist", "雾现", "日系破雾", Signature: 0xFF94A3B8),
        new(CaptionStyleId.Verse, "verse", "诗行", "宽距诗笺", Signature: 0xFFF3C969),
        new(CaptionStyleId.Ink, "ink", "墨光", "书卷柔光", Signature: 0xFFF3C969),
        new(CaptionStyleId.Prism, "prism", "双语镜", "悬停破雾", Signature: 0xFF5B7E9E),
        new(CaptionStyleId.Stage, "stage", "声剧", "角色声纹", Signature: 0xFF7DD3FC),
        new(CaptionStyleId.Margin, "margin", "竖笺", "侧边竖排", IsVertical: true, Signature: 0xFF5B7E9E),
    ];

    public static readonly IReadOnlyList<CaptionPresetMeta> Presets =
    [
        new("quiet-desk", "案头静听", "留白引语 · 楷体单行 · 切出浮现", s => s with
        {
            Style = CaptionStyleId.Quote,
            FontId = "kai",
            FontSize = 24,
            Rows = 1,
            SubMode = CaptionSubMode.Auto,
            AccentHex = "",
            AutoContrast = true,
            TriggerMode = CaptionTriggerMode.WhenReaderBackground,
            StyleParamsJson = """{"mistReveal":true,"eyebrow":true}""",
        }),
        new("bilingual-ear", "外语磨耳", "双语镜 · 译文柔焦 · 按 Alt 破雾", s => s with
        {
            Style = CaptionStyleId.Prism,
            FontId = "system",
            FontSize = 24,
            Rows = 2,
            SubMode = CaptionSubMode.Translation,
            AccentHex = "",
            AutoContrast = true,
            StyleParamsJson = """{"blurPeek":true,"slantSub":true,"langBadge":true}""",
        }),
        new("night-drama", "深夜声剧", "声剧 · 角色头像 · 实时声纹", s => s with
        {
            Style = CaptionStyleId.Stage,
            FontId = "system",
            FontSize = 24,
            Rows = 2,
            SubMode = CaptionSubMode.Auto,
            AccentHex = "",
            StyleParamsJson = """{"waveform":true,"shimmer":true}""",
        }),
        new("vertical-margin", "屏边竖笺", "竖笺 · 宋体竖排 · 贴右留白", s => s with
        {
            Style = CaptionStyleId.Margin,
            FontId = "serif",
            FontSize = 21,
            Rows = 2,
            SubMode = CaptionSubMode.Meta,
            AccentHex = "",
            StyleParamsJson = """{"dockSide":"right","metaTag":true,"progressThread":true}""",
        }),
    ];

    private readonly object _stateLock = new();
    private LibraryService? _library;
    private DispatcherQueue? _uiQueue;
    private CaptionSettings _settings = YuyueCoreMethods.CaptionDefaultSettings();
    private CaptionTokenSpan[] _cachedSpans = [];
    private string _lastSpeaker = "";
    private string _lastSide = "left";
    private bool _isOverlayOpen;
    private double _lineDurationMs = 1500.0;
    private double _anchorElapsedMs;
    private long _anchorTimestamp;
    private System.Threading.Timer? _progressTimer;

    public CaptionSettings Settings => _settings;
    public CaptionLiveLine Line { get; private set; } = SampleLine(CaptionStyleId.Classic);
    public bool IsSessionActive { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool IsOverlayOpen => _isOverlayOpen;
    public double Progress { get; private set; }
    public double PlaybackRate { get; private set; } = 1.0;
    public bool Locked { get; private set; }
    public bool ShowCover { get; private set; } = true;
    public CaptionBackdropPreset Backdrop { get; private set; } = CaptionBackdropPreset.Frost;
    public double BackdropOpacity { get; private set; } = 0.72;
    public double XRatio { get; private set; } = 0.5;
    public double YRatio { get; private set; } = 0.78;
    public bool AltPeek { get; private set; }

    public Action? OnMarkHeard { get; set; }
    public Action? OnOpenSettings { get; set; }
    public Action? OnPlaybackBecameActive { get; set; }
    public Action? OnTogglePlayPause { get; set; }
    public Action? OnSkipPrevious { get; set; }
    public Action? OnSkipNext { get; set; }
    public Action? OnJumpToSource { get; set; }
    public Action<double>? OnSetRate { get; set; }

    public event Action<bool>? StateUpdated;
    public event Action<double>? ProgressUpdated;
    public event Action<bool>? LockChanged;
    public event Action<bool>? AltPeekChanged;

    public void Attach(LibraryService library, DispatcherQueue? uiQueue = null)
    {
        _library = library;
        if (uiQueue is not null) _uiQueue = uiQueue;
        else
        {
            try { _uiQueue = DispatcherQueue.GetForCurrentThread(); } catch { }
        }
        XRatio = Math.Clamp(library.Prefs.CaptionXRatio, 0.0, 1.0);
        YRatio = Math.Clamp(library.Prefs.CaptionYRatio, 0.0, 1.0);
        Locked = library.Prefs.CaptionLocked;
        ShowCover = library.Prefs.CaptionShowCover;
        Backdrop = ParseBackdrop(library.Prefs.CaptionBackdrop);
        BackdropOpacity = Math.Clamp(library.Prefs.CaptionBackdropOpacity, 0.45, 0.96);
        ReloadSettings();
    }

    public void SetOverlayOpen(bool open)
    {
        lock (_stateLock)
        {
            if (_isOverlayOpen == open) return;
            _isOverlayOpen = open;
            SyncProgressTimerLocked();
        }
    }

    public void ClearSourceActions()
    {
        OnTogglePlayPause = null;
        OnSkipPrevious = null;
        OnSkipNext = null;
        OnJumpToSource = null;
        OnSetRate = null;
    }

    public void TriggerTogglePlayPause()
    {
        if (OnTogglePlayPause is { } fn) { fn(); return; }
        App.CurrentApp?.ActiveMiniPlayerSource?.TogglePlayPause();
    }

    public void TriggerSkipPrevious()
    {
        if (OnSkipPrevious is { } fn) { fn(); return; }
        App.CurrentApp?.ActiveMiniPlayerSource?.SkipPrevious();
    }

    public void TriggerSkipNext()
    {
        if (OnSkipNext is { } fn) { fn(); return; }
        App.CurrentApp?.ActiveMiniPlayerSource?.SkipNext();
    }

    public void TriggerJumpToSource()
    {
        if (OnJumpToSource is { } fn) { fn(); return; }
        if (App.CurrentApp?.ActiveMiniPlayerSource is { } src) { src.JumpToSource(); return; }
        App.CurrentApp?.ActivateActiveAudioSurface();
    }

    public void ReloadSettings()
    {
        if (_library is null) return;
        try
        {
            _settings = _library.GetCaptionSettings();
            StateUpdated?.Invoke(false);
        }
        catch { }
    }

    public void UpdateSettings(Func<CaptionSettings, CaptionSettings> mutate)
    {
        var next = mutate(_settings);
        _settings = next;
        if (!next.HideOnPause && PausedAutoFaded) ClearPauseFade();
        if (_library is not null)
        {
            try
            {
                _library.SaveCaptionSettings(next);
                _settings = _library.GetCaptionSettings();
            }
            catch { }
        }
        StateUpdated?.Invoke(false);
    }

    /// <summary>The app's 主题色 accent (selected style card stroke).</summary>
    public Color AppAccent(bool dark) =>
        ThemeHelper.TintColors(_library?.Prefs.Tint ?? ThemeHelper.ResolveTint(null), dark).Accent;

    /// <summary>The speeds the caption's speed menu offers (same list as Apple's YYPlaybackRate.presets).</summary>
    public static readonly double[] RatePresets = [0.8, 1.0, 1.2, 1.5, 1.8, 2.0, 2.5, 3.0];

    /// <summary>"1×", "1.2×".</summary>
    public static string RateLabel(double rate) =>
        Math.Round(rate, 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";

    public static bool RateMatches(double a, double b) => Math.Abs(a - b) < 0.04;

    /// <summary>Sets the read-aloud rate from the caption's speed menu.</summary>
    public void SetRate(double rate)
    {
        double next = Math.Clamp(rate, 0.5, 3.0);
        PlaybackRate = next;
        if (OnSetRate is { } fn) fn(next);
        else App.CurrentApp?.ActiveMiniPlayerSource?.SetRate(next);
        StateUpdated?.Invoke(false);
    }

    // 暂停 8 秒淡隐 (HideOnPause), as CaptionEngine.handlePauseAutoFade on Apple.
    private static readonly System.TimeSpan PauseFadeDelay = System.TimeSpan.FromSeconds(8);
    private CancellationTokenSource? _pauseFadeCts;

    /// <summary>True once playback has been paused continuously for 8s with HideOnPause on.</summary>
    public bool PausedAutoFaded { get; private set; }

    private void RaiseStateUpdated(bool animateLine)
    {
        var q = _uiQueue;
        if (q is not null && !q.HasThreadAccess)
            q.TryEnqueue(() => StateUpdated?.Invoke(animateLine));
        else
            StateUpdated?.Invoke(animateLine);
    }

    private void HandlePauseAutoFade(bool playing)
    {
        CancellationTokenSource? oldCts;
        CancellationTokenSource? newCts = null;
        bool clearedFade = false;
        lock (_stateLock)
        {
            oldCts = _pauseFadeCts;
            _pauseFadeCts = null;
            if (playing)
            {
                if (PausedAutoFaded)
                {
                    PausedAutoFaded = false;
                    clearedFade = true;
                }
            }
            else if (_settings.HideOnPause)
            {
                newCts = new CancellationTokenSource();
                _pauseFadeCts = newCts;
            }
        }
        DisposeCtsSafe(oldCts);
        if (clearedFade)
        {
            RaiseStateUpdated(false);
            return;
        }
        if (newCts is null) return;
        var token = newCts.Token;
        _ = Task.Delay(PauseFadeDelay, token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            bool shouldNotify = false;
            lock (_stateLock)
            {
                if (!ReferenceEquals(_pauseFadeCts, newCts) || newCts.IsCancellationRequested) return;
                if (IsPlaying || !IsSessionActive || !_settings.HideOnPause) return;
                PausedAutoFaded = true;
                shouldNotify = true;
            }
            if (shouldNotify)
                RaiseStateUpdated(false);
        }, TaskScheduler.Default);
    }

    private void ClearPauseFade()
    {
        CancellationTokenSource? oldCts;
        lock (_stateLock)
        {
            oldCts = _pauseFadeCts;
            _pauseFadeCts = null;
            PausedAutoFaded = false;
        }
        DisposeCtsSafe(oldCts);
    }

    private static void DisposeCtsSafe(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    private void SyncProgressTimerLocked()
    {
        if (IsSessionActive && IsPlaying && _isOverlayOpen)
        {
            _progressTimer ??= new System.Threading.Timer(_ => OnProgressTimerTick(), null, 30, 30);
        }
        else
        {
            var old = _progressTimer;
            _progressTimer = null;
            try { old?.Dispose(); } catch { }
        }
    }

    private void OnProgressTimerTick()
    {
        double nextProgress;
        lock (_stateLock)
        {
            if (!IsSessionActive || !IsPlaying || !_isOverlayOpen)
            {
                SyncProgressTimerLocked();
                return;
            }
            double dtMs = _anchorTimestamp > 0 ? Stopwatch.GetElapsedTime(_anchorTimestamp).TotalMilliseconds : 0.0;
            double safeDur = Math.Max(600.0, _lineDurationMs);
            nextProgress = Math.Clamp((_anchorElapsedMs + Math.Max(0.0, dtMs)) / safeDur, 0.0, 1.0);
            if (Math.Abs(nextProgress - Progress) < 0.0005) return;
            Progress = nextProgress;
        }
        ProgressUpdated?.Invoke(nextProgress);
    }

    public void SetLocked(bool locked)
    {
        if (Locked == locked) return;
        Locked = locked;
        if (_library is not null)
        {
            _library.Prefs.CaptionLocked = locked;
            _library.SavePrefs();
        }
        LockChanged?.Invoke(locked);
    }

    public static CaptionBackdropPreset ParseBackdrop(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "obsidian" => CaptionBackdropPreset.Obsidian,
        "paper" => CaptionBackdropPreset.Paper,
        "pine" => CaptionBackdropPreset.Pine,
        "indigo" => CaptionBackdropPreset.Indigo,
        _ => CaptionBackdropPreset.Frost,
    };

    public static string BackdropKey(CaptionBackdropPreset preset) => preset switch
    {
        CaptionBackdropPreset.Obsidian => "obsidian",
        CaptionBackdropPreset.Paper => "paper",
        CaptionBackdropPreset.Pine => "pine",
        CaptionBackdropPreset.Indigo => "indigo",
        _ => "frost",
    };

    public static string BackdropName(CaptionBackdropPreset preset) => preset switch
    {
        CaptionBackdropPreset.Obsidian => L10n.T("墨玻"),
        CaptionBackdropPreset.Paper => L10n.T("素笺"),
        CaptionBackdropPreset.Pine => L10n.T("松烟"),
        CaptionBackdropPreset.Indigo => L10n.T("暮靛"),
        _ => L10n.T("冰雾"),
    };

    public void SetShowCover(bool showCover)
    {
        if (ShowCover == showCover) return;
        ShowCover = showCover;
        if (_library is not null)
        {
            _library.Prefs.CaptionShowCover = showCover;
            _library.SavePrefs();
        }
        StateUpdated?.Invoke(false);
    }

    public void SetBackdrop(CaptionBackdropPreset preset)
    {
        if (Backdrop == preset) return;
        Backdrop = preset;
        if (_library is not null)
        {
            _library.Prefs.CaptionBackdrop = BackdropKey(preset);
            _library.SavePrefs();
        }
        StateUpdated?.Invoke(false);
    }

    public void SetBackdropOpacity(double opacity)
    {
        double clamped = Math.Clamp(opacity, 0.45, 0.96);
        if (Math.Abs(BackdropOpacity - clamped) < 0.005) return;
        BackdropOpacity = clamped;
        if (_library is not null)
        {
            _library.Prefs.CaptionBackdropOpacity = clamped;
            _library.SavePrefs();
        }
        StateUpdated?.Invoke(false);
    }

    public void SetAltPeek(bool peek)
    {
        if (AltPeek == peek) return;
        AltPeek = peek;
        AltPeekChanged?.Invoke(peek);
    }

    public void SavePosition(double xRatio, double yRatio)
    {
        XRatio = Math.Clamp(xRatio, 0.0, 1.0);
        YRatio = Math.Clamp(yRatio, 0.0, 1.0);
        if (_library is not null)
        {
            _library.Prefs.CaptionXRatio = XRatio;
            _library.Prefs.CaptionYRatio = YRatio;
            _library.SavePrefs();
        }
    }

    public CaptionFrame ClampFrame(
        double width,
        double height,
        double screenW,
        double screenH,
        double insetTop,
        double insetBottom,
        bool snapCenter) =>
        YuyueCoreMethods.CaptionClampFrame(
            XRatio, YRatio, width, height, screenW, screenH, insetTop, insetBottom, snapCenter);

    public void UpdatePlayback(
        CaptionLiveLine nextLine,
        double durationMs,
        double elapsedMs,
        bool playing,
        double rate)
    {
        if (!IsSourceEnabled(nextLine.Source)) return;
        bool changed = !string.Equals(nextLine.Text, Line.Text, StringComparison.Ordinal)
            || nextLine.LineIndex != Line.LineIndex
            || !string.Equals(nextLine.BookId, Line.BookId, StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(nextLine.Speaker))
        {
            if (!string.Equals(nextLine.Speaker, _lastSpeaker, StringComparison.Ordinal))
            {
                _lastSide = _lastSide == "left" ? "right" : "left";
                _lastSpeaker = nextLine.Speaker;
            }
            nextLine = nextLine with { SpeakerSide = _lastSide };
        }

        bool wasActive;
        bool wasPlaying;
        bool lineMetaChanged;
        double safeDur = Math.Max(600.0, durationMs);
        double clampedElapsed = Math.Clamp(elapsedMs, 0.0, safeDur);
        double nextProgress = Math.Clamp(clampedElapsed / safeDur, 0.0, 1.0);

        lock (_stateLock)
        {
            wasActive = IsSessionActive;
            wasPlaying = IsPlaying;
            lineMetaChanged = changed
                || !string.Equals(nextLine.CoverPath, Line.CoverPath, StringComparison.Ordinal)
                || !string.Equals(nextLine.Translation, Line.Translation, StringComparison.Ordinal)
                || !string.Equals(nextLine.ChapterTitle, Line.ChapterTitle, StringComparison.Ordinal)
                || nextLine.Source != Line.Source;
            IsSessionActive = true;
            IsPlaying = playing;
            PlaybackRate = Math.Clamp(rate, 0.5, 3.0);
            _lineDurationMs = safeDur;
            _anchorElapsedMs = clampedElapsed;
            _anchorTimestamp = Stopwatch.GetTimestamp();
            Progress = nextProgress;
            if (lineMetaChanged)
            {
                Line = nextLine;
                if (changed) _cachedSpans = YuyueCoreMethods.CaptionTokenTimings(nextLine.Text);
            }
            SyncProgressTimerLocked();
        }

        if (!wasActive || playing != wasPlaying) HandlePauseAutoFade(playing);
        if (playing && (!wasActive || !wasPlaying)) OnPlaybackBecameActive?.Invoke();

        if (lineMetaChanged || playing != wasPlaying)
        {
            StateUpdated?.Invoke(changed);
        }
        else
        {
            ProgressUpdated?.Invoke(nextProgress);
        }
    }

    public void SyncProgress(
        CaptionSourceKind source,
        double durationMs,
        double elapsedMs,
        bool playing,
        double? rate = null)
    {
        bool playStateChanged;
        double nextProgress;
        lock (_stateLock)
        {
            if (!IsSessionActive || Line.Source != source) return;
            double safeDur = Math.Max(600.0, durationMs);
            double clampedElapsed = Math.Clamp(elapsedMs, 0.0, safeDur);
            nextProgress = Math.Clamp(clampedElapsed / safeDur, 0.0, 1.0);
            playStateChanged = IsPlaying != playing;
            IsPlaying = playing;
            if (rate is double r) PlaybackRate = Math.Clamp(r, 0.5, 3.0);
            _lineDurationMs = safeDur;
            _anchorElapsedMs = clampedElapsed;
            _anchorTimestamp = Stopwatch.GetTimestamp();
            Progress = nextProgress;
            SyncProgressTimerLocked();
        }
        if (playStateChanged)
        {
            HandlePauseAutoFade(playing);
            StateUpdated?.Invoke(false);
        }
        else
        {
            ProgressUpdated?.Invoke(nextProgress);
        }
    }

    public void SetPlaying(bool playing, CaptionSourceKind? source = null)
    {
        bool becamePlaying;
        lock (_stateLock)
        {
            if (!IsSessionActive) return;
            if (source is not null && Line.Source != source.Value) return;
            if (IsPlaying == playing) return;
            if (IsPlaying && !playing && _anchorTimestamp > 0)
            {
                double dtMs = Stopwatch.GetElapsedTime(_anchorTimestamp).TotalMilliseconds;
                _anchorElapsedMs = Math.Clamp(_anchorElapsedMs + Math.Max(0.0, dtMs), 0.0, Math.Max(600.0, _lineDurationMs));
                Progress = Math.Clamp(_anchorElapsedMs / Math.Max(600.0, _lineDurationMs), 0.0, 1.0);
            }
            IsPlaying = playing;
            _anchorTimestamp = Stopwatch.GetTimestamp();
            becamePlaying = playing;
            SyncProgressTimerLocked();
        }
        HandlePauseAutoFade(playing);
        if (becamePlaying) OnPlaybackBecameActive?.Invoke();
        StateUpdated?.Invoke(false);
    }

    public void UpdateFromMiniPlayerSource(IMiniPlayerSource? source)
    {
        if (source is null)
        {
            EndPlayback();
            return;
        }
        if (string.IsNullOrWhiteSpace(source.Subtitle) && string.IsNullOrWhiteSpace(source.Title))
            return;
        var kind = source.SourceId.StartsWith("pdf:", StringComparison.OrdinalIgnoreCase)
            ? CaptionSourceKind.Pdf
            : source.SourceId.StartsWith("audio:", StringComparison.OrdinalIgnoreCase)
                ? CaptionSourceKind.Audiobook
                : source.SourceId.StartsWith("podcast:", StringComparison.OrdinalIgnoreCase)
                    ? CaptionSourceKind.Podcast
                    : CaptionSourceKind.Book;
        string text = string.IsNullOrWhiteSpace(source.Subtitle) ? source.Title : source.Subtitle;
        ClearSourceActions();
        UpdatePlayback(
            new CaptionLiveLine(
                Source: kind,
                BookId: source.SourceId,
                BookTitle: source.Title,
                ChapterTitle: "",
                Text: text,
                CoverPath: source.CoverPath),
            durationMs: Math.Max(1500.0, text.Length * 210.0),
            elapsedMs: source.ProgressRatio * Math.Max(1500.0, text.Length * 210.0),
            playing: source.IsPlaying,
            rate: source.PlaybackRate);
    }

    public void EndPlayback(CaptionSourceKind? source = null)
    {
        lock (_stateLock)
        {
            if (source is not null && Line.Source != source.Value) return;
            IsSessionActive = false;
            IsPlaying = false;
            SyncProgressTimerLocked();
        }
        if (source is null || Line.Source == source.Value)
            ClearSourceActions();
        ClearPauseFade();
        StateUpdated?.Invoke(false);
    }

    public bool IsSourceEnabled(CaptionSourceKind kind) => kind switch
    {
        CaptionSourceKind.Book => _settings.SourceBook,
        CaptionSourceKind.Audiobook => _settings.SourceAudiobook,
        CaptionSourceKind.Podcast => _settings.SourcePodcast,
        CaptionSourceKind.Pdf => _settings.SourcePdf,
        _ => true,
    };

    public static CaptionStyleMeta GetStyleMeta(CaptionStyleId id) =>
        AllStyles.FirstOrDefault(s => s.Id == id) ?? AllStyles[0];

    public static string SubModeJsKey(CaptionSubMode m) => m switch
    {
        CaptionSubMode.Translation => "translation",
        CaptionSubMode.NextLine => "next_line",
        CaptionSubMode.Meta => "meta",
        _ => "auto",
    };

    public static string WeightModeJsKey(CaptionWeightMode m) => m switch
    {
        CaptionWeightMode.Regular => "regular",
        CaptionWeightMode.Medium => "medium",
        CaptionWeightMode.Semibold => "semibold",
        CaptionWeightMode.Bold => "bold",
        _ => "auto",
    };

    public static CaptionLiveLine SampleLine(CaptionStyleId style) =>
        style == CaptionStyleId.Prism
            ? new CaptionLiveLine(
                CaptionSourceKind.Book, null, "The Little Prince", "Ch. XXI",
                "It is only with the heart that one can see rightly.",
                PrevText: "Here is my secret. It is very simple.",
                NextText: "What is essential is invisible to the eye.",
                Translation: "只有用心才能看得清。",
                Speaker: "The Fox", SpeakerSide: "left", TimeLabel: "02:04", SeqLabel: "02 / 05", LineIndex: 1)
            : new CaptionLiveLine(
                CaptionSourceKind.Book, null, "红楼梦", "第三回",
                "天下真有这样标致的人物，我今儿才算见了！",
                PrevText: "你们听听，这可是咱们家有名的“凤辣子”来了。",
                NextText: "只听后院中有人笑声：“我来迟了，不曾迎接远客！”",
                Speaker: "王熙凤", SpeakerSide: "right", TimeLabel: "01:30", SeqLabel: "01 / 05", LineIndex: 0);

    internal static string SafeFirstTextElement(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string trimmed = text.Trim();
        return trimmed.Length == 0 ? "" : StringInfo.GetNextTextElement(trimmed, 0);
    }

    internal static string SafeFirstTextElements(string? text, int maxElements)
    {
        if (string.IsNullOrEmpty(text) || maxElements <= 0) return "";
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        var sb = new System.Text.StringBuilder();
        int count = 0;
        while (count < maxElements && enumerator.MoveNext())
        {
            sb.Append(enumerator.GetTextElement());
            count++;
        }
        return sb.ToString();
    }

    public string BuildBridgeJson(
        bool lightBg,
        bool lit,
        bool altPeek = false,
        bool animateLine = false,
        bool previewMode = false,
        bool compact = false,
        bool centered = false,
        CaptionSettings? overrideSettings = null,
        CaptionLiveLine? overrideLine = null,
        double? overrideProgress = null,
        bool? overridePlaying = null)
    {
        var cfg = overrideSettings ?? _settings;
        var activeLine = overrideLine ?? (string.IsNullOrEmpty(Line.Text) ? SampleLine(cfg.Style) : Line);
        var spans = string.Equals(activeLine.Text, Line.Text, StringComparison.Ordinal) && _cachedSpans.Length > 0
            ? _cachedSpans
            : YuyueCoreMethods.CaptionTokenTimings(activeLine.Text);
        string speakerKey = !string.IsNullOrWhiteSpace(activeLine.Speaker)
            ? activeLine.Speaker
            : !string.IsNullOrWhiteSpace(activeLine.ChapterTitle) ? activeLine.ChapterTitle : activeLine.BookTitle;
        string speakerColor = YuyueCoreMethods.CaptionSpeakerColorHex(speakerKey);

        JsonObject styleParams;
        try
        {
            styleParams = JsonNode.Parse(cfg.StyleParamsJson) as JsonObject ?? new JsonObject();
        }
        catch
        {
            styleParams = new JsonObject();
        }

        var tokensArray = new JsonArray();
        foreach (var sp in spans)
        {
            tokensArray.Add(new JsonObject
            {
                ["text"] = sp.Text,
                ["startRatio"] = sp.StartRatio,
                ["endRatio"] = sp.EndRatio,
                ["isWhitespace"] = sp.IsWhitespace,
            });
        }

        var root = new JsonObject
        {
            ["style"] = GetStyleMeta(cfg.Style).JsKey,
            ["playing"] = overridePlaying ?? (previewMode || IsPlaying),
            ["progress"] = overrideProgress ?? (previewMode ? 0.44 : Progress),
            ["lightBg"] = lightBg,
            ["lit"] = lit,
            ["altPeek"] = altPeek,
            ["animateLine"] = animateLine,
            ["previewMode"] = previewMode,
            ["compact"] = compact,
            ["centered"] = centered,
            ["labels"] = new JsonObject
            {
                ["prismPeek"] = L10n.T("译 · 悬停破雾"),
                ["prismBilingual"] = L10n.T("EN ⇄ 中"),
                ["nextLine"] = L10n.T("下句预告"),
                ["reading"] = L10n.T("朗读"),
                ["prevLine"] = L10n.T("上一句"),
                ["brand"] = L10n.T("语阅"),
            },
            ["config"] = new JsonObject
            {
                ["fontId"] = cfg.FontId,
                ["fontSize"] = cfg.FontSize,
                ["weightMode"] = WeightModeJsKey(cfg.WeightMode),
                ["tracking"] = cfg.Tracking,
                ["rows"] = cfg.Rows,
                ["subMode"] = SubModeJsKey(cfg.SubMode),
                ["unreadOpacity"] = cfg.UnreadOpacity,
                ["accentHex"] = cfg.AccentHex,
                ["styleParams"] = styleParams,
            },
            ["line"] = new JsonObject
            {
                ["text"] = activeLine.Text,
                ["prevText"] = activeLine.PrevText,
                ["nextText"] = activeLine.NextText,
                ["trans"] = activeLine.Translation,
                ["speaker"] = activeLine.Speaker,
                ["speakerSide"] = activeLine.SpeakerSide,
                ["speakerAvatar"] = SafeFirstTextElement(activeLine.Speaker),
                ["speakerColor"] = speakerColor,
                ["bookTitle"] = activeLine.BookTitle,
                ["chapter"] = activeLine.ChapterTitle,
                ["timeLabel"] = activeLine.TimeLabel,
                ["seqLabel"] = activeLine.SeqLabel,
                ["lineIndex"] = activeLine.LineIndex,
                ["tokens"] = tokensArray,
            },
        };

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }
}
