using System.IO;
using System.Text.Json;
using StarPie.Plugin;
using WinPieGestures.Plugins;

namespace WinPieGestures;

/// <summary>只在读取旧数据及排除已退役的安装包时识别旧身份。插件清单不能扩展这张表。</summary>
internal static class LegacyActionMigration
{
    internal const string OldOcrVerb = "StarPie.Builtin.ScreenOCR";
    private const string Prefix = "starpie.builtin.";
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

    // 配置早于 PluginHost 初始化。只读旧偏好，不初始化插件、不移动目录、不触发损坏恢复写盘。
    private static HashSet<string> DisabledTypes(string path)
    {
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return disabled;
            var file = JsonSerializer.Deserialize<PluginRegistryFile>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            foreach (var entry in file?.Entries ?? [])
                if (entry is { Enabled: false, Id: not null } && Retired.TryGetValue(entry.Id, out string? type)) disabled.Add(type);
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
        if (config.NativeActionsMigrated) return;
        var disabled = DisabledTypes(registryPath ?? PluginPaths.RegistryForMigration(config.Plugins?.PortableMode == true));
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
            string? type = NativeActionTypes.CanonicalType(item.Type);
            if (item.Type == PluginApi.ActionTypeName && item.PluginActionRef is { IsValid: true } reference)
            {
                if (!Retired.TryGetValue(reference.PluginId, out type) ||
                    !type.Equals(reference.ContributionId, StringComparison.OrdinalIgnoreCase)) return;
                item.PluginActionRef = null;
            }
            // 原生动作清单还含快捷键和文本；只处理曾经拆分的十二个模块，不能改写其他动作的扩展字段。
            if (type == null || !Retired.ContainsValue(type)) return;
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
            if (type == "ShellTool" && item.Parameter == OldOcrVerb) item.Parameter = "builtin_ocr";
            item.Type = type;
            if (disabled.Contains(type))
            {
                // None 沿用已有的显式禁用语义，防止应用轮盘回退到同方向的全局动作。
                item.Extras ??= new();
                item.Extras.TryAdd("SuspendedNativeType", JsonSerializer.SerializeToElement(type));
                item.Type = "None";
            }
        }
    }
}
