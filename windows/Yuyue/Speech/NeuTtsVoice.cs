using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Yuyue.Core;

namespace Yuyue.Speech;

public enum NeuTtsStateKind
{
    Unsupported,
    Idle,
    Downloading,
    Ready,
    Failed,
}

/// <summary>
/// Cross-platform 9-language lightweight offline neural narrator (<c>NeuTTS Mini 1</c>, ~67 MB, NeuTTS Open License v1.1).
/// Mirrors <c>apple/Yuyue/Speech/NeuTtsModel.swift</c> and <c>android/.../NeuTtsVoice.kt</c>.
/// </summary>
public sealed class NeuTtsVoiceModel
{
    public const string ModelName = "neutts-mini-1";
    public const string BaseArchiveName = "neutts-mini-1-base.zip";
    public const string BaseBundleUrl = "https://github.com/inokoru/yuyue/releases/download/models-1/neutts-mini-1-base.zip";
    public const string BaseBundleDigest = "sha256:a10d917bb28273dec430da2dbf6ba651587f6ef7d1a1f8b67e22781dd43911f7";
    public const long BaseBundleBytes = 69_814_342L;
    public const int TotalMb = 67;

    public const string JaArchiveName = "neutts-mini-1-ja.zip";
    public const string JaBundleUrl = "https://github.com/inokoru/yuyue/releases/download/models-1/neutts-mini-1-ja.zip";
    public const string JaBundleDigest = "sha256:1a76d899cb1ca2f05ff5c418f5f06e0317a435df3db4bbf335596448ead92564";
    public const long JaBundleBytes = 23_643_018L;
    public const int JaTotalMb = 23;

    public const string BackboneFileName = "neutts-backbone-q8_0.gguf";
    public const string DecoderFileName = "neutts-decoder-q8_0.gguf";

    private static bool? s_cachedRuntime;
    private static readonly Lazy<HashSet<string>> s_supportedLanguages = new(() =>
    {
        try
        {
            return new HashSet<string>(YuyueCoreMethods.NeuttsSupportedLanguages(), StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(["zh", "en", "ja", "ko", "fr", "de", "es", "it", "pt"], StringComparer.OrdinalIgnoreCase);
        }
    });

    private readonly string _dataDir;
    private readonly Action<string, string>? _applyPendingVoice;
    private readonly Dictionary<string, string> _pendingVoices = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _jaDownloadCts;
    private long _downloadRunId;
    private volatile bool _installedCached;
    private NeuTtsVoiceSpec[]? _speakersCached;

    public NeuTtsStateKind State { get; private set; } = NeuTtsStateKind.Idle;
    public double DownloadProgress { get; private set; }
    public string StatusMessage { get; private set; } = "";

    public NeuTtsStateKind JaState { get; private set; } = NeuTtsStateKind.Idle;
    public double JaDownloadProgress { get; private set; }

    public string? ReadyOfflineVoice { get; private set; }

    public event Action? StateChanged;
    public event Action? Ready;

    public NeuTtsVoiceModel(string dataDir, Action<string, string>? applyPendingVoice = null)
    {
        _dataDir = dataDir;
        _applyPendingVoice = applyPendingVoice;
        RefreshState();
    }

    public static bool IsArchSupported =>
        RuntimeInformation.ProcessArchitecture == Architecture.X64;

    public static string HintDir => AppContext.BaseDirectory;

    public static bool RuntimeAvailable()
    {
        if (!IsArchSupported) return false;
        if (s_cachedRuntime is { } cached) return cached;
        try
        {
            bool ok = YuyueCoreMethods.NeuttsRuntimeAvailable(HintDir);
            s_cachedRuntime = ok;
            return ok;
        }
        catch
        {
            return false;
        }
    }

    public string ModelDir => Path.Combine(_dataDir, "models", ModelName);
    public string BackbonePath => Path.Combine(ModelDir, BackboneFileName);
    public string DecoderPath => Path.Combine(ModelDir, DecoderFileName);
    public string VoiceFilePath(string voiceKey) => Path.Combine(ModelDir, "voices", $"{voiceKey}.mtv");

    public string? DataDirPath
    {
        get
        {
            string local = Path.Combine(ModelDir, "neutts-data");
            if (Directory.Exists(local)) return local;
            string bundled = Path.Combine(AppContext.BaseDirectory, "neutts-data");
            if (Directory.Exists(bundled)) return bundled;
            return null;
        }
    }

    public bool IsInstalled
    {
        get
        {
            if (_installedCached) return true;
            if (File.Exists(BackbonePath) && File.Exists(DecoderPath))
            {
                _installedCached = true;
                return true;
            }
            return false;
        }
    }

    public bool IsJapaneseInstalled =>
        File.Exists(Path.Combine(ModelDir, "japanese", "sys.dic"));

    public bool IsReadyToSpeak => IsInstalled && RuntimeAvailable();

    public static bool SupportsLanguage(string? language)
    {
        string trimmed = (language ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed)) return false;
        int sep = trimmed.IndexOfAny(['-', '_']);
        string primary = (sep > 0 ? trimmed[..sep] : trimmed).ToLowerInvariant();
        if (primary is "cmn" or "jp") return true;
        return s_supportedLanguages.Value.Contains(primary);
    }

