using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LanguageSwitcher.Updates;

internal static class UpdatePackageCache
{
    private const string Prefix = "KL-Corrector-cache-";
    private const uint ReadAttributes = 0x80;
    private const uint ListDirectory = 1;
    private const uint DeleteAccess = 0x00010000;
    private const uint WriteAccess = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileBasicInfo = 0;
    private const int FileDispositionInfo = 4;

    internal static string DirectoryPath => Path.Combine(Path.GetTempPath(), "KL-Corrector.UpdateCache.v1");

    internal static FileStream CreatePart()
    {
        var directory = Directory.CreateDirectory(DirectoryPath);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The update cache is not a regular directory.");
        var path = Path.Combine(directory.FullName, $"{Prefix}{Guid.NewGuid():N}.part");
        return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
    }

    internal static void RemoveExpired(string directoryPath, DateTime utcNow)
    {
        var expires = utcNow.AddDays(-1).ToFileTimeUtc();
        var guards = new List<SafeFileHandle>();
        try
        {
            var directory = new DirectoryInfo(directoryPath);
            if (!directory.Exists || !PinDirectories(directory, guards)) return;
            foreach (var file in directory.EnumerateFiles(Prefix + "*", SearchOption.TopDirectoryOnly))
            {
                if (file.Extension is not (".exe" or ".ready" or ".part") ||
                    file.Name.Length != Prefix.Length + 32 + file.Extension.Length ||
                    !file.Name.StartsWith(Prefix, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name).AsSpan(Prefix.Length), "N", out _)) continue;

                // Delete the same object whose age and attributes were checked. Opening
                // exclusively for write/delete also skips active installers and files in use.
                using var handle = Open(file.FullName, ReadAttributes | WriteAccess | DeleteAccess, FileShare.None, OpenReparsePoint);
                if (!TryGetInfo(handle, out var info) || info.LastWriteTime >= expires ||
                    (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) continue;
                var delete = (byte)1;
                _ = SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, 1);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        finally
        {
            for (var index = guards.Count - 1; index >= 0; index--) guards[index].Dispose();
        }
    }

    private static bool PinDirectories(DirectoryInfo directory, List<SafeFileHandle> guards)
    {
        var hierarchy = new Stack<DirectoryInfo>();
        for (var part = directory; part is not null; part = part.Parent) hierarchy.Push(part);
        while (hierarchy.TryPop(out var part))
        {
            // Start at the volume root so none of the path components can become
            // a junction while processing the cache. Deny writes and rename while pinned.
            var handle = Open(part.FullName, ReadAttributes | ListDirectory,
                FileShare.Read, BackupSemantics | OpenReparsePoint);
            guards.Add(handle);
            if (!TryGetInfo(handle, out var info) ||
                (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) return false;
        }
        return true;
    }

    private static SafeFileHandle Open(string path, uint access, FileShare sharing, uint flags) =>
        CreateFile(path, access, sharing, 0, OpenExisting, flags, 0);

    private static bool TryGetInfo(SafeFileHandle handle, out BasicInfo info)
    {
        info = default;
        return !handle.IsInvalid && GetFileInformationByHandleEx(handle, FileBasicInfo, out info, Marshal.SizeOf<BasicInfo>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public FileAttributes Attributes;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare sharing, nint securityAttributes,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, out BasicInfo info, int size);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref byte data, int size);
}
