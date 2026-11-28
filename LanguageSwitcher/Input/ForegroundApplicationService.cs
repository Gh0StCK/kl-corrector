using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LanguageSwitcher.Input;

public sealed record ForegroundApplicationIdentity(
    uint ProcessId,
    string ProcessName,
    string? ExecutablePath);

public sealed class ForegroundApplicationService
{
    private const int CacheLifetimeMilliseconds = 30_000;
    private const int MaximumCachedProcesses = 256;

    private readonly ConcurrentDictionary<uint, CachedProcessName>
        _processNames = new();
    private readonly ConcurrentDictionary<uint, CachedExecutablePath>
        _executablePaths = new();
    private readonly Func<uint, string?> _resolver;
    private readonly Func<uint, string?> _executablePathResolver;
    private readonly Func<long> _timestamp;

    public ForegroundApplicationService()
        : this(
            ResolveProcessName,
            () => Environment.TickCount64,
            ResolveExecutablePath)
    {
    }

    internal ForegroundApplicationService(
        Func<uint, string?> resolver,
        Func<long>? timestamp = null,
        Func<uint, string?>? executablePathResolver = null)
    {
        _resolver = resolver
            ?? throw new ArgumentNullException(nameof(resolver));
        _timestamp = timestamp ?? (() => Environment.TickCount64);
        _executablePathResolver = executablePathResolver ?? (_ => null);
    }

    public string? GetProcessName(uint processId)
    {
        if (processId == 0)
        {
            return null;
        }

        var now = _timestamp();
        if (_processNames.TryGetValue(processId, out var cached) &&
            now - cached.ObservedAt <
            CacheLifetimeMilliseconds)
        {
            return cached.ProcessName;
        }

        return ResolveAndCache(processId, now);
    }

    public ForegroundApplicationIdentity? GetApplicationIdentity(
        uint processId)
    {
        var processName = GetProcessName(processId);
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        return new ForegroundApplicationIdentity(
            processId,
            processName,
            GetExecutablePath(processId));
    }

    public IReadOnlyList<ForegroundApplicationIdentity>
        GetRunningWindowApplications()
    {
        var applications = new Dictionary<string,
            ForegroundApplicationIdentity>(
                StringComparer.OrdinalIgnoreCase);
        var ownProcessId = Environment.ProcessId;
        var ownSessionId = Process.GetCurrentProcess().SessionId;

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == ownProcessId ||
                        process.SessionId != ownSessionId ||
                        process.MainWindowHandle == nint.Zero)
                    {
                        continue;
                    }

                    var identity = GetApplicationIdentity(
                        checked((uint)process.Id));
                    if (identity is null)
                    {
                        continue;
                    }

                    applications[GetApplicationKey(identity)] = identity;
                }
                catch (ArgumentException)
                {
                    // Процесс завершился во время перечисления.
                }
                catch (InvalidOperationException)
                {
                    // Сведения об окне процесса уже недоступны.
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // Защищённые и системные процессы не показываются.
                }
            }
        }

        return applications.Values
            .OrderBy(application => application.ProcessName,
                StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    internal string? RefreshProcessName(uint processId)
    {
        if (processId == 0)
        {
            return null;
        }

        return ResolveAndCache(processId, _timestamp());
    }

    private string? ResolveAndCache(uint processId, long now)
    {
        var processName = _resolver(processId);
        if (string.IsNullOrWhiteSpace(processName))
        {
            _processNames[processId] =
                new CachedProcessName(null, now);
            TrimCache(now);
            return null;
        }

        _processNames[processId] =
            new CachedProcessName(processName, now);
        TrimCache(now);
        return processName;
    }

    private void TrimCache(long now)
    {
        if (_processNames.Count <= MaximumCachedProcesses)
        {
            return;
        }

        foreach (var pair in _processNames)
        {
            if (now - pair.Value.ObservedAt >=
                CacheLifetimeMilliseconds)
            {
                _processNames.TryRemove(pair.Key, out _);
                _executablePaths.TryRemove(pair.Key, out _);
            }
        }

        if (_processNames.Count <= MaximumCachedProcesses)
        {
            return;
        }

        foreach (var pair in _processNames
                     .OrderBy(pair => pair.Value.ObservedAt)
                     .Take(
                         _processNames.Count -
                         MaximumCachedProcesses))
        {
            _processNames.TryRemove(pair.Key, out _);
            _executablePaths.TryRemove(pair.Key, out _);
        }
    }

    private string? GetExecutablePath(uint processId)
    {
        var now = _timestamp();
        if (_executablePaths.TryGetValue(processId, out var cached) &&
            now - cached.ObservedAt < CacheLifetimeMilliseconds)
        {
            return cached.ExecutablePath;
        }

        var executablePath = _executablePathResolver(processId);
        _executablePaths[processId] =
            new CachedExecutablePath(executablePath, now);
        return executablePath;
    }

    private static string? ResolveProcessName(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById(
                checked((int)processId));
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            // Процесс успел завершиться.
        }
        catch (InvalidOperationException)
        {
            // Сведения о процессе недоступны.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // UIPI или политика системы запретила чтение сведений.
        }

        return null;
    }

    private static string GetApplicationKey(
        ForegroundApplicationIdentity application) =>
        string.IsNullOrWhiteSpace(application.ExecutablePath)
            ? application.ProcessName
            : application.ExecutablePath;

    private static string? ResolveExecutablePath(uint processId)
    {
        const uint processQueryLimitedInformation = 0x1000;
        var processHandle = OpenProcess(
            processQueryLimitedInformation,
            inheritHandle: false,
            processId);
        if (processHandle == nint.Zero)
        {
            return null;
        }

        try
        {
            var capacity = 32_768u;
            var path = new StringBuilder(checked((int)capacity));
            return QueryFullProcessImageName(
                    processHandle,
                    flags: 0,
                    path,
                    ref capacity)
                ? path.ToString()
                : null;
        }
        finally
        {
            CloseHandle(processHandle);
        }
    }

    private sealed record CachedProcessName(
        string? ProcessName,
        long ObservedAt);

    private sealed record CachedExecutablePath(
        string? ExecutablePath,
        long ObservedAt);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [DllImport(
        "kernel32.dll",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        nint processHandle,
        uint flags,
        StringBuilder executablePath,
        ref uint size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