    public static string NormalizeLanguage(string? language)
    {
        string raw = string.IsNullOrWhiteSpace(language) ? "zh" : language.Trim();
        try { return YuyueCoreMethods.NeuttsNormalizeLanguage(raw); }
        catch { return raw.ToLowerInvariant().StartsWith("en", StringComparison.Ordinal) ? "en" : "zh"; }
    }

    public static string PrimaryLanguage(string? language)
    {
        string norm = NormalizeLanguage(language);
        int sep = norm.IndexOf('-');
        return (sep > 0 ? norm[..sep] : norm).ToLowerInvariant();
    }

    public void RefreshState()
    {
        if (!RuntimeAvailable())
        {
            if (State != NeuTtsStateKind.Downloading)
            {
                State = NeuTtsStateKind.Unsupported;
                StatusMessage = "";
            }
            if (JaState != NeuTtsStateKind.Downloading)
                JaState = NeuTtsStateKind.Unsupported;
            return;
        }
        if (State != NeuTtsStateKind.Downloading)
        {
            if (IsInstalled)
            {
                State = NeuTtsStateKind.Ready;
                DownloadProgress = 1.0;
                StatusMessage = $"已就绪（{GetAllSpeakers().Count} 个 9 语离线音色）";
            }
            else
            {
                _installedCached = false;
                State = NeuTtsStateKind.Idle;
                DownloadProgress = 0;
                StatusMessage = "";
            }
        }
        if (JaState != NeuTtsStateKind.Downloading)
        {
            JaState = IsJapaneseInstalled ? NeuTtsStateKind.Ready : NeuTtsStateKind.Idle;
            JaDownloadProgress = IsJapaneseInstalled ? 1.0 : 0.0;
        }
    }

    public IReadOnlyList<NeuTtsVoiceSpec> GetAllSpeakers()
    {
        var cached = _speakersCached;
        if (cached is not null) return cached;
        try
        {
            var list = YuyueCoreMethods.NeuttsBuiltinVoices();
            if (list is { Length: > 0 })
            {
                _speakersCached = list;
                return list;
            }
        }
        catch { }
        return Array.Empty<NeuTtsVoiceSpec>();
    }

