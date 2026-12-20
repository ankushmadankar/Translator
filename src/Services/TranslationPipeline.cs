using Translator.Models;

namespace Translator.Services;

/// <summary>
/// Coordinates audio capture with local Whisper speech-to-English translation.
/// </summary>
public sealed class TranslationPipeline : IDisposable
{
    private const double MinClipSeconds = 0.5;
    private const double SilenceThreshold = 0.003;

    private readonly AppSettings _settings;
    private readonly AudioRecorder _recorder;
    private readonly WhisperTranslator _whisper;
    private readonly CancellationTokenSource _shutdown = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationPipeline"/> class.
    /// </summary>
    public TranslationPipeline(AppSettings settings)
    {
        _settings = settings;
        _recorder = new AudioRecorder(settings.PreRollSeconds);
        _whisper = new WhisperTranslator(settings);
        _recorder.CaptureFailed += (_, ex) => CaptureFailed?.Invoke(this, ex);
    }

    /// <summary>
    /// Raised when the underlying audio capture device fails unexpectedly.
    /// </summary>
    public event EventHandler<Exception>? CaptureFailed;

    /// <summary>
    /// Gets the active audio capture source.
    /// </summary>
    public AudioSource Source => _recorder.Source;

    /// <summary>
    /// Gets the display name of the active audio capture device(s).
    /// </summary>
    public string DeviceName => _recorder.DeviceName;

    /// <summary>
    /// Gets a summary string describing the active quality mode, model, and compute runtime.
    /// </summary>
    public string EngineName
    {
        get
        {
            var model = _whisper.CurrentModel?.ToString() ?? "loading";
            var runtime = WhisperTranslator.RuntimeName.Length == 0
                ? string.Empty
                : WhisperTranslator.IsGpu
                    ? " on GPU"
                    : " on CPU";
            return $"{_settings.Quality} ({model}{runtime})";
        }
    }

    /// <summary>
    /// Starts audio capture and loads the configured active Whisper model.
    /// </summary>
    public async Task InitializeAsync(IProgress<string> status)
    {
        _recorder.Start(_settings.AudioSource);
        await _whisper.LoadAsync(_settings.ActiveModel, status, _shutdown.Token);
    }

    /// <summary>
    /// Switches the active audio source and restores the previous source if opening the new one fails.
    /// </summary>
    public void SwitchSource(AudioSource source)
    {
        if (source == _recorder.Source)
        {
            return;
        }

        var previous = _recorder.Source;
        try
        {
            _recorder.Start(source);
            _settings.AudioSource = source;
            _settings.Save();
        }
        catch
        {
            try
            {
                _recorder.Start(previous);
            }
            catch
            {
                // Preserve the original switch error if restoring the previous device also fails.
            }

            throw;
        }
    }

    /// <summary>
    /// Reopens the current audio capture source.
    /// </summary>
    public void ReconnectAudio()
    {
        _recorder.Start(_recorder.Source);
    }

    /// <summary>
    /// Loads the model associated with the requested quality mode and persists the preference.
    /// </summary>
    public async Task SwitchQualityAsync(QualityMode quality, IProgress<string> status)
    {
        var model = quality == QualityMode.Fast ? _settings.FastModel : _settings.AccurateModel;
        await _whisper.LoadAsync(model, status, _shutdown.Token);
        _settings.Quality = quality;
        _settings.Save();
    }

    /// <summary>
    /// Starts capturing a push-to-talk audio clip.
    /// </summary>
    public void BeginClip()
    {
        _recorder.BeginClip();
    }

    /// <summary>
    /// Enables or disables continuous live audio buffering.
    /// </summary>
    public void SetLive(bool on)
    {
        _recorder.SetLive(on);
    }

    /// <summary>
    /// Retrieves and clears the latest aligned chunk of buffered live audio.
    /// </summary>
    public float[] TakeLiveAudio()
    {
        return _recorder.TakeLive();
    }

    /// <summary>
    /// Ends the current push-to-talk clip and translates it to English.
    /// </summary>
    public Task<ClipOutcome> FinishClipAsync(IProgress<string> progress)
    {
        return ProcessAsync(_recorder.EndClip(), _recorder.Source, isLive: false, progress);
    }

    /// <summary>
    /// Translates a speech segment captured during live translation mode.
    /// </summary>
    public Task<ClipOutcome> ProcessLiveAsync(float[] samples, IProgress<string> progress)
    {
        return ProcessAsync(samples, _recorder.Source, isLive: true, progress);
    }

    private async Task<ClipOutcome> ProcessAsync(
        float[] samples,
        AudioSource source,
        bool isLive,
        IProgress<string> progress)
    {
        var processingStarted = DateTime.Now;
        var seconds = samples.Length / (double)AudioConverter.SampleRate;
        if (seconds < MinClipSeconds)
        {
            return new ClipOutcome("Clip too short. Hold F8 while the person speaks.", null);
        }

        if (AudioConverter.Rms(samples) < SilenceThreshold)
        {
            return new ClipOutcome($"Only silence in the clip ({seconds:0.0} s). Check the selected audio input.", null);
        }

        progress.Report($"Translating {seconds:0.0} s of speech locally...");
        var (english, language) = await _whisper.TranslateAsync(samples, _shutdown.Token);
        if (string.IsNullOrWhiteSpace(english))
        {
            return new ClipOutcome("No speech found.", null);
        }

        var result = new TranslationResult(processingStarted, source, english, language, isLive);
        var elapsed = (DateTime.Now - processingStarted).TotalSeconds;
        return new ClipOutcome($"Done in {elapsed:0.0} s ({EngineName}).", result);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _shutdown.Cancel();
        _recorder.Dispose();
        _whisper.Dispose();
        _shutdown.Dispose();
    }
}
