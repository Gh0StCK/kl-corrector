using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace LanguageSwitcher.Updates;

internal sealed class VerifiedUpdateInstaller(FileStream staging, byte[] digest, bool silentProtocolVerified) : IDisposable
{
    private const string UninstallKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{5BF952C9-9D54-45AB-8A7B-5ED7103907C2}_is1";
    internal const string SkipAutomaticUpdateArgument = "--skip-automatic-update";
    internal const string ResumeAfterFailedUpdateArgument = "--resume-after-failed-update";
    private const string AutomaticUpdateGate = @"Local\KL-Corrector.AutomaticUpdate";
    private const string AutomaticUpdateReady = @"Local\KL-Corrector.AutomaticUpdate.Ready";
    private bool _handedOff;
    private bool _disposed;
    private string? _automaticDirectory;
    private Mutex? _automaticGate;
    internal string StagedPath => staging.Name;
    internal bool IsAutomatic => _automaticDirectory is not null;

    internal bool TryUseAutomaticInstall(string installationDirectory)
    {
        if (!silentProtocolVerified || !Path.IsPathFullyQualified(installationDirectory))
            return false;
        try
        {
            var gate = new Mutex(initiallyOwned: false, AutomaticUpdateGate, out var created);
            if (!created)
            {
                gate.Dispose();
                return false;
            }
            _automaticGate = gate;
            _automaticDirectory = installationDirectory;
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            return false;
        }
    }

    internal static bool AutomaticInstallationInProgress() => MutexExists(AutomaticUpdateGate);

    private static bool MutexExists(string name)
    {
        try
        {
            if (!Mutex.TryOpenExisting(name, out var marker)) return false;
            marker.Dispose();
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            return name == AutomaticUpdateGate; // Fail closed for startup, never acknowledge installer readiness on error.
        }
    }

    internal static string? FindRegisteredInstallation(string executablePath)
    {
        if (!Path.GetFileName(executablePath).Equals("KL-Corrector.exe", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var entry = Registry.CurrentUser.OpenSubKey(UninstallKey);
            var registered = entry?.GetValue("Inno Setup: App Path") as string;
            if (string.IsNullOrWhiteSpace(registered) || !Path.IsPathFullyQualified(registered) ||
                registered.StartsWith(@"\\", StringComparison.Ordinal)) return null;

            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(registered));
            var runningDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath));
            return string.Equals(directory, runningDirectory, StringComparison.OrdinalIgnoreCase) ? directory : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or
            ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string installerPath, string? automaticDirectory, int processId)
    {
        var startInfo = new ProcessStartInfo(installerPath) { UseShellExecute = true };
        if (automaticDirectory is null) return startInfo;
        foreach (var argument in new[]
        {
            "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOCLOSEAPPLICATIONS", "/NORESTARTAPPLICATIONS",
            "/SP-", "/KLCUPDATE=1", "/KLCOLDPID=" + processId.ToString(CultureInfo.InvariantCulture), "/DIR=" + automaticDirectory
        }) startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    internal void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_handedOff) throw new InvalidOperationException("Installer already started.");
        var path = Path.ChangeExtension(StagedPath, ".exe");
        var pendingPath = Path.ChangeExtension(StagedPath, ".ready");
        var ownsPendingFile = false;
        var ownsFile = false;
        try
        {
            using (var output = new FileStream(pendingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsPendingFile = true;
                staging.Position = 0;
                staging.CopyTo(output);
            }
            File.Move(pendingPath, path);
            ownsPendingFile = false;
            ownsFile = true;

            // Recheck the final file under a read lock, then hold it until Windows opens it.
            using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!CryptographicOperations.FixedTimeEquals(digest, SHA256.HashData(locked)))
                throw new IOException("The staged installer changed before launch.");
            using var process = Process.Start(CreateStartInfo(path, _automaticDirectory, Environment.ProcessId));
            if (process is null) throw new InvalidOperationException("Installer did not start.");
            _handedOff = true;
            if (IsAutomatic && !SpinWait.SpinUntil(() => MutexExists(AutomaticUpdateReady),
                TimeSpan.FromSeconds(8))) throw new TimeoutException("Installer did not acknowledge the automatic update handoff.");
        }
        finally
        {
            if (ownsPendingFile) CleanUp(pendingPath);
            if (ownsFile && !_handedOff) CleanUp(path);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { staging.Dispose(); }
        finally { _automaticGate?.Dispose(); }
    }

    private static void CleanUp(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
