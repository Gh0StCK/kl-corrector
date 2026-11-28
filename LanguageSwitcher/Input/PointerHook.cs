using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LanguageSwitcher.Input;

/// <summary>
/// Наблюдает только нажатия кнопок мыши. Содержимое окон, координаты
/// указателя и пользовательский текст не читаются.
/// </summary>
internal sealed class PointerHook : IDisposable
{
    private const int WhMouseLl = 14;
    private const int HcAction = 0;
    private const int WmLeftButtonDown = 0x0201;
    private const int WmRightButtonDown = 0x0204;
    private const int WmMiddleButtonDown = 0x0207;
    private const int WmXButtonDown = 0x020B;

    private readonly HookProcedure _hookProcedure;
    private nint _hookHandle;
    private bool _disposed;

    public PointerHook()
    {
        _hookProcedure = HookCallback;
    }

    public event Action? PointerPressed;

    public bool IsRunning => _hookHandle != nint.Zero;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsRunning)
        {
            return;
        }

        _hookHandle = SetWindowsHookEx(
            WhMouseLl,
            _hookProcedure,
            GetModuleHandle(null),
            0);

        if (_hookHandle == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public void Stop()
    {
        if (!IsRunning)
        {
            return;
        }

        if (!UnhookWindowsHookEx(_hookHandle))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        _hookHandle = nint.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            Stop();
        }
        finally
        {
            _disposed = true;
        }
    }

    internal static bool IsPointerPressMessage(int message) =>
        message is
            WmLeftButtonDown or
            WmRightButtonDown or
            WmMiddleButtonDown or
            WmXButtonDown;

    private nint HookCallback(int code, nuint message, nint dataPointer)
    {
        if (code == HcAction &&
            IsPointerPressMessage(unchecked((int)message)))
        {
            try
            {
                PointerPressed?.Invoke();
            }
            catch
            {
                // Наблюдатель никогда не должен мешать работе мыши.
            }
        }

        return CallNextHookEx(_hookHandle, code, message, dataPointer);
    }

    private delegate nint HookProcedure(
        int code,
        nuint message,
        nint dataPointer);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(
        int hookId,
        HookProcedure hookProcedure,
        nint moduleHandle,
        uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hookHandle);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(
        nint hookHandle,
        int code,
        nuint message,
        nint dataPointer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);
}
