using LanguageSwitcher.Diagnostics;

namespace LanguageSwitcher;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var singleInstance = new SingleInstanceCoordinator();
        if (!singleInstance.IsPrimaryInstance)
        {
            singleInstance.NotifyPrimaryInstance();
            return;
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
        }
        finally
        {
            crashReportCollector.CompleteSession();
        }
    }
}
