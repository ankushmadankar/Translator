namespace Translator.Services;

/// <summary>
/// Writes lightweight diagnostic messages to a temporary log file in a thread-safe manner.
/// </summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static readonly string FilePath = Path.Combine(Path.GetTempPath(), "Translator.log");

    /// <summary>
    /// Appends a timestamped log line, ignoring file access failures so logging never interrupts translation.
    /// </summary>
    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                var line = $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}";
                File.AppendAllText(FilePath, line);
            }
            catch (IOException)
            {
                // Ignore transient file contention or disk errors during diagnostic logging.
            }
            catch (UnauthorizedAccessException)
            {
                // Ignore permission errors when writing to the temp log file.
            }
        }
    }
}
