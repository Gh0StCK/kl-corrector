using System.IO;

namespace LanguageSwitcher.Storage;

internal static class LocalDataRecovery
{
    public static InvalidLocalFileBackup PreserveInvalidFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
        {
            return default;
        }

        try
        {
            var directory = Path.GetDirectoryName(path)
                ?? throw new InvalidDataException(
                    "Не удалось определить папку повреждённого файла.");
            var extension = Path.GetExtension(path);
            var name = Path.GetFileNameWithoutExtension(path);
            var backupFileName =
                $"{name}.invalid-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}-" +
                $"{Guid.NewGuid():N}{extension}";
            var backupPath = Path.Combine(directory, backupFileName);
            File.Copy(path, backupPath, overwrite: false);
            return new InvalidLocalFileBackup(backupFileName, null);
        }
        catch (Exception exception)
        {
            return new InvalidLocalFileBackup(
                null,
                exception.GetType().Name);
        }
    }
}

internal readonly record struct InvalidLocalFileBackup(
    string? FileName,
    string? ErrorType);
