using System.Diagnostics;

namespace LanguageSwitcher.UI;

internal static class ApplicationPresentation
{
    public static string GetDisplayName(
        string processName,
        string? executablePath = null) =>
        GetProcessPresentation(processName, executablePath).DisplayName;

    public static Image CreateApplicationIcon(
        string? executablePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(executablePath))
            {
                using var icon =
                    Icon.ExtractAssociatedIcon(executablePath);
                if (icon is not null)
                {
                    return icon.ToBitmap();
                }
            }
        }
        catch (Exception)
        {
            // Ошибка декоративной иконки не влияет на профиль.
        }

        return SystemIcons.Application.ToBitmap();
    }

    private static ProcessPresentation GetProcessPresentation(
        string processName,
        string? executablePath)
    {
        var exactPresentation = TryGetPresentationFromPath(
            processName,
            executablePath);
        if (exactPresentation is not null)
        {
            return exactPresentation;
        }

        Process[]? processes = null;
        try
        {
            processes = Process.GetProcessesByName(processName);
            foreach (var process in processes)
            {
                try
                {
                    var modulePath = process.MainModule?.FileName;
                    var presentation = TryGetPresentationFromPath(
                        processName,
                        modulePath);
                    if (presentation is not null)
                    {
                        return presentation;
                    }

                    if (!string.IsNullOrWhiteSpace(modulePath))
                    {
                        return new ProcessPresentation(
                            $"{processName}.exe",
                            modulePath);
                    }
                }
                catch (Exception)
                {
                    // Недоступный процесс не мешает проверить остальные.
                }
            }
        }
        catch (Exception)
        {
            // Имя процесса остаётся надёжным запасным вариантом.
        }
        finally
        {
            if (processes is not null)
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        return new ProcessPresentation(
            $"{processName}.exe",
            ExecutablePath: null);
    }

    private static ProcessPresentation? TryGetPresentationFromPath(
        string processName,
        string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        try
        {
            var description = FileVersionInfo
                .GetVersionInfo(executablePath)
                .FileDescription;
            return new ProcessPresentation(
                string.IsNullOrWhiteSpace(description)
                    ? $"{processName}.exe"
                    : description.Trim(),
                executablePath);
        }
        catch (Exception)
        {
            return new ProcessPresentation(
                $"{processName}.exe",
                executablePath);
        }
    }

    private sealed record ProcessPresentation(
        string DisplayName,
        string? ExecutablePath);
}
