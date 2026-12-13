using System.IO;
using System.Text.Json;
using StarPie.Plugin;
using WinPieGestures.Plugins;

namespace WinPieGestures;

/// <summary>只有明确列出的旧模块可以迁移配置或清理文件。插件清单不能扩展这张表。</summary>
internal static class LegacyActionMigration
{
    private const string Prefix = PluginPaths.RetiredBuiltinPrefix;
    private static readonly Dictionary<string, string> Retired = new(StringComparer.OrdinalIgnoreCase)
    {
        [Prefix + "launch"] = "Launch", [Prefix + "folder"] = "Folder", [Prefix + "weburl"] = "WebUrl",
        [Prefix + "command"] = "Command", [Prefix + "shelltool"] = "ShellTool", [Prefix + "system"] = "System",
        [Prefix + "ocr"] = "Ocr", [Prefix + "tile"] = "Tile", [Prefix + "movemonitor"] = "MoveMonitor",
        [Prefix + "switchwindow"] = "SwitchWindow", [Prefix + "toggletopmost"] = "ToggleTopmost",
        [Prefix + "windowopacity"] = "WindowOpacity",
    };

    internal static bool IsQuickSearchPreset(string? preset) => preset?.Trim().ToLowerInvariant() is
        "quicksearch" or "quickfinder" or "nativesearch" or "文件秒搜" or "快速秒搜" or "原生秒搜";

    internal static bool IsRetired(string? id) => id != null && Retired.ContainsKey(id.Trim());

    internal static bool TryGetRetiredType(string id, out string type) => Retired.TryGetValue(id, out type!);

    // 配置早于 PluginHost 初始化。只读旧偏好，不初始化插件、不移动目录、不触发损坏恢复写盘。
    private static HashSet<string> DisabledTypes(string path)
    {
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // 先读登记、后读存档：与清理时先存档、后注销的顺序相反，避免跨过两次替换漏读禁用项。
            if (PluginRegistryStore.ReadCheckedFile(path) is string text)
            {
                var file = JsonSerializer.Deserialize<PluginRegistryFile>(text,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                foreach (var entry in file?.Entries ?? [])
                    if (entry is { Enabled: false, Id: not null } && Retired.TryGetValue(entry.Id, out string? type)) disabled.Add(type);
            }
            foreach (var id in RetiredPluginCleanup.DisabledIds(path))
                if (Retired.TryGetValue(id, out string? type)) disabled.Add(type);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 未知的禁用状态不能当成用户已允许执行。
            disabled.UnionWith(Retired.Values);
            AppLogger.LogWarn($"[migration] Cannot read previous action preferences ({ex.GetType().Name}).");
        }
        return disabled;
    }

    internal static void Upgrade(AppConfig config, string? registryPath = null)
    {
        // OCR 独立迁移晚于第一轮原生动作回迁。即使标志已写入，仍应转换旧的 OCR 入口；
        // 对已迁移的普通配置不读取登记表，也不重新应用旧模块禁用状态。
        bool migrateNative = !config.NativeActionsMigrated;
        HashSet<string>? disabled = null;
        bool WasDisabled(string type) => (disabled ??= DisabledTypes(registryPath ??
            PluginPaths.RegistryForMigration(config.Plugins?.PortableMode == true))).Contains(type);
        foreach (var profile in config.Profiles ?? [])
        {
            if (profile == null) continue;
            VisitAll(profile.Actions); Visit(profile.CenterAction);
            foreach (var layer in profile.Layers ?? [])
            {
                if (layer == null) continue;
                VisitAll(layer.Actions); Visit(layer.CenterAction);
                if (layer.SectorCountSnapshots != null)
                    foreach (var snapshot in layer.SectorCountSnapshots.Values) VisitAll(snapshot);
                VisitAll(layer.FixedRings?.StoredActions());
            }
        }
        Visit(config.CancelAction);
        foreach (var mapping in config.GestureMappings ?? []) Visit(mapping?.Action);
        foreach (var panel in config.ActionPanels ?? []) VisitAll(panel?.Keys);
        config.NativeActionsMigrated = true;

        void VisitAll(IEnumerable<ActionItem?>? actions)
        {
            if (actions != null) foreach (var item in actions) Visit(item);
        }
        void Visit(ActionItem? item)
        {
            if (item == null) return;
            VisitAll(item.SubActions);
            bool ocr = LegacyOcrBinding.IsLegacyType(item.Type);
            string? type = ocr ? "Ocr" : NativeActionTypes.CanonicalType(item.Type);
            if (item.Type == PluginApi.ActionTypeName && item.PluginActionRef is { IsValid: true } reference)
            {
                if (!Retired.TryGetValue(reference.PluginId, out type) ||
                    !type.Equals(reference.ContributionId, StringComparison.OrdinalIgnoreCase)) return;
            }
            bool shellOcr = type == "ShellTool" && LegacyOcrBinding.IsShellVerb(NativeActionParameters.Value(item, type, false));
            if (type == "Ocr" || shellOcr)
            {
                // 显式权限原本不支持 OCR 动词。无效或受限的旧绑定不能升级成可执行的截图操作。
                bool blocked = WasDisabled("Ocr") || (shellOcr && (WasDisabled("ShellTool") ||
                    !NativeActionParameters.TryGetMode(item, "ShellTool", out var mode) || mode != ProcessLaunchMode.Default));
                LegacyOcrBinding.Bind(item);
                if (blocked) Suspend(item, "Ocr");
                return;
            }
            if (!migrateNative) return;
            // 只处理曾经拆分的其余模块，不能改写其他动作的扩展字段。
            if (type == null || !Retired.ContainsValue(type)) return;
            if (item.Type == PluginApi.ActionTypeName) item.PluginActionRef = null;
            // 旧动作面板优先写扩展字段。还原为主编辑器使用的字段，避免旧值覆盖日后的编辑。
            if (item.ExtensionData is { Count: > 0 } extra)
            {
                var values = ActionParameterProjection.Project(item);
                item.Parameter = values[HostActionFields.Parameter];
                item.Arguments = values[HostActionFields.Arguments];
                item.CommandTerminal = values[HostActionFields.CommandTerminal];
                item.BrowserChoice = values[HostActionFields.BrowserChoice];
                item.BrowserPath = values[HostActionFields.BrowserPath];
                if (bool.TryParse(values[HostActionFields.RunAsStandardUser], out bool standard)) item.RunAsStandardUser = standard;
                foreach (string key in extra.Keys.Where(k => HostActionFields.All.Contains(k, StringComparer.OrdinalIgnoreCase)).ToArray())
                    extra.Remove(key);
            }
            if (string.Equals(item.Type?.Trim(), "TileRestore", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(item.Parameter))
                item.Parameter = WindowTiler.RestoreParam;
            item.Type = type;
            if (WasDisabled(type)) Suspend(item, type);
        }

        static void Suspend(ActionItem item, string type)
        {
            // None 阻止应用专属轮盘误回退到同方向全局动作。
            item.Extras ??= new();
            item.Extras.TryAdd("SuspendedNativeType", JsonSerializer.SerializeToElement(type));
            item.Type = "None";
        }
    }
}
