using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinPieGestures;
using WinPieGestures.Plugins;

internal static class RetiredPluginCleanupTests
{
    internal static void Run(string root, Action<bool, string> check)
    {
        if (PluginPaths.Root != root || !root.StartsWith(Path.Combine(AppContext.BaseDirectory, "fixtures") + Path.DirectorySeparatorChar))
            throw new InvalidOperationException("Require isolated plugin root");
        const string current = "starpie.plugin.ocr", unknown = "starpie.builtin.other";
        string registry = PluginPaths.RegistryFile, health = PluginPaths.HealthFile;
        string archive = Path.Combine(root, "retired-builtins.v1.json");
        string[] types = ["Command", "Ocr", "Launch", "Folder", "WebUrl", "ShellTool", "System", "Tile", "MoveMonitor", "SwitchWindow", "ToggleTopmost", "WindowOpacity"];
        string Id(string type) => "starpie.builtin." + type.ToLowerInvariant();
        string Folder(string type) => Path.Combine(root, Id(type));
        string Dll(string type) => Path.Combine(Folder(type), $"StarPie.Plugin.{type}.dll");
        string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
        string Snapshot() => Hash(registry) + Hash(health);
        PluginRegistryEntry Make(string type, string? overrideId = null)
        {
            string id = overrideId ?? Id(type), dir = Path.Combine(root, id), assembly = $"StarPie.Plugin.{type}.dll";
            Directory.CreateDirectory(dir);
            string dll = Path.Combine(dir, assembly), plugin = Path.Combine(dir, "plugin.json");
            File.WriteAllText(dll, "Synthetic, not loadable: " + id);
            string sha = Hash(dll);
            var manifest = new { schemaVersion = 1, id, version = "1.0.1", assembly, entryType = $"StarPie.Plugin.{type}.{type}Plugin" };
            File.WriteAllText(plugin, JsonSerializer.Serialize(manifest));
            var module = JsonSerializer.SerializeToNode(new { schemaVersion = 1, id, manifest.version, assembly, assemblySha256 = sha })!;
            if (type != "Command")
            {
                module["runtime"] = "assembly";
                module["files"] = JsonSerializer.SerializeToNode(new[] { dll, plugin }.Select(file =>
                    new { path = Path.GetFileName(file), sha256 = Hash(file), size = new FileInfo(file).Length }));
            }
            File.WriteAllText(Path.Combine(dir, "module.manifest.json"), module.ToJsonString());
            var entry = new PluginRegistryEntry { Id = id, InstallPath = id, Official = true, Version = manifest.version, EntrySha256 = sha,
                Source = type == "Ocr" ? "OfficialOfflinePackage" : "OfficialCatalog", Enabled = type is not ("Command" or "Ocr") || id == current };
            PluginRegistryStore.UpsertEntry(entry);
            return entry;
        }
        void ExpectSkip(string type, Action<PluginRegistryEntry> arrange, string label)
        {
            var entry = Make(type);
            arrange(entry);
            PluginRegistryStore.UpsertEntry(entry);
            string before = Hash(registry);
            RetiredPluginCleanup.Run();
            check(File.Exists(Dll(type)) && Hash(registry) == before && !File.Exists(archive), label);
        }
        ExpectSkip("Command", e => e.ExternalPath = Dll("Command"), "external registration");
        ExpectSkip("Command", e => e.InstallPath = "../" + e.Id, "noncanonical registration");
        ExpectSkip("Command", e => e.Official = false, "not official");
        ExpectSkip("Command", e => e.Source = "ScanDirectory", "not managed by official installer");
        ExpectSkip("Command", e => e.Version = "2.0", "wrong version");
        ExpectSkip("Command", e => e.EntrySha256 = new string('a', 64), "wrong entry hash");
        ExpectSkip("Command", _ => File.AppendAllText(Dll("Command"), "changed"), "changed file");
        ExpectSkip("Command", _ => File.WriteAllText(Path.Combine(Folder("Command"), "plugin.json"), "{}"), "foreign manifest");
        ExpectSkip("Command", _ => File.WriteAllText(Path.Combine(Folder("Command"), "module.manifest.json"), "{"), "broken module manifest");
        var shared = Make("Command");
        var conflict = JsonNode.Parse(File.ReadAllText(registry))!;
        var recordsWithConflict = conflict["entries"]!.AsArray();
        recordsWithConflict.Add(JsonSerializer.SerializeToNode(new { id = shared.Id.ToUpperInvariant(), enabled = false }));
        File.WriteAllText(registry, conflict.ToJsonString());
        RetiredPluginCleanup.Run();
        check(File.Exists(Dll("Command")) && !File.Exists(archive), "duplicate id even with different casing");
        recordsWithConflict[^1] = JsonSerializer.SerializeToNode(new { id = "example.other", installPath = "./" + shared.Id });
        File.WriteAllText(registry, conflict.ToJsonString());
        RetiredPluginCleanup.Run();
        check(File.Exists(Dll("Command")) && !File.Exists(archive), "another registration in same directory");
        recordsWithConflict[^1] = JsonSerializer.SerializeToNode(new { id = "example.link", externalPath = Dll("Command") });
        File.WriteAllText(registry, conflict.ToJsonString());
        RetiredPluginCleanup.Run();
        check(File.Exists(Dll("Command")) && !File.Exists(archive), "external registration pointing inside package");
        ExpectSkip("Command", e => e.Source = "DeveloperPath", "developer path");
        ExpectSkip("Launch", _ => File.AppendAllText(Path.Combine(Folder("Launch"), "plugin.json"), " "), "modified manifest hash");
        foreach (var type in types) Make(type);
        Make("Ocr", current);
        Make("Other", unknown);
        string command = Id("Command"), ocr = Id("Ocr");
        Directory.CreateDirectory(Path.Combine(Folder("Command"), "data"));
        string data = Path.Combine(Folder("Command"), "data", "custom.txt"), extra = Path.Combine(Folder("Command"), "other.dll");
        string settings = Path.Combine(Folder("Ocr"), "settings.json");
        Directory.CreateDirectory(Path.Combine(Folder("System"), "data"));
        string scan = Path.Combine(PluginPaths.ScanRoot, command, "StarPie.Plugin.Command.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(scan)!);
        foreach (string path in new[] { data, extra, settings, scan }) File.WriteAllText(path, "keep");
        PluginRegistryStore.MutateHealthFile(h =>
        {
            h.ConsecutiveStartupFailures = 1;
            h.LastStartupPluginSet = [current, ocr, command];
            foreach (string id in h.LastStartupPluginSet) h.Plugins[id] = new() { LoadCount = 5 };
        });
        var disk = JsonNode.Parse(File.ReadAllText(registry))!;
        disk["entries"]!.AsArray().Single(x => (string?)x!["id"] == current)!["future"] = 42;
        File.WriteAllText(registry, disk.ToJsonString());
        string original = Snapshot();
        using (File.Open(health, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) RetiredPluginCleanup.Run();
        check(Snapshot() == original && types.All(t => File.Exists(Dll(t))), "health inaccessible, nothing removed");
        File.WriteAllText(archive, "[]");
        RetiredPluginCleanup.Run();
        check(Snapshot() == original && types.All(t => File.Exists(Dll(t))), "invalid receipts, nothing removed");
        ActionItem Migrate(string type, bool migrated = false, string? path = null)
        {
            var cfg = new AppConfig { NativeActionsMigrated = migrated, CancelAction = new() { Type = type, Parameter = "example" } };
            LegacyActionMigration.Upgrade(cfg, path ?? registry);
            return cfg.CancelAction;
        }
        check(Migrate("Launch").Type == "None", "malformed preferences fail closed");
        File.WriteAllText(archive, "{}");
        using (File.Open(archive, FileMode.Open, FileAccess.Read, FileShare.Read)) RetiredPluginCleanup.Run();
        check(Snapshot() == original && types.All(t => File.Exists(Dll(t))), "archive replacement blocked, nothing removed");
        using (File.Open(Dll("Launch"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(registry, FileMode.Open, FileAccess.Read, FileShare.Read)) RetiredPluginCleanup.Run();
        check(File.Exists(Dll("Launch")) && !File.Exists(Dll("Ocr")) && Hash(registry) + Hash(health) != original &&
            PluginRegistryStore.FindEntry(ocr) != null, "locked DLL skipped, registry replacement failure still retryable");
        check(File.ReadAllText(archive).Contains(command) && Migrate("Command").Type == "None", "archive committed before deleting payload");
        // 中断后同路径被替换：即使 DLL 同名也不能用旧凭据清理新文件。
        File.WriteAllText(Dll("Ocr"), "replacement");
        RetiredPluginCleanup.Run();
        check(File.ReadAllText(Dll("Ocr")) == "replacement" && PluginRegistryStore.FindEntry(ocr) != null,
            "retry must not delete replaced files");
        File.WriteAllText(Dll("Ocr"), "Synthetic, not loadable: " + ocr);
        RetiredPluginCleanup.Run();
        foreach (var type in types)
        {
            check(!File.Exists(Dll(type)) && !File.Exists(Path.Combine(Folder(type), "plugin.json")) &&
                !File.Exists(Path.Combine(Folder(type), "module.manifest.json")) && PluginRegistryStore.FindEntry(Id(type)) == null,
                "retired payload and cached registry: " + type);
            if (type is not ("Ocr" or "Command")) check(!Directory.Exists(Folder(type)), "empty directory removed: " + type);
        }
        check(new[] { data, extra, settings, scan }.All(path => File.ReadAllText(path) == "keep"), "private, unknown, scan files untouched");
        check(File.Exists(Path.Combine(root, current, "StarPie.Plugin.Ocr.dll")) && File.Exists(Path.Combine(root, unknown, "StarPie.Plugin.Other.dll")),
            "new OCR and unlisted ID remain");
        var records = JsonNode.Parse(File.ReadAllText(registry))!["entries"]!.AsArray();
        check(records.Count == 2 && records.Any(e => (int?)e!["future"] == 42) && PluginRegistryStore.FindEntry(current)?.Enabled == true, "unrelated registration retained");
        var healthDisk = JsonNode.Parse(File.ReadAllText(health))!;
        check(PluginRegistryStore.Health.LastStartupPluginSet.SequenceEqual([current]) && PluginRegistryStore.Health.Plugins.Keys.SequenceEqual([current]) &&
            (int?)healthDisk["consecutiveStartupFailures"] == 1 && (int?)healthDisk["plugins"]?[current]?["loadCount"] == 5 &&
            healthDisk["plugins"]!.AsObject().Count == 1 && healthDisk["lastStartupPluginSet"]!.AsArray().Count == 1, "selective health cleanup");
        check(Migrate("Command").Type == "None" && Migrate("ScreenOcr", true).Type == "None" && Migrate("Launch").Type == "Launch", "replayed old preferences after retirement");
        check(Migrate("Command", true).Type == "Command" && Migrate("Command", path: Path.Combine(root, "another-profile", "registry.json")).Type == "Command", "reconfigured and separate profile unaffected");
        check(Migrate("Command", path: Path.Combine(root, "missing-registry.json")).Type == "None", "archive independent of registry");
        string after = Snapshot() + Hash(archive);
        RetiredPluginCleanup.Run();
        check(after == Snapshot() + Hash(archive), "repeated startup idempotent");
        check(!PluginHost.IsInitialized, "cleanup never initializes the runtime");

        // 单独验证应用使用的调度入口。关闭插件总开关，不能扫描、激活或预加载任何包。
        Make("Tile");
        ConfigManager.CurrentConfig = new AppConfig { Plugins = new() { EnablePluginSystem = false } };
        PluginHost.Initialize();
        void Startup() => PluginHost.CleanupRetiredPluginsAsync().GetAwaiter().GetResult();
        Startup();
        check(File.Exists(Dll("Tile")), "no cleanup before config migration");
        ConfigManager.CurrentConfig.NativeActionsMigrated = true;
        PluginHost.HeadlessMode = true;
        Startup();
        check(File.Exists(Dll("Tile")), "no cleanup during diagnostics");
        PluginHost.HeadlessMode = false;
        PluginRegistryStore.MutateHealthFile(h => h.SafeModeUntil = DateTimeOffset.Now.AddHours(1).ToString("O"));
        Startup();
        check(File.Exists(Dll("Tile")), "safe mode blocks retirement even when plugins are disabled");
        PluginRegistryStore.MutateHealthFile(h => h.SafeModeUntil = null);
        Startup();
        check(!File.Exists(Dll("Tile")) && !PluginRegistryStore.HasRetiredEntries(), "normal startup cleans with the plugin system disabled");
    }
}
