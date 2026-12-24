using System;
using System.IO;
using System.Text;

namespace WinPieGestures;

internal static class ApplicationDataPaths
{
    internal const string PortableMarker = "StarPie.portable";
    internal const string PortableDataDirectory = "Data";
    private const int MaxMarkerBytes = 4096;
    private static string? _portableRoot;
    private static bool _isCustomDataPath;

    internal static bool IsPortable => _portableRoot != null;
    internal static bool IsCustomDataPath => _portableRoot != null && _isCustomDataPath;
    internal static string Root => _portableRoot ?? Path.Combine(LocalAppData, "StarPie");
    internal static string LocalAppData => GetUserFolder("LOCALAPPDATA", Environment.SpecialFolder.LocalApplicationData);
    internal static string ProgramCacheDirectory => _portableRoot
        ?? Path.Combine(GetUserFolder("APPDATA", Environment.SpecialFolder.ApplicationData), "StarPie");

    internal static string GetPortableMarkerPath(string? executableDirectory = null)
        => Path.Combine(executableDirectory ?? AppContext.BaseDirectory, PortableMarker);

    internal static string DescribeCurrentMode()
        => !IsPortable ? "Default" : (IsCustomDataPath ? "Custom" : "Portable");

    private static string GetUserFolder(string variable, Environment.SpecialFolder folder) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path ? path : Environment.GetFolderPath(folder);

    // Select the data root once, before logging, configuration or the plugin host touches disk.
    internal static void Initialize(string? executableDirectory = null)
    {
        string? resolved = ResolvePortableRoot(executableDirectory ?? AppContext.BaseDirectory, out bool isCustom);
        _portableRoot = resolved;
        _isCustomDataPath = isCustom;
    }

    internal static string? ResolvePortableRoot(string executableDirectory)
        => ResolvePortableRoot(executableDirectory, out _);

    internal static string? ResolvePortableRoot(string executableDirectory, out bool isCustomPath)
    {
        isCustomPath = false;
        string marker = Path.Combine(executableDirectory, PortableMarker);
        if (ReadAttributes(marker) is not { } markerAttributes) return null;
        if ((markerAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException(marker);

        string root;
        string? configured = ReadConfiguredPathFromMarker(marker);
        if (string.IsNullOrWhiteSpace(configured))
        {
            root = Path.Combine(executableDirectory, PortableDataDirectory);
        }
        else
        {
            root = NormalizeAndValidateConfiguredRoot(configured, executableDirectory);
            isCustomPath = true;
        }

        Directory.CreateDirectory(root);
        VerifyWritableDirectory(root);
        foreach (string name in new[] { "Configs", "logs", "IconCache", "CustomIcons", "plugin-data" })
        {
            string directory = Path.Combine(root, name);
            if (ReadAttributes(directory).HasValue) VerifyWritableDirectory(directory);
        }

        foreach (string name in new[]
        {
            "config.json", "config.json.tmp", "config.json.bak", "program_cache.json",
            Path.Combine("logs", $"starpie_{DateTime.Now:yyyy-MM-dd}.log"),
            Path.Combine("plugin-data", "registry.json"), Path.Combine("plugin-data", "registry.json.tmp"),
            Path.Combine("plugin-data", "health.json"), Path.Combine("plugin-data", "health.json.tmp"),
            Path.Combine("plugin-data", "module-catalog.json"),
        })
            VerifyExistingFile(Path.Combine(root, name));

        string configs = Path.Combine(root, "Configs");
        if (Directory.Exists(configs))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(configs))
                if (entry.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                    entry.EndsWith(".json.tmp", StringComparison.OrdinalIgnoreCase))
                    VerifyExistingFile(entry);
        }

        string icons = Path.Combine(root, "CustomIcons");
        if (Directory.Exists(icons))
            foreach (string file in Directory.EnumerateFiles(icons)) VerifyExistingFile(file);
        return root;
    }

