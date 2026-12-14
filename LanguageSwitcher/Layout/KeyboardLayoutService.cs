using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LanguageSwitcher.Layout;

public sealed class KeyboardLayoutService
{
    private const uint WmInputLanguageChangeRequest = 0x0050;
    private const uint KlfNotTellShell = 0x00000080;
    private const int LayoutChangeTimeoutMilliseconds = 150;
    private nint _lastLatinLayout;

    internal nint LastLatinLayout => _lastLatinLayout;

    public KeyboardLanguage GetLanguage(nint keyboardLayout)
    {
        var language = GetLanguageFromLayout(keyboardLayout);
        if (language == KeyboardLanguage.Latin &&
            keyboardLayout != nint.Zero)
        {
            _lastLatinLayout = keyboardLayout;
        }

        return language;
    }

    public void RequestLayout(nint targetWindow, KeyboardLanguage language)
    {
        if (targetWindow == nint.Zero || language == KeyboardLanguage.Unknown)
        {
            return;
        }

        var keyboardLayout = language == KeyboardLanguage.Latin
            ? ResolveLatinLayout()
            : LoadLayout(language switch
            {
                KeyboardLanguage.Russian => "00000419",
                _ => throw new ArgumentOutOfRangeException(nameof(language))
            });
        if (keyboardLayout == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        RequestLayoutCore(targetWindow, keyboardLayout);
    }

    internal nint ResolveLoadedLayout(KeyboardLanguage language) =>
        ResolveLoadedLayout(language, GetLoadedLayouts());

    internal nint ResolveLoadedLayout(KeyboardLanguage language, IReadOnlyList<nint> loaded)
    {
        var rememberedLatin = _lastLatinLayout;
        var layout = language == KeyboardLanguage.Latin
            ? SelectLatinLayout(loaded.Contains(rememberedLatin) ? rememberedLatin : nint.Zero, loaded)
            : loaded.FirstOrDefault(candidate => GetLanguageFromLayout(candidate) == language);
        if (layout == 0) throw new InvalidOperationException("Нужная раскладка не загружена.");
        return layout;
    }

    internal void RequestLoadedLayout(nint targetWindow, nint keyboardLayout, Func<bool>? canContinue = null)
    {
        if (targetWindow == 0 || keyboardLayout == 0 || !GetLoadedLayouts().Contains(keyboardLayout))
            throw new InvalidOperationException("Раскладка или окно ввода больше не доступны.");
        RequestLayoutCore(targetWindow, keyboardLayout, canContinue);
    }

    private static void RequestLayoutCore(nint targetWindow, nint keyboardLayout, Func<bool>? canContinue = null)
    {
        if (canContinue?.Invoke() == false) throw new Input.InputSupersededException();
        var targetThreadId = GetWindowThreadProcessId(
            targetWindow,
            out _);
        if (targetThreadId == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        if (GetKeyboardLayout(targetThreadId) == keyboardLayout)
        {
            return;
        }

        if (!PostMessage(
                targetWindow,
                WmInputLanguageChangeRequest,
                nuint.Zero,
                keyboardLayout))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        var deadline = Environment.TickCount64 +
            LayoutChangeTimeoutMilliseconds;
        while (GetKeyboardLayout(targetThreadId) != keyboardLayout)
        {
            if (canContinue?.Invoke() == false) throw new Input.InputSupersededException();
            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException(
                    "Активное поле не подтвердило смену раскладки.");
            }

            Thread.Sleep(1);
        }
    }

    private nint ResolveLatinLayout()
    {
        var selectedLayout = SelectLatinLayout(
            _lastLatinLayout,
            GetLoadedLayouts());
        if (selectedLayout != nint.Zero)
        {
            _lastLatinLayout = selectedLayout;
            return selectedLayout;
        }

        return LoadLayout("00000409");
    }

    internal static nint SelectLatinLayout(
        nint lastLatinLayout,
        IEnumerable<nint> loadedLayouts)
    {
        ArgumentNullException.ThrowIfNull(loadedLayouts);

        if (lastLatinLayout != nint.Zero &&
            GetLanguageFromLayout(lastLatinLayout) ==
                KeyboardLanguage.Latin)
        {
            return lastLatinLayout;
        }

        return loadedLayouts.FirstOrDefault(keyboardLayout =>
            GetLanguageFromLayout(keyboardLayout) ==
                KeyboardLanguage.Latin);
    }

    private static nint LoadLayout(string layoutName)
    {
        var keyboardLayout = LoadKeyboardLayout(layoutName, KlfNotTellShell);
        return keyboardLayout;
    }

    internal static IReadOnlyList<nint> GetLoadedLayouts()
    {
        var count = GetKeyboardLayoutList(0, null);
        if (count <= 0)
        {
            return [];
        }

        var layouts = new nint[count];
        var copied = GetKeyboardLayoutList(layouts.Length, layouts);
        if (copied <= 0)
        {
            return [];
        }

        if (copied < layouts.Length)
        {
            Array.Resize(ref layouts, copied);
        }

        return layouts;
    }

    internal static bool IsPolishLayout(nint keyboardLayout)
    {
        var languageId = unchecked((ushort)((nuint)keyboardLayout & 0xFFFF));
        var primaryLanguage = languageId & 0x03FF;
        return primaryLanguage == 0x15;
    }

    internal static KeyboardLanguage GetLanguageFromLayout(nint keyboardLayout)
    {
        var languageId = unchecked((ushort)((nuint)keyboardLayout & 0xFFFF));
        var primaryLanguage = languageId & 0x03FF;

        return primaryLanguage switch
        {
            0x09 => KeyboardLanguage.Latin,
            0x15 => KeyboardLanguage.Latin,
            0x19 => KeyboardLanguage.Russian,
            _ => KeyboardLanguage.Unknown
        };
    }

    internal static ActiveKeyboardContext GetActiveContext()
    {
        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == nint.Zero)
        {
            return new ActiveKeyboardContext(
                nint.Zero,
                nint.Zero,
                nint.Zero,
                0);
        }

        var threadId = GetWindowThreadProcessId(
            foregroundWindow,
            out var processId);
        var keyboardLayout = GetKeyboardLayout(threadId);
        var inputTargetWindow = foregroundWindow;
        var focusKnown = false;
        var threadInfo = new GuiThreadInfo
        {
            Size = (uint)Marshal.SizeOf<GuiThreadInfo>()
        };

        if (GetGUIThreadInfo(threadId, ref threadInfo) &&
            threadInfo.FocusWindow != nint.Zero)
        {
            inputTargetWindow = threadInfo.FocusWindow;
            focusKnown = true;
        }

        return new ActiveKeyboardContext(
            foregroundWindow,
            inputTargetWindow,
            keyboardLayout,
            processId,
            focusKnown);
    }

    internal readonly record struct ActiveKeyboardContext(
        nint ForegroundWindow,
        nint InputTargetWindow,
        nint KeyboardLayout,
        uint ForegroundProcessId,
        bool FocusKnown = false);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public nint ActiveWindow;
        public nint FocusWindow;
        public nint CaptureWindow;
        public nint MenuOwnerWindow;
        public nint MoveSizeWindow;
        public nint CaretWindow;
        public NativeRectangle CaretRectangle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(
        nint windowHandle,
        out uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetKeyboardLayoutList(
        int bufferLength,
        [Out] nint[]? keyboardLayouts);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(
        uint threadId,
        ref GuiThreadInfo threadInfo);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadKeyboardLayout(string layoutName, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(
        nint windowHandle,
        uint message,
        nuint wParam,
        nint lParam);
}
