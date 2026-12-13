using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinPieGestures.Plugins;

/// <summary>固定旧包目录，验证与删除使用同一批句柄，避免按路径再次打开时误删替换后的文件。</summary>
internal sealed class RetiredPluginFiles(string directory) : IDisposable
{
    private const uint ReadAttributes = 0x80, ReadAndDelete = 0x80010000;
    private const uint OpenExisting = 3, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private const int FileDispositionInfo = 4;
    private readonly List<FileStream> _streams = new();
    private SafeFileHandle? _directory;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref byte info, uint size);

    private static SafeFileHandle? OpenHandle(string path, bool folder, bool allowMissing)
    {
        var handle = CreateFileW(path, folder ? ReadAttributes : ReadAndDelete, folder ? FileShare.ReadWrite : FileShare.Read,
            IntPtr.Zero, OpenExisting, OpenReparsePoint | (folder ? BackupSemantics : 0), IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (allowMissing && error is 2 or 3) return null;
            throw new IOException(path, error);
        }
        try
        {
            var attributes = File.GetAttributes(handle);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || folder != attributes.HasFlag(FileAttributes.Directory) ||
                (!folder && attributes.HasFlag(FileAttributes.ReadOnly))) throw new IOException(path);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    internal static SafeFileHandle PinRoot(string root) => OpenHandle(root, true, false)!;

    internal FileStream? Open(string name, bool allowMissing, int maxLength)
    {
        _directory ??= OpenHandle(directory, true, allowMissing);
        if (_directory == null) return null;
        var handle = OpenHandle(Path.Combine(directory, name), false, allowMissing);
        if (handle == null) return null;
        try
        {
            if (RandomAccess.GetLength(handle) > maxLength) throw new IOException(name);
            var stream = new FileStream(handle, FileAccess.Read);
            _streams.Add(stream);
            return stream;
        }
        catch { handle.Dispose(); throw; }
    }

    internal bool TryRemove()
    {
        byte delete = 1;
        foreach (var stream in _streams)
            if (!SetFileInformationByHandle(stream.SafeFileHandle, FileDispositionInfo, ref delete, sizeof(byte))) return false;
        foreach (var stream in _streams) stream.Dispose();
        if (_directory != null)
        {
            TryRemoveEmpty(Path.Combine(directory, "data"));
            _directory.Dispose();
            TryRemoveEmpty(directory);
        }
        return true;
    }

    private static void TryRemoveEmpty(string path)
    {
        try
        {
            if (!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(path, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 私有数据和其他文件保留原位。 */ }
    }

    public void Dispose()
    {
        foreach (var stream in _streams) stream.Dispose();
        _directory?.Dispose();
    }
}
