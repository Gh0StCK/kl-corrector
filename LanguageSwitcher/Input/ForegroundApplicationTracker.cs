using System.Runtime.InteropServices;
using System.Text;

namespace LanguageSwitcher.Input;

/// <summary>
/// Запоминает последнее внешнее приложение, которое было активным до
/// открытия окна Language Switcher. Заголовки окон и пользовательский текст
/// не читаются.
/// </summary>
public sealed class ForegroundApplicationTracker : IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private readonly ForegroundApplicationService _applicationService;
    private readonly object _recentApplicationsLock = new();
    private readonly List<ForegroundApplicationIdentity>
        _recentApplications = [];
    private readonly WinEventProcedure _callback;
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private nint _hookHandle;
    private ForegroundApplicationIdentity? _lastApplication;
    private bool _disposed;

    public ForegroundApplicationTracker()
        : this(new ForegroundApplicationService())
    {
    }

    internal ForegroundApplicationTracker(
        ForegroundApplicationService applicationService)
    {
        _applicationService = applicationService
            ?? throw new ArgumentNullException(nameof(applicationService));
        _callback = OnForegroundChanged;
    }

    public event Action<ForegroundApplicationIdentity>?
        CurrentApplicationChanged;

    public ForegroundApplicationIdentity?
        GetForegroundApplicationIdentity()
    {
        var windowHandle = GetForegroundWindow();
        if (windowHandle == nint.Zero ||
            GetWindowThreadProcessId(
                windowHandle,
                out var processId) == 0 ||
            processId == 0)
        {
            return null;
        }

        _applicationService.RefreshProcessName(processId);
        return _applicationService.GetApplicationIdentity(processId);
    }

    public IReadOnlyList<ForegroundApplicationIdentity>
        GetApplicationChoices()
    {
        ForegroundApplicationIdentity[] recent;
        lock (_recentApplicationsLock)
        {
            recent = _recentApplications.ToArray();
        }

        var choices = new Dictionary<string,
            ForegroundApplicationIdentity>(
                StringComparer.OrdinalIgnoreCase);
        foreach (var application in recent.Concat(
                     _applicationService.GetRunningWindowApplications()))
        {
            choices.TryAdd(GetApplicationKey(application), application);
        }

        return choices.Values.ToArray();
    }

    public string? TryGetCachedProcessName(uint processId)
    {
        var current = Volatile.Read(ref _lastApplication);
        return current?.ProcessId == processId
            ? current.ProcessName
            : null;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_hookHandle != nint.Zero)
        {
            return;
        }

        _hookHandle = SetWinEventHook(
            EventSystemForeground,
            EventSystemForeground,
            nint.Zero,
            _callback,
            0,
            0,
            WineventOutOfContext | WineventSkipOwnProcess);

        Capture(GetForegroundWindow());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_hookHandle != nint.Zero)
        {
            UnhookWinEvent(_hookHandle);
            _hookHandle = nint.Zero;
        }
    }

    private void OnForegroundChanged(
        nint hookHandle,
        uint eventType,
        nint windowHandle,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime)
    {
        try
        {
            Capture(windowHandle);
        }
        catch
        {
            // Ошибка наблюдения за окном не должна выходить из WinEvent callback.
        }
    }

    private void Capture(nint windowHandle)
    {
        if (windowHandle == nint.Zero || IsShellSurface(windowHandle))
        {
            return;
        }

        if (GetWindowThreadProcessId(windowHandle, out var processId) == 0 ||
            processId == 0 ||
            processId == _ownProcessId)
        {
            return;
        }

        _applicationService.RefreshProcessName(processId);
        var application =
            _applicationService.GetApplicationIdentity(processId);
        if (application is null)
        {
            return;
        }

        var previous = Volatile.Read(ref _lastApplication);
        RememberApplication(application);
        if (previous?.ProcessId == processId &&
            string.Equals(
                previous.ProcessName,
                application.ProcessName,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Volatile.Write(
            ref _lastApplication,
            application);

        if (!string.Equals(
                previous?.ProcessName,
                application.ProcessName,
                StringComparison.OrdinalIgnoreCase))
        {
            CurrentApplicationChanged?.Invoke(application);
        }
    }

    private void RememberApplication(
        ForegroundApplicationIdentity application)
    {
        var key = GetApplicationKey(application);
        lock (_recentApplicationsLock)
        {
            _recentApplications.RemoveAll(existing =>
                string.Equals(
                    GetApplicationKey(existing),
                    key,
                    StringComparison.OrdinalIgnoreCase));
            _recentApplications.Insert(0, application);
            if (_recentApplications.Count > 32)
            {
                _recentApplications.RemoveRange(
                    32,
                    _recentApplications.Count - 32);
            }
        }
    }

    private static string GetApplicationKey(
        ForegroundApplicationIdentity application) =>
        string.IsNullOrWhiteSpace(application.ExecutablePath)
            ? application.ProcessName
            : application.ExecutablePath;

    private static bool IsShellSurface(nint windowHandle)
    {
        var className = new StringBuilder(128);
        if (GetClassName(windowHandle, className, className.Capacity) == 0)
        {
            return false;
        }

        return className.ToString() is
            "Shell_TrayWnd" or
            "Shell_SecondaryTrayWnd" or
            "NotifyIconOverflowWindow";
    }

    private delegate void WinEventProcedure(
        nint hookHandle,
        uint eventType,
        nint windowHandle,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(
        uint eventMinimum,
        uint eventMaximum,
        nint moduleHandle,
        WinEventProcedure callback,
        uint processId,
        uint threadId,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hookHandle);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        nint windowHandle,
        out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(
        nint windowHandle,
        StringBuilder className,
        int maximumCount);
}
