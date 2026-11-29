using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace LanguageSwitcher.Updates;

internal sealed class VerifiedUpdateInstaller(FileStream staging, byte[] digest) : IDisposable
{
    private bool _handedOff;
    private bool _disposed;
    internal string StagedPath => staging.Name;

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
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            if (process is null) throw new InvalidOperationException("Installer did not start.");
            _handedOff = true;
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
        staging.Dispose();
    }

    private static void CleanUp(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
