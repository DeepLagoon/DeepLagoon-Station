using System.IO;
using System.Runtime.InteropServices;

namespace Content.Server._DeepLagoon.Reconstruction;

// File data is flushed before publication. Persist the name too before unlinking the only other copy.
internal static class TraceDurability
{
    internal static void Publish(string temporary, string final)
    {
        if (OperatingSystem.IsWindows())
        {
            const int writeThrough = 8; // No REPLACE_EXISTING.
            if (!MoveFileExW(temporary, final, writeThrough))
                throw new IOException($"MoveFileEx: {Marshal.GetLastPInvokeError()}");
            return;
        }
        File.Move(temporary, final);
        SyncDirectory(Path.GetDirectoryName(final)!);
    }

    internal static void SyncDirectory(string directory)
    {
        if (OperatingSystem.IsWindows()) return;
        var fd = open(directory, 0);
        if (fd < 0) throw new IOException($"open directory: {Marshal.GetLastPInvokeError()}");
        try
        {
            if (fsync(fd) != 0) throw new IOException($"fsync directory: {Marshal.GetLastPInvokeError()}");
        }
        finally { close(fd); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool MoveFileExW(string source, string destination, int flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(int fd);
    [DllImport("libc")]
    private static extern int close(int fd);
}
