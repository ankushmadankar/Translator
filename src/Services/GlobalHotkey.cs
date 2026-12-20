using System.Runtime.InteropServices;
using System.Windows.Interop;
using Keys = System.Windows.Forms.Keys;
using KeysConverter = System.Windows.Forms.KeysConverter;

namespace Translator.Services;

/// <summary>
/// Registers a system-wide hotkey used to toggle continuous live translation.
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    private const int HotkeyId = 1;
    private const int WmHotkey = 0x0312;
    private const uint NoRepeat = 0x4000;
    private const uint Alt = 0x1;
    private const uint Control = 0x2;
    private const uint Shift = 0x4;
    private const uint Windows = 0x8;

    private readonly HwndSource _window;
    private bool _registered;

    /// <summary>
    /// Raised when the registered system-wide hotkey is pressed.
    /// </summary>
    public event EventHandler? Pressed;

    /// <summary>
    /// Creates a hidden message-only window and registers the configured live-toggle hotkey.
    /// </summary>
    /// <param name="keyText">Key combination text (for example <c>"F10"</c> or <c>"Ctrl+Shift+L"</c>).</param>
    /// <param name="holdKey">The hold-to-translate key, rejected if it conflicts with the toggle hotkey.</param>
    public GlobalHotkey(string keyText, Keys holdKey)
    {
        // HWND_MESSAGE (-3) creates a lightweight message-only window for receiving WM_HOTKEY.
        _window = new HwndSource(new HwndSourceParameters("Translator.LiveHotkey")
        {
            ParentWindow = new IntPtr(-3),
            Width = 0,
            Height = 0,
        });
        _window.AddHook(WindowProc);

        if (string.IsNullOrWhiteSpace(keyText))
        {
            return;
        }

        try
        {
            var combo = (Keys)(new KeysConverter().ConvertFromInvariantString(keyText) ?? Keys.None);
            var key = combo & Keys.KeyCode;
            if (key == Keys.None || key == holdKey)
            {
                Log.Write($"Live hotkey '{keyText}' is invalid or conflicts with the hold key.");
                return;
            }

            var modifiers = NoRepeat;
            if (combo.HasFlag(Keys.Control))
            {
                modifiers |= Control;
            }

            if (combo.HasFlag(Keys.Shift))
            {
                modifiers |= Shift;
            }

            if (combo.HasFlag(Keys.Alt))
            {
                modifiers |= Alt;
            }

            if (combo.HasFlag(Keys.LWin) || combo.HasFlag(Keys.RWin))
            {
                modifiers |= Windows;
            }

            _registered = RegisterHotKey(_window.Handle, HotkeyId, modifiers, (uint)key);
            if (!_registered)
            {
                Log.Write($"Live hotkey '{keyText}' could not be registered (possibly already in use).");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or NotSupportedException)
        {
            Log.Write($"Live hotkey '{keyText}' is invalid: {ex.Message}");
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }

        return IntPtr.Zero;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_registered)
        {
            UnregisterHotKey(_window.Handle, HotkeyId);
        }

        _window.RemoveHook(WindowProc);
        _window.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
