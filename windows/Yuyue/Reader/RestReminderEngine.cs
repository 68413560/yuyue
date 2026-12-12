using Yuyue.Core;

namespace Yuyue.Reader;

/// <summary>
/// Pure, UI-free state machine for reading rest reminders (1:1 parity with Apple/Android RestReminderClock).
/// </summary>
public sealed class RestReminderClock
{
    public const int MinMinutes = 5;
    public const int MaxMinutes = 180;
    public const int DefaultMinutes = 45;
    public const int SliderMinMinutes = 10;
    public const int SliderMaxMinutes = 120;
    public const int SliderStep = 5;
    public const int IdlePauseSeconds = 180;
    public const int NaturalBreakResetSeconds = 300;
    public const int SnoozeSeconds = 600;
    public static readonly int[] Presets = [20, 30, 45, 60];

    public bool Enabled { get; set; }
    public int IntervalMinutes { get; private set; } = DefaultMinutes;
    public bool SkipDuringSleep { get; set; } = true;
    public bool PauseAudioOnRemind { get; set; } = true;

    public int ElapsedSeconds { get; private set; }
    public int PausedSeconds { get; private set; }
    public bool BannerVisible { get; private set; }

    public RestReminderClock(
        bool enabled = false,
        int intervalMinutes = DefaultMinutes,
        bool skipDuringSleep = true,
        bool pauseAudioOnRemind = true)
    {
        Enabled = enabled;
        IntervalMinutes = ClampMinutes(intervalMinutes);
        SkipDuringSleep = skipDuringSleep;
        PauseAudioOnRemind = pauseAudioOnRemind;
    }

    public static int ClampMinutes(int raw) => Math.Clamp(raw, MinMinutes, MaxMinutes);

    public int IntervalSeconds => ClampMinutes(IntervalMinutes) * 60;
    public int RemainingSeconds => Math.Max(0, IntervalSeconds - ElapsedSeconds);
    public int RemainingMinutesCeil => Math.Max(1, (int)Math.Ceiling(RemainingSeconds / 60.0));
    public int ElapsedMinutes => Math.Max(0, ElapsedSeconds / 60);
    public double Progress => !Enabled || IntervalSeconds <= 0
        ? 0.0
        : Math.Clamp((double)ElapsedSeconds / IntervalSeconds, 0.0, 1.0);

    public bool IsPausedBySleep(bool isSleepArmed) => Enabled && SkipDuringSleep && isSleepArmed;

    public void SetIntervalMinutes(int raw)
    {
        int clamped = ClampMinutes(raw);
        IntervalMinutes = clamped;
        int limit = clamped * 60;
        if (ElapsedSeconds >= limit)
            ElapsedSeconds = Math.Max(0, limit - 60);
    }

    /// <summary>
    /// Advances by <paramref name="deltaSeconds"/> (typically 1).
    /// Returns true on the exact tick that newly opens the reminder banner.
    /// </summary>
    public bool Tick(
        int deltaSeconds,
        bool isActiveSession,
        bool isForeground,
        bool isListening,
        bool isSleepArmed,
        int secondsSinceActivity)
    {
        if (deltaSeconds <= 0) return false;
        if (!Enabled)
        {
            BannerVisible = false;
            PausedSeconds = 0;
            return false;
        }
        if (BannerVisible) return false;

        bool active = isActiveSession
            && isForeground
            && !IsPausedBySleep(isSleepArmed)
            && (isListening || secondsSinceActivity < IdlePauseSeconds);

        if (!active)
        {
            if (ElapsedSeconds > 0)
            {
                PausedSeconds += deltaSeconds;
                if (PausedSeconds >= NaturalBreakResetSeconds)
                {
                    ElapsedSeconds = 0;
                    PausedSeconds = 0;
                }
            }
            return false;
        }

        PausedSeconds = 0;
        ElapsedSeconds += deltaSeconds;
        if (ElapsedSeconds >= IntervalSeconds)
        {
            ElapsedSeconds = IntervalSeconds;
            BannerVisible = true;
            return true;
        }
        return false;
    }

    /// <summary>再读 10 分: dismisses the banner and reminds again in at most 10 minutes.</summary>
    public void Snooze()
    {
        BannerVisible = false;
        PausedSeconds = 0;
        int snooze = Math.Min(SnoozeSeconds, IntervalSeconds);
        ElapsedSeconds = Math.Max(0, IntervalSeconds - snooze);
    }

    /// <summary>知道了: dismisses the banner and starts a fresh interval.</summary>
    public void Acknowledge()
    {
        BannerVisible = false;
        ElapsedSeconds = 0;
        PausedSeconds = 0;
    }

    public void Reset()
    {
        BannerVisible = false;
        ElapsedSeconds = 0;
        PausedSeconds = 0;
    }
}

