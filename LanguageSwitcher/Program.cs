using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Updates;

namespace LanguageSwitcher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var installerRelaunch = args.Contains(VerifiedUpdateInstaller.SkipAutomaticUpdateArgument, StringComparer.Ordinal);
        var recoveryRelaunch = args.Contains(VerifiedUpdateInstaller.ResumeAfterFailedUpdateArgument, StringComparer.Ordinal);
        // A late setup process may still own the gate. Recovery must not bypass it.
        if (recoveryRelaunch && !SpinWait.SpinUntil(() => !VerifiedUpdateInstaller.AutomaticInstallationInProgress(),
            TimeSpan.FromSeconds(30))) return;
        using var installer = RunApplication(installerRelaunch || recoveryRelaunch, installerRelaunch && !recoveryRelaunch);
        if (installer is null) return;
        try { installer.Start(); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            if (installer.IsAutomatic)
            {
                installer.Dispose();
                if (TryResumeApplication()) return;
            }
            MessageBox.Show("Не удалось запустить проверенный установщик. Запустите KL Corrector снова, чтобы повторить проверку.",
                "Обновление KL Corrector", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static bool TryResumeApplication()
    {
        if (Environment.ProcessPath is not { } path) return false;
        try
        {
            var launch = new ProcessStartInfo(path);
            launch.ArgumentList.Add(VerifiedUpdateInstaller.ResumeAfterFailedUpdateArgument);
            using var process = Process.Start(launch);
            return process is not null;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static VerifiedUpdateInstaller? RunApplication(bool skipAutomaticUpdate, bool installerRelaunch)
    {
        if (!installerRelaunch && VerifiedUpdateInstaller.AutomaticInstallationInProgress()) return null;
        using var singleInstance = new SingleInstanceCoordinator();
        if (!installerRelaunch && VerifiedUpdateInstaller.AutomaticInstallationInProgress()) return null;
        if (!singleInstance.IsPrimaryInstance)
        {
            singleInstance.NotifyPrimaryInstance();
            return null;
        }

        _ = Task.Run(() => UpdatePackageCache.RemoveExpired(UpdatePackageCache.DirectoryPath, DateTime.UtcNow));
        ApplicationConfiguration.Initialize();
        using var crashReportCollector = new CrashReportCollector();
        crashReportCollector.Start();
        try
        {
            using var applicationContext = new TrayApplicationContext(
                crashReportCollector, skipAutomaticUpdate);

            singleInstance.ActivationRequested +=
                applicationContext.HandleExternalActivation;
            singleInstance.StartListening();

            Application.Run(applicationContext);
            return applicationContext.TakePendingInstaller();
        }
        finally
        {
            crashReportCollector.CompleteSession();
        }
    }
}
