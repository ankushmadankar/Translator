using System.Text;
using Translator.Models;
using Whisper.net;
using Whisper.net.Ggml;
using Whisper.net.LibraryLoader;

namespace Translator.Services;

/// <summary>
/// Loads, caches, and executes local Whisper models to translate speech directly into English.
/// </summary>
public sealed class WhisperTranslator : IDisposable
{
    private readonly AppSettings _settings;
    // Whisper processors are serialized because a single GPU context should not run concurrent inferences.
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly Dictionary<GgmlType, WhisperFactory> _loaded = new();
    private WhisperFactory? _active;

    /// <summary>
    /// Initializes a new instance of the <see cref="WhisperTranslator"/> class.
    /// </summary>
    public WhisperTranslator(AppSettings settings)
    {
        _settings = settings;
        if (!settings.UseGpu)
        {
            RuntimeOptions.RuntimeLibraryOrder = new List<RuntimeLibrary>
            {
                RuntimeLibrary.Cpu,
                RuntimeLibrary.CpuNoAvx,
            };
        }
    }

    /// <summary>
    /// Gets the name of the native Whisper runtime library currently loaded.
    /// </summary>
    public static string RuntimeName => RuntimeOptions.LoadedLibrary?.ToString() ?? string.Empty;

    /// <summary>
    /// Gets a value indicating whether the loaded Whisper runtime is using GPU acceleration.
    /// </summary>
    public static bool IsGpu => RuntimeName is not ("" or "Cpu" or "CpuNoAvx");

    /// <summary>
    /// Gets the currently active Whisper model type, or <c>null</c> before any model is loaded.
    /// </summary>
    public GgmlType? CurrentModel { get; private set; }

    /// <summary>
    /// Downloads (if necessary), loads, caches, and activates the requested Whisper model.
    /// </summary>
    public async Task LoadAsync(GgmlType model, IProgress<string> status, CancellationToken token)
    {
        if (model == GgmlType.LargeV3Turbo)
        {
            // LargeV3Turbo is trained for transcription only and does not reliably perform direct translation.
            throw new InvalidOperationException("LargeV3Turbo does not support Whisper translation. Choose Medium or LargeV3.");
        }

        if (_loaded.TryGetValue(model, out var cached))
        {
            _active = cached;
            CurrentModel = model;
            return;
        }

        var path = Path.Combine(_settings.ModelFolder, $"ggml-{model}-{_settings.Quantization}.bin".ToLowerInvariant());
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(_settings.ModelFolder);
            status.Report($"Downloading {model} Whisper model (first use)...");
            var temp = path + ".download";
            await using (var remote = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(model, _settings.Quantization, token))
            await using (var local = File.Create(temp))
            {
                await remote.CopyToAsync(local, token);
            }

            File.Move(temp, path, overwrite: true);
        }

        status.Report($"Loading {model} model...");
        var factory = await Task.Run(
            () => WhisperFactory.FromPath(
                path,
                new WhisperFactoryOptions
                {
                    UseGpu = _settings.UseGpu,
                    GpuDevice = _settings.GpuDevice,
                }),
            token);

        if (IsGpu)
        {
            // Run a 1-second silent pass to pay Vulkan/shader compilation cost during load instead of on the first clip.
            status.Report($"Preparing GPU for {model}...");
            await using var warmup = factory.CreateBuilder()
                .WithLanguage(_settings.SpokenLanguage)
                .WithTranslate()
                .WithSingleSegment()
                .WithMaxTokensPerSegment(4)
                .WithTemperatureInc(0)
                .Build();

            await foreach (var _ in warmup.ProcessAsync(new float[AudioConverter.SampleRate], token))
            {
                // Intentionally discard warmup output.
            }
        }

        _loaded.Add(model, factory);
        _active = factory;
        CurrentModel = model;
        Log.Write($"Loaded {model} ({RuntimeName})");
    }

    /// <summary>
    /// Translates 16 kHz mono float samples into English text and returns the detected language.
    /// </summary>
    public async Task<(string Text, string Language)> TranslateAsync(float[] samples, CancellationToken token)
    {
        await _runGate.WaitAsync(token);
        try
        {
            var factory = _active ?? throw new InvalidOperationException("The translation model is not ready.");
            var builder = factory.CreateBuilder()
                .WithLanguage(_settings.SpokenLanguage)
                .WithTranslate();

            if (_settings.Threads > 0)
            {
                builder = builder.WithThreads(_settings.Threads);
            }

            await using var processor = builder.Build();
            var text = new StringBuilder();
            var language = _settings.SpokenLanguage;

            await foreach (var segment in processor.ProcessAsync(samples, token))
            {
                text.Append(segment.Text);
                if (!string.IsNullOrWhiteSpace(segment.Language))
                {
                    language = segment.Language;
                }
            }

            return (text.ToString().Trim(), language);
        }
        finally
        {
            _runGate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var factory in _loaded.Values)
        {
            factory.Dispose();
        }

        _loaded.Clear();
        _runGate.Dispose();
    }
}