    public IReadOnlyList<NeuTtsVoiceSpec> GetSpeakers(string? language)
    {
        var all = GetAllSpeakers();
        if (string.IsNullOrWhiteSpace(language)) return all;
        if (!SupportsLanguage(language)) return Array.Empty<NeuTtsVoiceSpec>();
        string want = PrimaryLanguage(language);
        return all.Where(s => string.Equals(s.Lang, want, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    public NeuTtsVoiceSpec? DefaultNarrator(string? language)
    {
        if (!IsReadyToSpeak || !SupportsLanguage(language)) return null;
        var list = GetSpeakers(language);
        if (list.Count == 0) return null;
        return list.FirstOrDefault(s => s.Narrator) ?? list[0];
    }

    public NeuTtsVoiceSpec? FindSpeaker(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || !id.StartsWith("neutts.", StringComparison.Ordinal)) return null;
        return GetAllSpeakers().FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
    }

    public void QueueSelection(string voiceId, string languageKey = "zh")
    {
        if (string.IsNullOrWhiteSpace(voiceId)) return;
        lock (_pendingVoices) _pendingVoices[languageKey] = voiceId;
        if (State is NeuTtsStateKind.Idle or NeuTtsStateKind.Failed)
            _ = DownloadAsync();
        else
            Notify();
    }

    public async Task DownloadAsync()
    {
        if (State == NeuTtsStateKind.Downloading) return;
        if (!RuntimeAvailable())
        {
            State = NeuTtsStateKind.Unsupported;
            Notify();
            return;
        }
        RefreshState();
        if (IsInstalled)
        {
            ApplyPendingVoices();
            Notify();
            Ready?.Invoke();
            return;
        }

        _downloadCts?.Cancel();
        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;
        long runId = Interlocked.Increment(ref _downloadRunId);

        State = NeuTtsStateKind.Downloading;
        DownloadProgress = 0.0;
        StatusMessage = "正在连接 NeuTTS 语音包下载源…";
        Notify();

        try
        {
            string modelsRoot = Path.Combine(_dataDir, "models");
            Directory.CreateDirectory(modelsRoot);

            try
            {
                string? root = Path.GetPathRoot(Path.GetFullPath(modelsRoot));
                if (!string.IsNullOrEmpty(root))
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady && drive.AvailableFreeSpace < BaseBundleBytes * 2)
                        throw new IOException($"磁盘可用空间不足（需要约 {Math.Ceiling(BaseBundleBytes * 2 / (1024.0 * 1024.0))} MB 可用空间）。");
                }
            }
            catch (IOException) { throw; }
            catch { }

            string tmpZip = Path.Combine(modelsRoot, $".{ModelName}.zip.part");
            string unpackDir = Path.Combine(modelsRoot, $".unpack-{ModelName}");
            var urls = ModelDownload.CandidateUrls(BaseArchiveName, BaseBundleUrl);

            try
            {
                await ModelDownload.DownloadWithResumeAsync(
                    urls,
                    tmpZip,
                    BaseBundleBytes,
                    BaseBundleDigest,
                    (done, total) => ReportProgress(runId, done, total > 0 ? total : BaseBundleBytes),
                    ct);

                StatusMessage = "正在解压 NeuTTS 离线语音…";
                Notify();

                await Task.Run(() =>
                {
                    if (Directory.Exists(unpackDir)) Directory.Delete(unpackDir, true);
                    YuyueCoreMethods.UnpackModel(tmpZip, unpackDir);
                    string inner = Path.Combine(unpackDir, ModelName);
                    string src = Directory.Exists(inner) ? inner : unpackDir;
                    if (Directory.Exists(ModelDir)) Directory.Delete(ModelDir, true);
                    Directory.Move(src, ModelDir);
                }, ct);

                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
            }
            finally
            {
                try { if (Directory.Exists(unpackDir)) Directory.Delete(unpackDir, true); } catch { }
            }

            _installedCached = false;
            RefreshState();
            if (!IsInstalled) throw new UserFacingException("NeuTTS 离线语音文件不完整，请重新下载");
            ApplyPendingVoices();
            Notify();
            Ready?.Invoke();
        }
        catch (OperationCanceledException)
        {
            State = NeuTtsStateKind.Idle;
            DownloadProgress = 0;
            StatusMessage = "已取消下载";
            Notify();
        }
        catch (Exception ex)
        {
            State = NeuTtsStateKind.Failed;
            StatusMessage = UserErrorFormatter.Format(ex, "NeuTTS 离线语音下载失败，请检查网络后重试");
            Notify();
        }
    }

