using System.Runtime.InteropServices;
using System.Text;

namespace LanguageSwitcher.Input.Privacy;

internal sealed class ClassicPasswordProbe
{
    private const int GwlStyle = -16;
    private const long EsPassword = 0x0020;
    private const int ClassNameCapacity = 256;

    private readonly object _sync = new();
    private readonly StringBuilder _className =
        new(ClassNameCapacity);
    private nint _cachedFocusWindow;
    private string? _cachedFocusId;

    public InputPrivacyResult? Check(KeyboardEvent keyboardEvent)
    {
        if (keyboardEvent.InputTargetWindow == nint.Zero)
        {
            return InputPrivacyResult.Unknown("NoInputTarget");
        }

        lock (_sync)
        {
            _className.Clear();
            if (GetClassName(
                    keyboardEvent.InputTargetWindow,
                    _className,
                    _className.Capacity) == 0)
            {
                return null;
            }

            if (!ContainsEdit(_className))
            {
                return null;
            }

            Marshal.SetLastPInvokeError(0);
            var style = GetWindowLongPtr(
                keyboardEvent.InputTargetWindow,
                GwlStyle);
            var error = Marshal.GetLastPInvokeError();

            if (style == nint.Zero && error != 0)
            {
                return InputPrivacyResult.Unknown(
                    "ClassicStyleUnavailable");
            }

            if (_cachedFocusWindow != keyboardEvent.InputTargetWindow)
            {
                _cachedFocusWindow = keyboardEvent.InputTargetWindow;
                _cachedFocusId =
                    $"hwnd:{keyboardEvent.InputTargetWindow:X}";
            }

            var identity = new InputFocusIdentity(
                keyboardEvent.ForegroundWindow,
                keyboardEvent.InputTargetWindow,
                keyboardEvent.ForegroundProcessId,
                _cachedFocusId!);

            return (style.ToInt64() & EsPassword) != 0
                ? new InputPrivacyResult(
                    InputPrivacyState.Password,
                    identity,
                    "ClassicPasswordStyle")
                : new InputPrivacyResult(
                    InputPrivacyState.Safe,
                    identity,
                    "ClassicEdit");
        }
    }

    private static bool ContainsEdit(StringBuilder value)
    {
        const string pattern = "EDIT";
        for (var start = 0;
             start <= value.Length - pattern.Length;
             start++)
        {
            var matches = true;
            for (var offset = 0;
                 offset < pattern.Length;
                 offset++)
            {
                if (char.ToUpperInvariant(value[start + offset]) ==
                    pattern[offset])
                {
                    continue;
                }

                matches = false;
                break;
            }

            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    [DllImport(
        "user32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern int GetClassName(
        nint windowHandle,
        StringBuilder className,
        int maximumCount);

    [DllImport(
        "user32.dll",
        EntryPoint = "GetWindowLongPtrW",
        SetLastError = true)]
    private static extern nint GetWindowLongPtr(
        nint windowHandle,
        int index);
}
