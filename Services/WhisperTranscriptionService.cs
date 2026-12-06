using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using IPTalker.Models;
using Whisper.net;
using Whisper.net.Ggml;
using Whisper.net.LibraryLoader;

namespace IPTalker.Services;

/// <summary>
/// Offline local Speech-to-Text service powered by Whisper.net (16kHz Mono PCM -> text).
/// </summary>
public sealed class WhisperTranscriptionService : IDisposable
{
    public const string PresetBase = "Base";
    public const string PresetSmallQ5 = "SmallQ5";
    public const string PresetCustom = "Custom";

    private static readonly Regex HallucinationTagRegex = new(
        @"^(\[[^\]]*\]|\([^\)]*\)|\*[^\*]*\*|\s)+$",
        RegexOptions.Compiled);

    private sealed class TranscriptionJob
    {
        public byte[] PcmBytes { get; init; } = Array.Empty<byte>();
        public IReadOnlyList<PeerInfo> Targets { get; init; } = Array.Empty<PeerInfo>();
        public string TargetLabel { get; init; } = string.Empty;
    }

    private readonly Channel<TranscriptionJob> _queue;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _workerTask;
    private readonly object _configSync = new();

    private bool _enabled;
    private string _preset = PresetBase;
    private string _customModelPath = string.Empty;
    private string _language = "tr";

    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private string? _loadedModelPath;
    private string? _loadedLanguage;
    private readonly string _nativeRootDir;
    private readonly string _nativeDir;
    private bool _nativeInitialized;
    private bool _disposed;

    public string ModelsDirectory { get; }

    public event Action<string, IReadOnlyList<PeerInfo>, string>? TranscriptionCompleted;
    public event Action<string>? TranscriptionError;

