using System.Text.Json;
using System.Text.Json.Serialization;
using Translator.Services;
using Whisper.net.Ggml;
using Keys = System.Windows.Forms.Keys;

namespace Translator.Models;

/// <summary>
/// Specifies which Windows audio input source is captured for translation.
/// </summary>
public enum AudioSource
{
    Both,
    Speaker,
    Microphone,
}

/// <summary>
/// Specifies the Whisper model quality profile used for translation.
/// </summary>
public enum QualityMode
{
    Accurate,
    Fast,
}

/// <summary>
/// Persistent user preferences for local speech translation.
/// </summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Gets or sets the audio source to capture.
    /// </summary>
    public AudioSource AudioSource { get; set; } = AudioSource.Both;

    /// <summary>
    /// Gets or sets the active translation quality mode.
    /// </summary>
    public QualityMode Quality { get; set; } = QualityMode.Fast;

    /// <summary>
    /// Gets or sets the Whisper model used in <see cref="QualityMode.Accurate"/> mode.
    /// </summary>
    public GgmlType AccurateModel { get; set; } = GgmlType.Medium;

    /// <summary>
    /// Gets or sets the Whisper model used in <see cref="QualityMode.Fast"/> mode.
    /// </summary>
    public GgmlType FastModel { get; set; } = GgmlType.Small;

    /// <summary>
    /// Gets or sets the quantization level for downloaded Whisper models.
    /// </summary>
    public QuantizationType Quantization { get; set; } = QuantizationType.Q5_0;

    /// <summary>
    /// Gets or sets a value indicating whether GPU acceleration should be attempted when loading Whisper.
    /// </summary>
    public bool UseGpu { get; set; } = true;

    /// <summary>
    /// Gets or sets the zero-based GPU device index used when GPU acceleration is enabled.
    /// </summary>
    public int GpuDevice { get; set; }

    /// <summary>
    /// Gets or sets the number of CPU threads for Whisper inference, or 0 to use the runtime default.
    /// </summary>
    public int Threads { get; set; }

    /// <summary>
    /// Gets or sets the spoken language hint (or <c>"auto"</c> for automatic detection).
    /// </summary>
    public string SpokenLanguage { get; set; } = "auto";

    /// <summary>
    /// Gets or sets the global hold-to-translate key.
    /// </summary>
    public Keys HoldKey { get; set; } = Keys.F8;

    /// <summary>
    /// Gets or sets the global hotkey combination string that toggles continuous live translation.
    /// </summary>
    public string LiveToggleKey { get; set; } = "F10";

    /// <summary>
    /// Gets or sets the trailing silence duration (in milliseconds) that ends a live speech segment.
    /// </summary>
    public int LivePauseMs { get; set; } = 600;

    /// <summary>
    /// Gets or sets the maximum duration (in seconds) of a live segment before forcing a split.
    /// </summary>
    public int LiveMaxSeconds { get; set; } = 12;

    /// <summary>
    /// Gets or sets the rolling pre-roll audio duration (in seconds) prepended to hold-to-translate clips.
    /// </summary>
    public double PreRollSeconds { get; set; } = 1.0;

    /// <summary>
    /// Gets the Whisper model corresponding to the current <see cref="Quality"/> setting.
    /// </summary>
    [JsonIgnore]
    public GgmlType ActiveModel => Quality == QualityMode.Fast ? FastModel : AccurateModel;

    /// <summary>
    /// Gets the root local application data folder used by Translator.
    /// </summary>
    [JsonIgnore]
    public string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Translator");

    /// <summary>
    /// Gets the folder where Whisper and VAD model binaries are cached.
    /// </summary>
    [JsonIgnore]
    public string ModelFolder => Path.Combine(DataFolder, "models");

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Translator",
        "settings.json");

    /// <summary>
    /// Loads settings from disk, creating and saving a default configuration file if none exists.
    /// </summary>
    public static AppSettings Load()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        if (!File.Exists(SettingsPath))
        {
            var defaults = new AppSettings();
            defaults.Save();
            return defaults;
        }

        var json = File.ReadAllText(SettingsPath);
        return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
    }

    /// <summary>
    /// Persists the current settings to disk, logging I/O or permission failures without crashing the app.
    /// </summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(SettingsPath, json);
        }
        catch (IOException ex)
        {
            Log.Write("Could not save settings: " + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Write("Could not save settings: " + ex.Message);
        }
    }
}
