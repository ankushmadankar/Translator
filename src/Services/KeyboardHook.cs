using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Keys = System.Windows.Forms.Keys;

namespace Translator.Services;

/// <summary>
/// Installs a low-level keyboard hook that reports hold-key press and release events even when another app is active.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    // WH_KEYBOARD_LL hook identifier.
    private const int HookId = 13;
    private const int KeyDown = 0x0100;
    private const int KeyUp = 0x0101;
    private const int SystemKeyDown = 0x0104;
    private const int SystemKeyUp = 0x0105;

    private readonly Keys _key;
    // Keep a managed reference to the delegate so the GC does not collect it while the hook is active.
    private readonly HookProc _callback;
    private IntPtr _handle;
    private bool _pressed;

    /// <summary>
    /// Raised when the monitored key transitions from released to pressed.
    /// </summary>
    public event EventHandler? Pressed;

    /// <summary>
    /// Raised when the monitored key transitions from pressed to released.
    /// </summary>
    public event EventHandler? Released;

    /// <summary>
    /// Installs the global low-level hook for the specified key.
    /// </summary>
    public KeyboardHook(Keys key)
    {
        _key = key;
        _callback = OnKey;

        using var process = Process.GetCurrentProcess();
        using var module = process.MainModule;
        _handle = SetWindowsHookEx(HookId, _callback, GetModuleHandle(module?.ModuleName), 0);
        if (_handle == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not register the hold-to-translate key.");
        }
    }

    private IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && (Keys)Marshal.ReadInt32(data) == _key)
        {
            var kind = (int)message;
            if ((kind == KeyDown || kind == SystemKeyDown) && !_pressed)
            {
                _pressed = true;
                Pressed?.Invoke(this, EventArgs.Empty);
            }
            else if ((kind == KeyUp || kind == SystemKeyUp) && _pressed)
            {
                _pressed = false;
                Released?.Invoke(this, EventArgs.Empty);
            }

            // Swallow the monitored key so it does not trigger actions in the foreground application.
            return (IntPtr)1;
        }

        return CallNextHookEx(_handle, code, message, data);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }

        UnhookWindowsHookEx(_handle);
        _handle = IntPtr.Zero;
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? name);
}