    public WhisperTranscriptionService(string dataDirectory)
    {
        ModelsDirectory = Path.Combine(dataDirectory, "models");
        _nativeRootDir = Path.Combine(dataDirectory, "native");
        _nativeDir = Path.Combine(_nativeRootDir, "runtimes", "win-x64");
        Directory.CreateDirectory(ModelsDirectory);

        _queue = Channel.CreateBounded<TranscriptionJob>(new BoundedChannelOptions(8)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        _workerTask = Task.Run(() => WorkerLoopAsync(_cts.Token));
    }

    public void Configure(bool enabled, string preset, string customModelPath, string language)
    {
        lock (_configSync)
        {
            _enabled = enabled;
            _preset = string.IsNullOrWhiteSpace(preset) ? PresetBase : preset;
            _customModelPath = customModelPath?.Trim() ?? string.Empty;
            _language = string.IsNullOrWhiteSpace(language) ? "tr" : language.Trim();
        }
    }

    public string ResolveModelPath(string? preset = null, string? customPath = null)
    {
        string effectivePreset;
        string effectiveCustom;
        lock (_configSync)
        {
            effectivePreset = preset ?? _preset;
            effectiveCustom = customPath ?? _customModelPath;
        }

        return effectivePreset switch
        {
            PresetSmallQ5 => Path.Combine(ModelsDirectory, "ggml-small-q5_1.bin"),
            PresetCustom => effectiveCustom,
            _ => Path.Combine(ModelsDirectory, "ggml-base.bin")
        };
    }

    public bool IsModelAvailable(string? preset = null, string? customPath = null)
    {
        var path = ResolveModelPath(preset, customPath);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;

        try
        {
            return new FileInfo(path).Length > 1024 * 1024; // > 1 MB sanity check
        }
        catch
        {
            return false;
        }
    }

    public void Enqueue(byte[] pcmBytes, IReadOnlyList<PeerInfo> targets, string targetLabel)
    {
        bool enabled;
        lock (_configSync)
        {
            enabled = _enabled;
        }

        if (!enabled || _disposed || pcmBytes.Length < 16000 || targets.Count == 0)
            return;

        if (!IsModelAvailable())
            return;

        _queue.Writer.TryWrite(new TranscriptionJob
        {
            PcmBytes = pcmBytes,
            Targets = targets.ToList(),
            TargetLabel = targetLabel
        });
    }

    public async Task<string> DownloadModelAsync(
        string preset,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        if (preset == PresetCustom)
            throw new InvalidOperationException("Özel dosya seçeneği için yerel bir .bin dosyası seçin.");

        Directory.CreateDirectory(ModelsDirectory);
        var (ggmlType, quant, fileName) = preset == PresetSmallQ5
            ? (GgmlType.Small, QuantizationType.Q5_1, "ggml-small-q5_1.bin")
            : (GgmlType.Base, QuantizationType.NoQuantization, "ggml-base.bin");

        var destPath = Path.Combine(ModelsDirectory, fileName);
        var tempPath = destPath + ".part";

        statusProgress?.Report("İndirme başlatılıyor...");

        try
        {
            await using var remoteStream = await WhisperGgmlDownloader.Default
                .GetGgmlModelAsync(ggmlType, quant, ct)
                .ConfigureAwait(false);

            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long totalBytes = 0;
                long lastReportedBytes = 0;

                while (true)
                {
                    int read = await remoteStream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    await fileStream.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                    totalBytes += read;

                    if (totalBytes - lastReportedBytes >= 512 * 1024)
                    {
                        lastReportedBytes = totalBytes;
                        statusProgress?.Report($"İndiriliyor... {totalBytes / (1024.0 * 1024):F1} MB");
                    }
                }
            }

            File.Move(tempPath, destPath, overwrite: true);
            statusProgress?.Report($"Model hazır: {fileName}");
            return destPath;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await ProcessJobAsync(job, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    TranscriptionError?.Invoke($"Konuşma metne çevrilemedi: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ProcessJobAsync(TranscriptionJob job, CancellationToken ct)
    {
        string modelPath;
        string language;
        bool enabled;
        lock (_configSync)
        {
            enabled = _enabled;
            language = _language;
            modelPath = ResolveModelPath();
        }

        if (!enabled || string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
            return;

        EnsureProcessor(modelPath, language);
        if (_processor is null)
            return;

        var floatSamples = ConvertPcm16ToFloat(job.PcmBytes);
        var sb = new StringBuilder();

        await foreach (var segment in _processor.ProcessAsync(floatSamples, ct).ConfigureAwait(false))
        {
            var piece = segment.Text?.Trim();
            if (!string.IsNullOrEmpty(piece))
            {
                if (sb.Length > 0)
                    sb.Append(' ');
                sb.Append(piece);
            }
        }

        var resultText = CleanTranscript(sb.ToString());
        if (!string.IsNullOrWhiteSpace(resultText))
        {
            TranscriptionCompleted?.Invoke(resultText, job.Targets, job.TargetLabel);
        }
    }

    private void EnsureProcessor(string modelPath, string language)
    {
        EnsureNativeLibrariesLoaded();

        if (_processor is not null &&
            string.Equals(_loadedModelPath, modelPath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_loadedLanguage, language, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        DisposeProcessor();

        _factory = WhisperFactory.FromPath(modelPath);
        var builder = _factory.CreateBuilder();
        if (string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
            builder.WithLanguageDetection();
        else
            builder.WithLanguage(language);

        _processor = builder.Build();
        _loadedModelPath = modelPath;
        _loadedLanguage = language;
    }

    private void EnsureNativeLibrariesLoaded()
    {
        if (_nativeInitialized)
            return;

        string[] dllNames =
        {
            "ggml-base-whisper.dll",
            "ggml-cpu-whisper.dll",
            "ggml-whisper.dll",
            "whisper.dll"
        };

        string appNativeDir = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64");
        if (File.Exists(Path.Combine(appNativeDir, "whisper.dll")))
        {
            foreach (var dll in dllNames)
            {
                string dllPath = Path.Combine(appNativeDir, dll);
                if (File.Exists(dllPath))
                    NativeLibrary.TryLoad(dllPath, out _);
            }

            RuntimeOptions.LibraryPath = Path.Combine(AppContext.BaseDirectory, "Whisper.net.dll");
            _nativeInitialized = true;
            return;
        }

        Directory.CreateDirectory(_nativeDir);
        var asm = Assembly.GetExecutingAssembly();

        foreach (var dll in dllNames)
        {
            string targetPath = Path.Combine(_nativeDir, dll);
            using var resStream = asm.GetManifestResourceStream($"whisper-native/{dll}");
            if (resStream is not null)
            {
                bool needsWrite = !File.Exists(targetPath) || new FileInfo(targetPath).Length != resStream.Length;
                if (needsWrite)
                {
                    using var fs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.Read);
                    resStream.CopyTo(fs);
                }
            }

            if (File.Exists(targetPath))
            {
                NativeLibrary.TryLoad(targetPath, out _);
            }
        }

        if (File.Exists(Path.Combine(_nativeDir, "whisper.dll")))
        {
            RuntimeOptions.LibraryPath = Path.Combine(_nativeRootDir, "Whisper.net.dll");
        }

        _nativeInitialized = true;
    }

    private static float[] ConvertPcm16ToFloat(byte[] pcmBytes)
    {
        int sampleCount = pcmBytes.Length / 2;
        var samples = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            short s = (short)(pcmBytes[i * 2] | (pcmBytes[i * 2 + 1] << 8));
            samples[i] = s / 32768f;
        }
        return samples;
    }

    private static string CleanTranscript(string raw)
    {
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return string.Empty;

        if (HallucinationTagRegex.IsMatch(trimmed))
            return string.Empty;

        return trimmed;
    }

    private void DisposeProcessor()
    {
        try { _processor?.Dispose(); } catch { }
        try { _factory?.Dispose(); } catch { }
        _processor = null;
        _factory = null;
        _loadedModelPath = null;
        _loadedLanguage = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _queue.Writer.TryComplete();
        try { _cts.Cancel(); } catch { }
        try { _workerTask.Wait(1500); } catch { }
        DisposeProcessor();
        _cts.Dispose();
    }
}
