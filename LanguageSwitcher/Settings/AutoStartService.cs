using System.IO;
using Microsoft.Win32;

namespace LanguageSwitcher.Settings;

/// <summary>
/// Управляет автозапуском только для текущего пользователя.
/// Права администратора не требуются.
/// </summary>
public sealed class AutoStartService
{
    private const string RunKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LanguageSwitcher";

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return IsCommandForExecutable(
            key?.GetValue(ValueName) as string,
            Application.ExecutablePath);
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(
            RunKeyPath,
            writable: true)
            ?? throw new InvalidOperationException(
                "Не удалось открыть раздел автозапуска Windows.");

        if (enabled)
        {
            key.SetValue(
                ValueName,
                QuoteExecutablePath(Application.ExecutablePath),
                RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    internal static string QuoteExecutablePath(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        return $"\"{executablePath.Trim('\"')}\"";
    }

    internal static bool IsCommandForExecutable(
        string? command,
        string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        var configured = command.Trim();
        string configuredPath;

        if (configured[0] == '"')
        {
            if (configured.Length < 2 || configured[^1] != '"')
            {
                return false;
            }

            configuredPath = configured[1..^1];
        }
        else
        {
            if (configured.Any(char.IsWhiteSpace))
            {
                return false;
            }

            configuredPath = configured;
        }

        var expectedPath = executablePath.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(configuredPath) ||
            !Path.IsPathFullyQualified(expectedPath))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(configuredPath),
                Path.GetFullPath(expectedPath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception)
            when (exception is ArgumentException or
                  NotSupportedException or
                  PathTooLongException)
        {
            return false;
        }
    }
}
