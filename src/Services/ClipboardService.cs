using System.Runtime.InteropServices;
using System.Windows;

namespace Translator.Services;

/// <summary>
/// Provides resilient access to the Windows clipboard.
/// </summary>
public static class ClipboardService
{
    private const int MaxAttempts = 3;
    private const int RetryDelayMs = 50;

    /// <summary>
    /// Attempts to copy non-empty text to the clipboard, retrying briefly if another process holds the clipboard lock.
    /// </summary>
    /// <returns><c>true</c> if the text was copied successfully; otherwise, <c>false</c>.</returns>
    public static bool TrySetText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(RetryDelayMs);
            }
            catch (ExternalException)
            {
                Thread.Sleep(RetryDelayMs);
            }
        }

        return false;
    }
}
