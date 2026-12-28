using System.IO;
using System.Text;
using System.Text.Json;

namespace LanguageSwitcher.Storage;

internal static class AtomicJsonFile
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(false);

    internal static void Write<T>(string destinationPath, T value, JsonSerializerOptions options,
        bool flushToDisk = false)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidDataException("Не удалось определить папку файла данных.");
        }

        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"kl-json-{Guid.NewGuid():N}.tmp");
        var json = JsonSerializer.Serialize(value, options);
        try
        {
            if (flushToDisk)
            {
                using var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(Utf8WithoutBom.GetBytes(json));
                stream.Flush(flushToDisk: true);
            }
            else
            {
                File.WriteAllText(temporaryPath, json, Utf8WithoutBom);
            }
            File.Move(temporaryPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
