namespace Translator.Models;

/// <summary>
/// Represents a single completed translation produced from captured speech.
/// </summary>
/// <param name="Time">Local timestamp when translation started.</param>
/// <param name="Source">Audio source that captured the speech.</param>
/// <param name="English">Translated English text.</param>
/// <param name="Language">Detected or configured source language code.</param>
/// <param name="IsLive">Whether the result came from continuous live translation.</param>
public sealed record TranslationResult(
    DateTime Time,
    AudioSource Source,
    string English,
    string Language,
    bool IsLive = false)
{
    /// <summary>
    /// Formats the translation result with timestamp, source label, optional language code, and English text.
    /// </summary>
    public override string ToString()
    {
        var source = Source switch
        {
            AudioSource.Speaker => "Speaker",
            AudioSource.Microphone => "Mic",
            _ => "Both",
        };

        var language = string.IsNullOrWhiteSpace(Language) || Language == "auto"
            ? string.Empty
            : $" · {Language}";

        var label = IsLive ? "Live" : source;
        return $"[{Time:HH:mm:ss} {label}{language}] {English}";
    }
}

/// <summary>
/// Pairs a user-facing status message with an optional translation result.
/// </summary>
/// <param name="Status">Status description for the completed clip or segment.</param>
/// <param name="Result">The translation result, or <c>null</c> if no speech was translated.</param>
public sealed record ClipOutcome(string Status, TranslationResult? Result);
