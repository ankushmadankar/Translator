using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Translator.Models;

#pragma warning disable CS0618 // WASAPI capture remains supported and has the simplest loopback setup.

namespace Translator.Services;

/// <summary>
/// Captures audio from the default speaker loopback, microphone, or both, keeping all audio in memory only.
/// </summary>
public sealed class AudioRecorder : IDisposable
{
    private readonly double _preRollSeconds;
    private readonly List<CaptureChannel> _channels = new();
    private readonly object _liveGate = new();
    private readonly List<List<float>> _liveBuffers = new();
    private bool _live;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioRecorder"/> class.
    /// </summary>
    /// <param name="preRollSeconds">Seconds of rolling pre-roll audio to include when starting a clip.</param>
    public AudioRecorder(double preRollSeconds)
    {
        _preRollSeconds = Math.Max(0, preRollSeconds);
    }

    /// <summary>
    /// Gets the currently active audio source selection.
    /// </summary>
    public AudioSource Source { get; private set; }

    /// <summary>
    /// Gets a display name describing the active capture device(s).
    /// </summary>
    public string DeviceName => string.Join(" + ", _channels.Select(channel => channel.DeviceName));

    /// <summary>
    /// Raised when an active capture device stops unexpectedly with an error.
    /// </summary>
    public event EventHandler<Exception>? CaptureFailed;

    /// <summary>
    /// Starts capturing from the specified audio source, replacing any previously active channels.
    /// </summary>
    public void Start(AudioSource source)
    {
        Stop();

        var kinds = source switch
        {
            AudioSource.Speaker => new[] { AudioSource.Speaker },
            AudioSource.Microphone => new[] { AudioSource.Microphone },
            _ => new[] { AudioSource.Speaker, AudioSource.Microphone },
        };

        Exception? lastError = null;
        foreach (var kind in kinds)
        {
            try
            {
                var channel = new CaptureChannel(kind, _preRollSeconds);
                channel.Failed += (_, error) => CaptureFailed?.Invoke(this, error);
                channel.Start();
                _channels.Add(channel);
            }
            catch (Exception ex)
            {
                lastError = ex;
                Log.Write($"Could not start {kind} capture: {ex.Message}");
            }
        }

        if (_channels.Count == 0)
        {
            throw lastError ?? new InvalidOperationException("No audio input is available.");
        }

        Source = source;

        lock (_liveGate)
        {
            _liveBuffers.Clear();
            foreach (var channel in _channels)
            {
                _liveBuffers.Add(new List<float>());
                channel.SetLive(_live);
            }
        }
    }

    /// <summary>
    /// Begins recording a clip on all active channels, seeded with the pre-roll buffer.
    /// </summary>
    public void BeginClip()
    {
        foreach (var channel in _channels)
        {
            channel.BeginClip();
        }
    }

    /// <summary>
    /// Stops recording the current clip and returns the resampled, mixed 16 kHz mono audio.
    /// </summary>
    public float[] EndClip()
    {
        var clips = _channels.Select(channel => channel.EndClip()).ToList();
        var converted = clips
            .Select((samples, index) => AudioConverter.Resample(samples, _channels[index].SampleRate))
            .ToList();

        return converted.Count == 1 ? converted[0] : AudioConverter.Mix(converted);
    }

    /// <summary>
    /// Enables or disables live audio buffering on all active channels.
    /// </summary>
    public void SetLive(bool on)
    {
        lock (_liveGate)
        {
            _live = on;
            foreach (var buffer in _liveBuffers)
            {
                buffer.Clear();
            }

            foreach (var channel in _channels)
            {
                channel.SetLive(on);
            }
        }
    }

    /// <summary>
    /// Drains and mixes the aligned portion of buffered live audio available across all channels.
    /// </summary>
    public float[] TakeLive()
    {
        lock (_liveGate)
        {
            if (!_live || _channels.Count == 0)
            {
                return Array.Empty<float>();
            }

            for (var i = 0; i < _channels.Count; i++)
            {
                _liveBuffers[i].AddRange(_channels[i].TakeLive());
            }

            // Emit only the sample count available in every channel so speaker and mic stay time-aligned.
            var commonCount = _liveBuffers.Min(buffer => buffer.Count);
            if (commonCount == 0)
            {
                return Array.Empty<float>();
            }

            var clips = new List<float[]>();
            foreach (var buffer in _liveBuffers)
            {
                clips.Add(buffer.GetRange(0, commonCount).ToArray());
                buffer.RemoveRange(0, commonCount);
            }

            return AudioConverter.Mix(clips);
        }
    }

    private void Stop()
    {
        foreach (var channel in _channels)
        {
            channel.Dispose();
        }

        _channels.Clear();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
    }