    public void CancelDownload()
    {
        try { _downloadCts?.Cancel(); } catch { }
    }

    public async Task DownloadJapaneseAsync()
    {
        if (JaState == NeuTtsStateKind.Downloading || !RuntimeAvailable()) return;
        if (IsJapaneseInstalled)
        {
            JaState = NeuTtsStateKind.Ready;
            JaDownloadProgress = 1.0;
            Notify();
            return;
        }
        _jaDownloadCts?.Cancel();
        _jaDownloadCts = new CancellationTokenSource();
        var ct = _jaDownloadCts.Token;
        JaState = NeuTtsStateKind.Downloading;
        JaDownloadProgress = 0.0;
        Notify();
        try
        {
            Directory.CreateDirectory(ModelDir);
            string tmpZip = Path.Combine(ModelDir, $".{JaArchiveName}.part");
            string unpackDir = Path.Combine(ModelDir, ".unpack-ja");
            var urls = ModelDownload.CandidateUrls(JaArchiveName, JaBundleUrl);
            try
            {
                await ModelDownload.DownloadWithResumeAsync(
                    urls,
                    tmpZip,
                    JaBundleBytes,
                    JaBundleDigest,
                    (done, total) =>
                    {
                        long denom = total > 0 ? total : JaBundleBytes;
                        double p = Math.Clamp((double)done / Math.Max(1L, denom), 0.0, 0.99);
                        if (Math.Abs(p - JaDownloadProgress) >= 0.02)
                        {
                            JaDownloadProgress = p;
                            Notify();
                        }
                    },
                    ct);
                await Task.Run(() =>
                {
                    if (Directory.Exists(unpackDir)) Directory.Delete(unpackDir, true);
                    YuyueCoreMethods.UnpackModel(tmpZip, unpackDir);
                    foreach (string dir in Directory.GetDirectories(unpackDir))
                    {
                        string dst = Path.Combine(ModelDir, Path.GetFileName(dir));
                        if (Directory.Exists(dst)) Directory.Delete(dst, true);
                        Directory.Move(dir, dst);
                    }
                    foreach (string file in Directory.GetFiles(unpackDir))
                    {
                        string dst = Path.Combine(ModelDir, Path.GetFileName(file));
                        if (File.Exists(dst)) File.Delete(dst);
                        File.Move(file, dst);
                    }
                }, ct);
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
            }
            finally
            {
                try { if (Directory.Exists(unpackDir)) Directory.Delete(unpackDir, true); } catch { }
            }
            JaState = IsJapaneseInstalled ? NeuTtsStateKind.Ready : NeuTtsStateKind.Failed;
            JaDownloadProgress = IsJapaneseInstalled ? 1.0 : 0.0;
            Notify();
        }
        catch (OperationCanceledException)
        {
            JaState = IsJapaneseInstalled ? NeuTtsStateKind.Ready : NeuTtsStateKind.Idle;
            JaDownloadProgress = IsJapaneseInstalled ? 1.0 : 0.0;
            Notify();
        }
        catch
        {
            JaState = NeuTtsStateKind.Failed;
            Notify();
        }
    }

    public void CancelJapaneseDownload()
    {
        try { _jaDownloadCts?.Cancel(); } catch { }
    }

    public void DeleteInstalledModel()
    {
        CancelDownload();
        CancelJapaneseDownload();
        _installedCached = false;
        NeuTtsEngineHost.Instance.CloseSession();
        try { if (Directory.Exists(ModelDir)) Directory.Delete(ModelDir, true); } catch { }
        try
        {
            string part = Path.Combine(_dataDir, "models", $".{ModelName}.zip.part");
            if (File.Exists(part)) File.Delete(part);
        }
        catch { }
        try
        {
            string cacheDir = Path.Combine(_dataDir, "cache", "neutts");
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        }
        catch { }
        ReadyOfflineVoice = null;
        RefreshState();
        Notify();
    }

    public void AcceptReadyOfflineVoice()
    {
        ReadyOfflineVoice = null;
        FlushPendingVoicesImmediate();
        Notify();
    }

