using NAudio.Wave;

namespace Translator.Services;

/// <summary>
/// Converts captured Windows audio to mono float samples at Whisper's required 16 kHz sample rate.
/// </summary>
public static class AudioConverter
{
    /// <summary>
    /// Target sample rate (Hz) expected by Whisper models.
    /// </summary>
    public const int SampleRate = 16000;

    // IEEE float GUID used in WAVEFORMATEXTENSIBLE headers.
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>
    /// Converts raw interleaved PCM or IEEE float audio bytes to a normalized mono float array.
    /// </summary>
    public static float[] ToMono(byte[] data, int bytesRecorded, WaveFormat format)
    {
        var channels = format.Channels;
        var bytesPerSample = format.BitsPerSample / 8;
        var count = bytesRecorded / (bytesPerSample * channels);
        var result = new float[count];
        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                      (format is WaveFormatExtensible ext && ext.SubFormat == FloatSubFormat);

        for (var frame = 0; frame < count; frame++)
        {
            double sum = 0;
            for (var channel = 0; channel < channels; channel++)
            {
                var offset = (frame * channels + channel) * bytesPerSample;
                sum += ReadSample(data, offset, bytesPerSample, isFloat);
            }

            result[frame] = (float)(sum / channels);
        }

        return result;
    }

    private static float ReadSample(byte[] data, int offset, int size, bool isFloat)
    {
        if (isFloat && size == 4)
        {
            return BitConverter.ToSingle(data, offset);
        }

        return size switch
        {
            2 => BitConverter.ToInt16(data, offset) / 32768f,
            // Shift the 24-bit sample into the upper bytes first so >> 8 performs sign extension.
            3 => ((data[offset] << 8 | data[offset + 1] << 16 | data[offset + 2] << 24) >> 8) / 8388608f,
            4 => BitConverter.ToInt32(data, offset) / 2147483648f,
            _ => throw new NotSupportedException($"Unsupported audio sample size: {size * 8} bits."),
        };
    }

    /// <summary>
    /// Resamples mono audio from <paramref name="sourceRate"/> to <see cref="SampleRate"/>.
    /// </summary>
    public static float[] Resample(float[] input, int sourceRate)
    {
        if (sourceRate == SampleRate)
        {
            return input;
        }

        if (input.Length == 0)
        {
            return [];
        }

        var ratio = sourceRate / (double)SampleRate;
        var output = new float[(int)(input.Length / ratio)];

        for (var i = 0; i < output.Length; i++)
        {
            var start = i * ratio;
            if (ratio <= 1)
            {
                // Upsampling: linear interpolation between adjacent samples.
                var index = (int)start;
                var next = Math.Min(index + 1, input.Length - 1);
                var fraction = (float)(start - index);
                output[i] = input[index] * (1 - fraction) + input[next] * fraction;
            }
            else
            {
                // Downsampling: average all source samples that fall into the target window.
                var first = (int)start;
                var end = Math.Min((int)Math.Ceiling(start + ratio), input.Length);
                double sum = 0;
                for (var j = first; j < end; j++)
                {
                    sum += input[j];
                }

                output[i] = end > first ? (float)(sum / (end - first)) : 0;
            }
        }

        return output;
    }

    /// <summary>
    /// Sums multiple mono audio tracks into one buffer and scales down only if the peak exceeds 1.0.
    /// </summary>
    public static float[] Mix(IReadOnlyList<float[]> sources)
    {
        var count = sources.Count == 0 ? 0 : sources.Max(source => source.Length);
        var mixed = new float[count];

        foreach (var source in sources)
        {
            for (var i = 0; i < source.Length; i++)
            {
                mixed[i] += source[i];
            }
        }

        var peak = 0f;
        foreach (var sample in mixed)
        {
            peak = Math.Max(peak, Math.Abs(sample));
        }

        if (peak > 1)
        {
            for (var i = 0; i < mixed.Length; i++)
            {
                mixed[i] /= peak;
            }
        }

        return mixed;
    }

    /// <summary>
    /// Computes the root-mean-square (RMS) amplitude of the provided audio samples.
    /// </summary>
    public static double Rms(float[] samples)
    {
        if (samples.Length == 0)
        {
            return 0;
        }

        double sum = 0;
        foreach (var sample in samples)
        {
            sum += sample * sample;
        }

        return Math.Sqrt(sum / samples.Length);
    }
}