/// <summary>
/// Shared process-wide rest reminder coordinator persisted through <see cref="UserPrefs"/>.
/// </summary>
public sealed class RestReminderService
{
    public sealed record SessionSnapshot(bool IsListening, bool IsSleepArmed, Action PauseListening);

    public static RestReminderService Shared { get; } = new();

    private readonly Dictionary<Guid, Func<SessionSnapshot>> _sessions = new();
    private DateTime _lastActivityUtc = DateTime.UtcNow;
    private bool _hydrated;
    private LibraryService? _library;

    public RestReminderClock Clock { get; } = new();
    public event Action? StateChanged;

    private RestReminderService() { }

    public void AttachLibrary(LibraryService library)
    {
        _library = library;
        if (_hydrated) return;
        _hydrated = true;
        Clock.Enabled = library.Prefs.RestReminderEnabled;
        Clock.SetIntervalMinutes(library.Prefs.RestReminderIntervalMinutes);
        Clock.SkipDuringSleep = library.Prefs.RestReminderSkipDuringSleep;
        Clock.PauseAudioOnRemind = library.Prefs.RestReminderPauseAudio;
    }

    public void BeginSession(Guid id, LibraryService library, Func<SessionSnapshot> provider)
    {
        AttachLibrary(library);
        _sessions[id] = provider;
        _lastActivityUtc = DateTime.UtcNow;
        StateChanged?.Invoke();
    }

    public void EndSession(Guid id)
    {
        _sessions.Remove(id);
        StateChanged?.Invoke();
    }

    public void RecordActivity() => _lastActivityUtc = DateTime.UtcNow;

    public void SetEnabled(bool enabled)
    {
        if (Clock.Enabled == enabled) return;
        Clock.Enabled = enabled;
        if (!enabled) Clock.Reset();
        _lastActivityUtc = DateTime.UtcNow;
        if (_library is not null)
        {
            _library.Prefs.RestReminderEnabled = enabled;
            _library.SavePrefs();
        }
        StateChanged?.Invoke();
    }

    public void SetIntervalMinutes(int minutes)
    {
        int clamped = RestReminderClock.ClampMinutes(minutes);
        if (Clock.IntervalMinutes == clamped) return;
        Clock.SetIntervalMinutes(clamped);
        if (_library is not null)
        {
            _library.Prefs.RestReminderIntervalMinutes = clamped;
            _library.SavePrefs();
        }
        StateChanged?.Invoke();
    }

    public void SetSkipDuringSleep(bool skip)
    {
        if (Clock.SkipDuringSleep == skip) return;
        Clock.SkipDuringSleep = skip;
        if (_library is not null)
        {
            _library.Prefs.RestReminderSkipDuringSleep = skip;
            _library.SavePrefs();
        }
        StateChanged?.Invoke();
    }

    public void SetPauseAudio(bool pause)
    {
        if (Clock.PauseAudioOnRemind == pause) return;
        Clock.PauseAudioOnRemind = pause;
        if (_library is not null)
        {
            _library.Prefs.RestReminderPauseAudio = pause;
            _library.SavePrefs();
        }
        StateChanged?.Invoke();
    }

    public void Snooze()
    {
        Clock.Snooze();
        _lastActivityUtc = DateTime.UtcNow;
        StateChanged?.Invoke();
    }

    public void Acknowledge()
    {
        Clock.Acknowledge();
        _lastActivityUtc = DateTime.UtcNow;
        StateChanged?.Invoke();
    }

    public void ResetTimer()
    {
        Clock.Reset();
        _lastActivityUtc = DateTime.UtcNow;
        StateChanged?.Invoke();
    }

    public void TickFromOwner(Guid callerSessionId, bool isForeground)
    {
        if (!Clock.Enabled || _sessions.Count == 0) return;
        // Only the first active session drives the 1-second clock so split-screen panes never double-count.
        using var enumerator = _sessions.Keys.GetEnumerator();
        if (!enumerator.MoveNext() || enumerator.Current != callerSessionId) return;

        var snapshots = new List<SessionSnapshot>(_sessions.Count);
        foreach (var provider in _sessions.Values)
            snapshots.Add(provider());

        bool anyListening = snapshots.Any(s => s.IsListening);
        bool anySleep = snapshots.Any(s => s.IsSleepArmed);
        int idle = Math.Max(0, (int)(DateTime.UtcNow - _lastActivityUtc).TotalSeconds);

        bool triggered = Clock.Tick(
            deltaSeconds: 1,
            isActiveSession: _sessions.Count > 0,
            isForeground: isForeground,
            isListening: anyListening,
            isSleepArmed: anySleep,
            secondsSinceActivity: idle);

        if (triggered && Clock.PauseAudioOnRemind)
        {
            foreach (var snap in snapshots)
            {
                if (snap.IsListening) snap.PauseListening();
            }
        }
        StateChanged?.Invoke();
    }
}