    internal static void ValidateTargetDataDirectory(string targetRoot, string? executableDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(targetRoot))
            throw new IOException("Target data directory path is empty.");
        string normalized = NormalizeAndValidateConfiguredRoot(targetRoot, executableDirectory ?? AppContext.BaseDirectory);
        Directory.CreateDirectory(normalized);
        VerifyWritableDirectory(normalized);
    }

    internal static void ApplyDataLocationPreference(
        string mode,
        string? customPath,
        bool copyCurrentData,
        string? executableDirectory = null,
        string? currentRootOverride = null)
    {
        string exeDir = executableDirectory ?? AppContext.BaseDirectory;
        string markerPath = Path.Combine(exeDir, PortableMarker);
        string currentRoot = currentRootOverride ?? Root;

        if (string.Equals(mode, "Default", StringComparison.OrdinalIgnoreCase))
        {
            if (copyCurrentData)
            {
                string defaultRoot = Path.Combine(LocalAppData, "StarPie");
                CopyUserDataIfDifferent(currentRoot, defaultRoot);
            }
            if (File.Exists(markerPath))
            {
                File.Delete(markerPath);
            }
            return;
        }

        string targetRoot;
        string markerContent;
        if (string.Equals(mode, "Portable", StringComparison.OrdinalIgnoreCase))
        {
            targetRoot = Path.GetFullPath(Path.Combine(exeDir, PortableDataDirectory));
            markerContent = "";
        }
        else if (string.Equals(mode, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(customPath))
                throw new IOException("Custom data directory path is required.");
            targetRoot = NormalizeAndValidateConfiguredRoot(customPath, exeDir);
            markerContent = targetRoot;
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown data location mode.");
        }

        Directory.CreateDirectory(targetRoot);
        VerifyWritableDirectory(targetRoot);

        if (copyCurrentData)
        {
            CopyUserDataIfDifferent(currentRoot, targetRoot);
        }

        string tempMarker = markerPath + ".tmp";
        File.WriteAllText(tempMarker, markerContent, new UTF8Encoding(false));
        File.Move(tempMarker, markerPath, overwrite: true);
    }

    private static string? ReadConfiguredPathFromMarker(string markerPath)
    {
        using var fs = new FileStream(markerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length == 0) return null;
        if (fs.Length > MaxMarkerBytes) throw new IOException(markerPath);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0 && !trimmed.StartsWith('#'))
            {
                return trimmed;
            }
        }
        return null;
    }

    private static string NormalizeAndValidateConfiguredRoot(string configuredPath, string executableDirectory)
    {
        string trimmed = configuredPath.Trim().Trim('"');
        if (trimmed.Length == 0 || trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new IOException(configuredPath);

        string combined = Path.IsPathRooted(trimmed)
            ? trimmed
            : Path.Combine(executableDirectory, trimmed);
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(combined));
        string? pathRoot = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(pathRoot) ||
            string.Equals(full, Path.TrimEndingDirectorySeparator(pathRoot), StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Data directory cannot be a drive root.");
        }

        // Reject reparse points on the target directory or any existing ancestor to keep portable writes bounded.
        for (string? cursor = full; !string.IsNullOrEmpty(cursor); cursor = Path.GetDirectoryName(cursor))
        {
            if (ReadAttributes(cursor) is { } attrs &&
                (attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            {
                throw new IOException(cursor);
            }
            if (!string.IsNullOrEmpty(pathRoot) &&
                string.Equals(Path.TrimEndingDirectorySeparator(cursor), Path.TrimEndingDirectorySeparator(pathRoot), StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }
        return full;
    }

    private static void CopyUserDataIfDifferent(string sourceRoot, string targetRoot)
    {
        if (!Directory.Exists(sourceRoot)) return;
        string srcFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceRoot));
        string dstFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetRoot));
        if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase)) return;

        Directory.CreateDirectory(dstFull);

        string srcConfig = Path.Combine(srcFull, "config.json");
        string dstConfig = Path.Combine(dstFull, "config.json");
        if (File.Exists(srcConfig) && !File.Exists(dstConfig))
        {
            File.Copy(srcConfig, dstConfig, overwrite: false);
        }

        foreach (string subDir in new[] { "Configs", "CustomIcons", "plugin-data" })
        {
            string srcSub = Path.Combine(srcFull, subDir);
            if (!Directory.Exists(srcSub)) continue;
            string dstSub = Path.Combine(dstFull, subDir);
            CopyDirectoryNonDestructive(srcSub, dstSub);
        }
    }

    private static void CopyDirectoryNonDestructive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            string dest = Path.Combine(targetDir, name);
            if (!File.Exists(dest))
            {
                File.Copy(file, dest, overwrite: false);
            }
        }
        foreach (string dir in Directory.EnumerateDirectories(sourceDir))
        {
            string name = Path.GetFileName(dir);
            if (ReadAttributes(dir) is { } attrs && (attrs & FileAttributes.ReparsePoint) != 0) continue;
            CopyDirectoryNonDestructive(dir, Path.Combine(targetDir, name));
        }
    }

    // Unknown cache filenames are checked on demand, to keep large caches off the startup path.
    internal static void CheckPortableFile(string path)
    {
        if (_portableRoot == null) return;
        string full = Path.GetFullPath(path);
        string root = Path.TrimEndingDirectorySeparator(_portableRoot);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException(path);
        for (string? parent = Path.GetDirectoryName(full); parent != null; parent = Path.GetDirectoryName(parent))
        {
            if (ReadAttributes(parent) is { } attributes &&
                (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException(parent);
            if (string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)) break;
        }
        VerifyExistingFile(full);
    }

    private static void VerifyExistingFile(string file)
    {
        if (ReadAttributes(file) is not { } attributes) return;
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != 0)
            throw new UnauthorizedAccessException(file);
        using var existing = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
    }

    private static FileAttributes? ReadAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void VerifyWritableDirectory(string directory)
    {
        var attributes = File.GetAttributes(directory);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException(directory);

        string probe = Path.Combine(directory, $".starpie-write-{Guid.NewGuid():N}.tmp");
        using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        stream.WriteByte(0);
    }
}
