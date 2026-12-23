using System.Threading.Channels;
using Translator.Models;
using Whisper.net;
using Whisper.net.Ggml;

namespace Translator.Services;

/// <summary>
/// Segments continuous live audio at speech pauses using Silero VAD and feeds each segment to the translation pipeline.
/// </summary>
public sealed class LiveTranscriber : IDisposable
{
    private const int Rate = AudioConverter.SampleRate;
    private readonly AppSettings _settings;
    private readonly TranslationPipeline _pipeline;
    private WhisperVadFactory? _vadFactory;
    private WhisperVadProcessor? _vad;
    private CancellationTokenSource? _stop;
    private Channel<float[]>? _segments;
    private Task? _listenTask;
    private Task? _translateTask;

    /// <summary>
    /// Initializes a new instance of the <see cref="LiveTranscriber"/> class.
    /// </summary>
    public LiveTranscriber(AppSettings settings, TranslationPipeline pipeline)
    {
        _settings = settings;
        _pipeline = pipeline;
    }

    /// <summary>
    /// Gets a value indicating whether live transcription is currently active.
    /// </summary>
    public bool IsRunning => _stop is not null;

    /// <summary>
    /// Ensures the VAD model is available, enables live audio capture, and starts background segmentation and translation loops.
    /// </summary>
    public async Task StartAsync(IProgress<string> status, IProgress<ClipOutcome> result)
    {
        if (IsRunning)
        {
            return;
        }

        if (_vad is null)
        {
            var path = Path.Combine(_settings.ModelFolder, "ggml-silero-vad.bin");
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(_settings.ModelFolder);
                status.Report("Downloading the small live speech-detection model...");
                var temp = path + ".download";
                await using (var remote = await WhisperGgmlDownloader.Default.GetGgmlSileroVadModelAsync(SileroVadType.V6_2_0, CancellationToken.None))
                await using (var local = File.Create(temp))
                {
                    await remote.CopyToAsync(local);
                }

                File.Move(temp, path, overwrite: true);
            }

            // Run the lightweight Silero VAD model on CPU so it does not compete with Whisper GPU resources.
            _vadFactory = WhisperVadFactory.FromPath(path, new WhisperFactoryOptions { UseGpu = false });
            _vad = _vadFactory.CreateBuilder()
                .WithMinSpeechDuration(TimeSpan.FromMilliseconds(250))
                .WithMinSilenceDuration(TimeSpan.FromMilliseconds(300))
                .Build();
        }

        _stop = new CancellationTokenSource();
        _segments = Channel.CreateUnbounded<float[]>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
        });

        _pipeline.SetLive(true);
        _listenTask = Task.Run(() => ListenAsync(_stop.Token));
        _translateTask = Task.Run(() => TranslateSegmentsAsync(status, result));
        Log.Write("Live translation started");
    }

    /// <summary>
    /// Stops live capture, flushes the final buffered speech segment, and waits for pending translation work to finish.
    /// </summary>
    public async Task StopAsync()
    {
        if (_stop is null)
        {
            return;
        }

        _stop.Cancel();
        try
        {
            if (_listenTask is not null)
            {
                await _listenTask;
            }

            if (_translateTask is not null)
            {
                await _translateTask;
            }
        }
        finally
        {
            _pipeline.SetLive(false);
            _stop.Dispose();
            _stop = null;
            _listenTask = null;
            _translateTask = null;
            Log.Write("Live translation stopped");
        }
    }

    private async Task ListenAsync(CancellationToken token)
    {
        var buffer = new List<float>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(300, token);
                buffer.AddRange(_pipeline.TakeLiveAudio());
                CutAtPause(buffer, final: false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when live mode is stopped.
        }
        catch (Exception ex)
        {
            Log.Write("Live audio capture failed: " + ex.Message);
        }
        finally
        {
            try
            {
                buffer.AddRange(_pipeline.TakeLiveAudio());
                CutAtPause(buffer, final: true);
            }
            catch (Exception ex)
            {
                Log.Write("Final live segment failed: " + ex.Message);
            }

            _segments?.Writer.TryComplete();
        }
    }

    private void CutAtPause(List<float> buffer, bool final)
    {
        if (_vad is null || buffer.Count < Rate / 2)
        {
            return;
        }

        var detections = _vad.DetectSpeech(buffer.ToArray());
        var endSeconds = buffer.Count / (double)Rate;
        if (detections.Count == 0)
        {
            // VAD can miss low-volume or noisy speech. Do not discard the audio: that makes
            // live mode appear idle even though the capture device is receiving samples.
            // Fall back to bounded, RMS-checked chunks; the final partial chunk is flushed
            // when live mode is stopped.
            var maxSeconds = Math.Max(3, _settings.LiveMaxSeconds);
            if (final || endSeconds >= maxSeconds)
            {
                var samples = buffer.ToArray();
                var rms = AudioConverter.Rms(samples);
                if (samples.Length >= Rate / 2 && rms >= 0.003)
                {
                    _segments?.Writer.TryWrite(samples);
                    Log.Write($"Live VAD fallback queued {endSeconds:0.0}s of audio (RMS {rms:0.0000})");
                }

                buffer.Clear();
            }

            return;
        }

        const double pad = 0.2;
        var start = Math.Max(0, detections[0].Start.TotalSeconds - pad);
        var speechEnd = detections[^1].End.TotalSeconds;
        double? cut = null;

        if (final || endSeconds - speechEnd >= _settings.LivePauseMs / 1000.0)
        {
            cut = Math.Min(endSeconds, speechEnd + pad);
        }
        else if (endSeconds - start >= Math.Max(3, _settings.LiveMaxSeconds))
        {
            // Force a split at the previous pause boundary when continuous speech exceeds the maximum segment length.
            cut = detections.Count > 1
                ? detections[^2].End.TotalSeconds + 0.1
                : endSeconds;
        }

        if (cut is null)
        {
            return;
        }

        var from = (int)(start * Rate);
        var to = Math.Min(buffer.Count, (int)(cut.Value * Rate));
        if (to - from >= Rate * 0.4)
        {
            _segments?.Writer.TryWrite(buffer.GetRange(from, to - from).ToArray());
        }

        buffer.RemoveRange(0, to);
    }

    private async Task TranslateSegmentsAsync(IProgress<string> status, IProgress<ClipOutcome> result)
    {
        var reader = _segments!.Reader;
        while (await reader.WaitToReadAsync())
        {
            // Drain all queued segments together so translation catches up with fewer Whisper invocations.
            var pieces = new List<float[]>();
            while (reader.TryRead(out var piece))
            {
                pieces.Add(piece);
            }

            var audio = Join(pieces);
            try
            {
                status.Report($"Live: translating {audio.Length / (double)Rate:0.0} s...");
                result.Report(await _pipeline.ProcessLiveAsync(audio, status));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                status.Report("Live translation failed: " + ex.Message);
            }
        }
    }

    private static float[] Join(List<float[]> pieces)
    {
        if (pieces.Count == 1)
        {
            return pieces[0];
        }

        var joined = new List<float>();
        var pause = new float[Rate / 4];
        for (var i = 0; i < pieces.Count; i++)
        {
            if (i > 0)
            {
                joined.AddRange(pause);
            }

            joined.AddRange(pieces[i]);
        }

        return joined.ToArray();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop?.Cancel();
        _vad?.Dispose();
        _vadFactory?.Dispose();
    }
}