    private sealed class CaptureChannel : IDisposable
    {
        // WASAPI loopback does not emit buffers during silence; gaps longer than this are padded with zeros.
        private const double GapLimitSeconds = 0.2;
        private readonly object _gate = new();
        private readonly AudioSource _kind;
        private readonly double _preRollSeconds;
        private readonly List<float> _preRoll = new();
        private readonly List<float> _clip = new();
        private readonly List<float> _live = new();
        private WasapiCapture? _capture;
        private bool _recording;
        private bool _liveOn;
        private long _startedAt;
        private long _accounted;

        public CaptureChannel(AudioSource kind, double preRollSeconds)
        {
            _kind = kind;
            _preRollSeconds = preRollSeconds;
        }

        public int SampleRate { get; private set; }

        public string DeviceName { get; private set; } = string.Empty;

        public event EventHandler<Exception>? Failed;

        public void Start()
        {
            MMDevice device;
            if (_kind == AudioSource.Microphone)
            {
                device = WasapiCapture.GetDefaultCaptureDevice();
                _capture = new WasapiCapture(device);
            }
            else
            {
                device = WasapiLoopbackCapture.GetDefaultLoopbackCaptureDevice();
                _capture = new WasapiLoopbackCapture(device);
            }

            DeviceName = device.FriendlyName;
            SampleRate = _capture.WaveFormat.SampleRate;
            _startedAt = Stopwatch.GetTimestamp();
            _accounted = 0;
            _capture.DataAvailable += OnData;
            _capture.RecordingStopped += OnStopped;
            _capture.StartRecording();
        }

        public void BeginClip()
        {
            lock (_gate)
            {
                PadUntil(Stopwatch.GetTimestamp());
                _clip.Clear();
                _clip.AddRange(_preRoll);
                _recording = true;
            }
        }

        public float[] EndClip()
        {
            lock (_gate)
            {
                PadUntil(Stopwatch.GetTimestamp());
                _recording = false;
                var audio = _clip.ToArray();
                _clip.Clear();
                return audio;
            }
        }

        public void SetLive(bool enabled)
        {
            lock (_gate)
            {
                PadUntil(Stopwatch.GetTimestamp());
                _live.Clear();
                _liveOn = enabled;
            }
        }

        public float[] TakeLive()
        {
            lock (_gate)
            {
                PadUntil(Stopwatch.GetTimestamp());
                var result = _live.ToArray();
                _live.Clear();
                return AudioConverter.Resample(result, SampleRate);
            }
        }

        private void OnData(object? sender, WaveInEventArgs args)
        {
            if (sender is not WasapiCapture capture || args.BytesRecorded == 0)
            {
                return;
            }

            var samples = AudioConverter.ToMono(args.Buffer, args.BytesRecorded, capture.WaveFormat);
            var now = Stopwatch.GetTimestamp();

            lock (_gate)
            {
                if (!ReferenceEquals(capture, _capture))
                {
                    return;
                }

                var blockStart = now - (long)(samples.Length / (double)SampleRate * Stopwatch.Frequency);
                PadUntil(blockStart);
                Append(samples);
                _accounted += samples.Length;
            }
        }

        private void PadUntil(long ticks)
        {
            var expected = (long)((ticks - _startedAt) / (double)Stopwatch.Frequency * SampleRate);
            var gap = expected - _accounted;
            var threshold = (long)(GapLimitSeconds * SampleRate);

            if (gap < -threshold)
            {
                // Device clock ran slightly ahead of Stopwatch; resync to avoid negative gaps.
                _accounted = expected;
                return;
            }

            if (gap <= threshold)
            {
                return;
            }

            _accounted += gap;

            // When idle, only pad up to the pre-roll window to avoid allocating large silent buffers.
            var fill = !_recording && !_liveOn
                ? Math.Min(gap, (long)(_preRollSeconds * SampleRate))
                : gap;

            Append(new float[(int)fill]);
        }

        private void Append(float[] samples)
        {
            if (_recording)
            {
                _clip.AddRange(samples);
            }

            if (_liveOn)
            {
                _live.AddRange(samples);
                var max = SampleRate * 60;
                if (_live.Count > max)
                {
                    _live.RemoveRange(0, _live.Count - max);
                }
            }

            _preRoll.AddRange(samples);
            var maxPreRoll = (int)(_preRollSeconds * SampleRate);
            if (_preRoll.Count > maxPreRoll)
            {
                _preRoll.RemoveRange(0, _preRoll.Count - maxPreRoll);
            }
        }

        private void OnStopped(object? sender, StoppedEventArgs args)
        {
            if (args.Exception is not null && ReferenceEquals(sender, _capture))
            {
                Failed?.Invoke(this, args.Exception);
            }
        }

        public void Dispose()
        {
            var capture = _capture;
            _capture = null;
            if (capture is null)
            {
                return;
            }

            capture.DataAvailable -= OnData;
            capture.RecordingStopped -= OnStopped;

            if (capture.CaptureState == CaptureState.Capturing)
            {
                capture.StopRecording();
            }

            capture.Dispose();
        }
    }
}
