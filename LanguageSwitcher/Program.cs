using System.ComponentModel;
using System.IO;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Updates;

namespace LanguageSwitcher;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var installer = RunApplication();
        if (installer is null) return;
        try { installer.Start(); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Не удалось запустить проверенный установщик. Запустите KL Corrector снова, чтобы повторить проверку.",
                "Обновление KL Corrector", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static VerifiedUpdateInstaller? RunApplication()
    {
        using var singleInstance = new SingleInstanceCoordinator();
        if (!singleInstance.IsPrimaryInstance)
        {
            singleInstance.NotifyPrimaryInstance();
            return null;
        }

        ApplicationConfiguration.Initialize();
        using var crashReportCollector = new CrashReportCollector();
        crashReportCollector.Start();
        try
        {
            using var applicationContext = new TrayApplicationContext(
                crashReportCollector);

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