    public void DismissReadyOfflineVoice()
    {
        ReadyOfflineVoice = null;
        lock (_pendingVoices) _pendingVoices.Clear();
        Notify();
    }

    internal void FlushDeferredVoiceIfIdle()
    {
        if (AudioPlayer.IsAnyActivelyPlaying || !IsReadyToSpeak) return;
        bool hadPending;
        lock (_pendingVoices) hadPending = _pendingVoices.Count > 0;
        if (hadPending)
        {
            ReadyOfflineVoice = null;
            FlushPendingVoicesImmediate();
        }
    }

    private void ApplyPendingVoices()
    {
        if (AudioPlayer.IsAnyActivelyPlaying)
        {
            string? candidate = null;
            lock (_pendingVoices)
            {
                candidate = _pendingVoices.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            }
            ReadyOfflineVoice = candidate ?? DefaultNarrator("zh")?.Id ?? "neutts.mei";
            return;
        }
        ReadyOfflineVoice = null;
        FlushPendingVoicesImmediate();
    }

    private void FlushPendingVoicesImmediate()
    {
        KeyValuePair<string, string>[] items;
        lock (_pendingVoices)
        {
            items = _pendingVoices.ToArray();
            _pendingVoices.Clear();
        }
        foreach (var kv in items)
        {
            try { _applyPendingVoice?.Invoke(kv.Key, kv.Value); } catch { }
        }
    }

    private void ReportProgress(long runId, long downloaded, long total)
    {
        if (total <= 0 || Interlocked.Read(ref _downloadRunId) != runId || State != NeuTtsStateKind.Downloading) return;
        double p = Math.Clamp((double)downloaded / total, 0.0, 0.99);
        if (Math.Abs(p - DownloadProgress) >= 0.01)
        {
            DownloadProgress = p;
            StatusMessage = $"正在下载 NeuTTS 离线语音… {(int)Math.Round(p * 100)}%";
            Notify();
        }
    }

    private void Notify() => StateChanged?.Invoke();
}

/// <summary>
/// Serialized native <see cref="NeuTtsEngine"/> host and sentence-level WAV cache (24 kHz mono).
/// </summary>
public sealed class NeuTtsEngineHost : IDisposable
{
    public const int SampleRate = 24_000;
    private const string CacheVersion = "neutts-mini-1-v1";
    private const long MaxCacheBytes = 180L * 1024L * 1024L;

    public static NeuTtsEngineHost Instance { get; } = new();

    private readonly SemaphoreSlim _inferGate = new(1, 1);
    private string? _heldDir;
    private NeuTtsEngine? _heldEngine;
    private int _writesSinceTrim;

    private NeuTtsEngineHost() { }

    public void CloseSession()
    {
        _inferGate.Wait();
        try
        {
            if (_heldEngine is not null)
            {
                try { _heldEngine.Cancel(); } catch { }
                try { _heldEngine.Dispose(); } catch { }
                _heldEngine = null;
            }
            _heldDir = null;
        }
        finally { _inferGate.Release(); }
    }

    public void Dispose()
    {
        CloseSession();
        _inferGate.Dispose();
    }

