using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinPieGestures.Plugins;

/// <summary>一次升级维护只处理登记表中可验证的旧官方包，不发现、不加载、不递归删除。</summary>
internal sealed class RetiredPluginCleanup : IDisposable
{
    // 禁用状态供以后导入旧方案使用；三个摘要允许在清理中途退出后只续删同一批文件。
    private sealed record Receipt(bool Disabled, string Version, string Assembly, string Plugin, string Module);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };
    private readonly Dictionary<string, Receipt> _receipts;
    private readonly Dictionary<string, RetiredPluginFiles> _verified = new(StringComparer.OrdinalIgnoreCase);

    private static string ArchivePath(string registry) => Path.Combine(Path.GetDirectoryName(registry)!, "retired-builtins.v1.json");

    private static Dictionary<string, Receipt> ReadArchive(string registry)
    {
        var receipts = new Dictionary<string, Receipt>(StringComparer.OrdinalIgnoreCase);
        string? text = PluginRegistryStore.ReadCheckedFile(ArchivePath(registry));
        if (text == null) return receipts;
        using var document = JsonDocument.Parse(text);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
        foreach (var item in document.RootElement.EnumerateObject())
        {
            if (!LegacyActionMigration.TryGetRetiredType(item.Name, out _) || item.Value.ValueKind != JsonValueKind.Object ||
                !item.Value.TryGetProperty("disabled", out _) || item.Value.Deserialize<Receipt>(Json) is not
                    { Version.Length: > 0, Assembly.Length: 64, Plugin.Length: 64, Module.Length: 64 } receipt ||
                !receipts.TryAdd(item.Name, receipt)) throw new JsonException();
        }
        return receipts;
    }

    internal static IEnumerable<string> DisabledIds(string registry) =>
        ReadArchive(registry).Where(pair => pair.Value.Disabled).Select(pair => pair.Key);

    private RetiredPluginCleanup() => _receipts = ReadArchive(PluginPaths.RegistryFile);

    internal static void Run()
    {
        try
        {
            string root = Path.GetFullPath(PluginPaths.Root);
            if (!Directory.Exists(root)) return;
            for (var parent = new DirectoryInfo(root); parent != null; parent = parent.Parent)
                if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;

            using var pinnedRoot = RetiredPluginFiles.PinRoot(root);
            string? original = PluginRegistryStore.ReadCheckedFile(PluginPaths.RegistryFile);
            if (original == null || JsonSerializer.Deserialize<PluginRegistryFile>(original, Json) is not
                { RegistryVersion: 1, Entries: { Count: > 0 } entries } || !entries.Any(e => LegacyActionMigration.IsRetired(e.Id))) return;

            using var cleanup = new RetiredPluginCleanup();
            foreach (var entry in entries)
            {
                if (entry is not { Official: true, Source: "OfficialCatalog" or "OfficialOfflinePackage", Id: not null,
                        EntrySha256.Length: 64 } || !string.IsNullOrEmpty(entry.ExternalPath) || string.IsNullOrWhiteSpace(entry.Version) ||
                    !LegacyActionMigration.TryGetRetiredType(entry.Id, out string type) || !Same(entry.Id, entry.InstallPath) ||
                    entries.Any(other => other != entry && SharesDirectory(root, entry.Id, other))) continue;

                try { cleanup.Verify(entry, type); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
                {
                    AppLogger.LogWarn($"[plugin] 保留旧模块 {entry.Id}，未能确认文件或文件正被占用：{ex.GetType().Name}");
                }
            }
            if (cleanup._verified.Count != 0) PluginRegistryStore.CommitRetirement(original, cleanup.RemoveVerifiedFiles);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("[plugin] 旧模块维护未完成，留待下次启动重试", ex);
        }
    }

    private static bool Same(string? x, string? y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);

    private static bool SharesDirectory(string root, string id, PluginRegistryEntry other)
    {
        if (Same(id, other.Id)) return true;
        // 只做字符串规范化，绝不访问其他登记指向的路径。
        string? path = !string.IsNullOrWhiteSpace(other.ExternalPath) ? other.ExternalPath : other.InstallPath;
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full = Path.GetFullPath(path, root);
        string directory = Path.Combine(root, id);
        return Same(full, directory) || full.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private void Verify(PluginRegistryEntry entry, string type)
    {
        string id = entry.Id;
        string assembly = $"StarPie.Plugin.{type}.dll";
        _receipts.TryGetValue(id, out var previous);
        var files = new RetiredPluginFiles(PluginPaths.GetPluginDirectory(id));
        try
        {
            var dll = files.Open(assembly, previous != null, 4 * 1024 * 1024);
            var plugin = files.Open(PluginPaths.ManifestFileName, previous != null, 256 * 1024);
            var module = files.Open("module.manifest.json", previous != null, 256 * 1024);
            string dllHash = dll == null ? previous!.Assembly : Hash(dll);
            string pluginHash = plugin == null ? previous!.Plugin : Hash(plugin);
            string moduleHash = module == null ? previous!.Module : Hash(module);
            if (!Same(dllHash, entry.EntrySha256) || (previous != null && (previous.Version != entry.Version ||
                previous.Assembly != dllHash || previous.Plugin != pluginHash || previous.Module != moduleHash))) return;

            JsonObject Manifest(FileStream stream)
            {
                stream.Position = 0;
                using var reader = new StreamReader(stream, leaveOpen: true);
                var obj = JsonNode.Parse(reader.ReadToEnd())?.AsObject() ?? throw new JsonException();
                if ((int?)obj["schemaVersion"] != 1 || !Same((string?)obj["id"], id) || (string?)obj["version"] != entry.Version ||
                    (string?)obj["assembly"] != assembly || (string?)obj["runtime"] is not (null or "assembly")) throw new JsonException();
                return obj;
            }

            if (plugin != null && (string?)Manifest(plugin)["entryType"] != $"StarPie.Plugin.{type}.{type}Plugin") return;
            if (module != null)
            {
                var manifest = Manifest(module);
                if (!Same((string?)manifest["assemblySha256"], dllHash)) return;
                if (manifest["files"] is JsonNode list)
                {
                    // 新版包还记录 plugin.json 的哈希。清单只作对照，不使用其中的路径打开文件。
                    var byName = list.AsArray().ToDictionary(f => (string?)f?["path"] ?? throw new JsonException(),
                        StringComparer.OrdinalIgnoreCase);
                    if (!byName.TryGetValue(assembly, out var d) || !Same((string?)d?["sha256"], dllHash) ||
                        !byName.TryGetValue(PluginPaths.ManifestFileName, out var p) || !Same((string?)p?["sha256"], pluginHash)) return;
                }
            }
            _receipts[id] = new(!entry.Enabled || previous?.Disabled == true, entry.Version, dllHash, pluginHash, moduleHash);
            _verified.Add(id, files);
        }
        finally
        {
            if (!_verified.ContainsKey(id)) files.Dispose();
        }
    }

    private static string Hash(FileStream stream) => Convert.ToHexString(SHA256.HashData(stream));

    private HashSet<string> RemoveVerifiedFiles()
    {
        PluginRegistryStore.WriteCheckedFile(ArchivePath(PluginPaths.RegistryFile), JsonSerializer.Serialize(_receipts, Json));
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, files) in _verified)
        {
            if (files.TryRemove()) removed.Add(id);
            else AppLogger.LogWarn($"[plugin] 暂时无法清理 {id}，下次启动重试。");
        }
        return removed;
    }

    public void Dispose()
    {
        foreach (var files in _verified.Values) files.Dispose();
    }
}