    public async Task<byte[]?> SynthesizeWavAsync(
        NeuTtsVoiceModel model,
        string dataDir,
        NeuTtsVoiceSpec speaker,
        string text,
        string language,
        CancellationToken ct = default)
    {
        string plain = CardVoiceEngine.PlainSpokenText(text);
        if (!plain.Any(char.IsLetterOrDigit)) return null;
        if (!model.IsReadyToSpeak) return null;

        string targetLang = NeuTtsVoiceModel.NormalizeLanguage(string.IsNullOrWhiteSpace(language) ? speaker.Lang : language);
        if (string.Equals(targetLang, "ja", StringComparison.OrdinalIgnoreCase) && !model.IsJapaneseInstalled)
            throw new UserFacingException("日文离线朗读需要先下载日文词典（约 23 MB）");

        string voicePath = model.VoiceFilePath(speaker.VoiceKey);
        if (!File.Exists(voicePath))
            throw new UserFacingException("未找到对应的 NeuTTS 音色文件");

        string cachePath = GetCacheFilePath(dataDir, speaker.Id, targetLang, plain);
        if (File.Exists(cachePath))
        {
            try
            {
                byte[] cached = await File.ReadAllBytesAsync(cachePath, ct).ConfigureAwait(false);
                if (cached.Length > 44)
                {
                    _ = Task.Run(() => { try { File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow); } catch { } });
                    return cached;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        byte[]? synthesized = null;
        await _inferGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            synthesized = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var engine = EnsureLoaded(model);
                if (engine is null) return null;
                using var registration = ct.Register(() =>
                {
                    try { engine.Cancel(); } catch { }
                });
                var audio = engine.Synthesize(
                    voicePath: voicePath,
                    transcript: speaker.Transcript,
                    voiceLang: speaker.Lang,
                    text: plain,
                    textLang: targetLang,
                    seed: 0UL);
                ct.ThrowIfCancellationRequested();
                if (audio.Samples is null || audio.Samples.Length == 0) return null;
                int rate = audio.SampleRate > 0 ? (int)audio.SampleRate : SampleRate;
                return EncodeWavMono16(audio.Samples, rate);
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        finally { _inferGate.Release(); }

        ct.ThrowIfCancellationRequested();
        if (synthesized is not null)
        {
            byte[] toCache = synthesized;
            _ = Task.Run(() => TryWriteCache(cachePath, toCache));
        }
        return synthesized;
    }

    private NeuTtsEngine? EnsureLoaded(NeuTtsVoiceModel model)
    {
        string dir = model.ModelDir;
        if (_heldEngine is not null && string.Equals(_heldDir, dir, StringComparison.OrdinalIgnoreCase))
            return _heldEngine;
        if (!model.IsReadyToSpeak) return null;

        if (_heldEngine is not null)
        {
            try { _heldEngine.Cancel(); } catch { }
            try { _heldEngine.Dispose(); } catch { }
            _heldEngine = null;
        }
        _heldDir = null;

        _heldEngine = NeuTtsEngine.Open(
            backbonePath: model.BackbonePath,
            decoderPath: model.DecoderPath,
            dataDir: model.DataDirPath,
            threads: 0u,
            useNeuralEngine: false,
            hintDir: NeuTtsVoiceModel.HintDir);
        _heldDir = dir;
        return _heldEngine;
    }

    private static byte[] EncodeWavMono16(float[] samples, int sampleRate)
    {
        int dataBytes = samples.Length * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        for (int i = 0; i < samples.Length; i++)
        {
            float clamped = Math.Clamp(samples[i], -1f, 1f);
            bw.Write((short)(clamped * 32767f));
        }
        return ms.ToArray();
    }

    private static string GetCacheFilePath(string dataDir, string speakerId, string language, string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{CacheVersion}|{speakerId}|{language}|{text}"));
        string hex = Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
        return Path.Combine(dataDir, "cache", "neutts", $"{hex}.wav");
    }

    private void TryWriteCache(string cachePath, byte[] wavBytes)
    {
        try
        {
            string? dir = Path.GetDirectoryName(cachePath);
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            if (!File.Exists(cachePath))
            {
                string tmp = cachePath + ".tmp";
                File.WriteAllBytes(tmp, wavBytes);
                File.Move(tmp, cachePath, overwrite: true);
            }
            if (Interlocked.Increment(ref _writesSinceTrim) % 24 == 0)
            {
                TrimCacheFolder(dir, MaxCacheBytes);
            }
        }
        catch { }
    }

    private static void TrimCacheFolder(string dir, long maxBytes)
    {
        try
        {
            var files = new DirectoryInfo(dir).GetFiles("*.wav")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToArray();
            long acc = 0;
            foreach (var f in files)
            {
                acc += f.Length;
                if (acc > maxBytes)
                {
                    try { f.Delete(); } catch { }
                }
            }
        }
        catch { }
    }
}
