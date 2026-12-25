using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using WinPieGestures.Plugins;

namespace WinPieGestures;

public enum ActionCatalogCategory
{
    Apps,
    Hotkeys,
    System,
    Control,
    Plugins
}

public sealed record ActionCatalogItem
{
    public const string DragDataFormat = "StarPie.ActionCatalogItem.v1";

    public string Id { get; init; } = "";
    public ActionCatalogCategory Category { get; init; }
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string IconKey { get; init; } = "";
    public BitmapSource? AppIconSource { get; init; }
    public string ActionType { get; init; } = "Hotkey";
    public string Parameter { get; init; } = "";
    public string PluginActionFullId { get; init; } = "";
    public string SourceTag { get; init; } = "";
    public string SearchText { get; init; } = "";

    public ActionItem ToActionItem()
    {
        if (string.Equals(ActionType, PluginActionBinding.TypeName, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(PluginActionFullId))
        {
            var pluginItem = PluginHost.CreateActionItem(PluginActionFullId);
            if (pluginItem != null)
            {
                if (!string.IsNullOrWhiteSpace(Title)) pluginItem.Name = Title;
                if (!string.IsNullOrWhiteSpace(IconKey)) pluginItem.IconKey = IconKey;
                return pluginItem;
            }
        }

        return new ActionItem
        {
            Type = ActionType,
            Name = Title,
            Parameter = Parameter,
            IconKey = IconKey
        };
    }
}

public sealed record ActionCatalogSearchResult(List<ActionCatalogItem> Items, int TotalCount);

/// <summary>
/// 动作素材库数据服务：复用既有 ProgramPickerWindow 完整软件库、ProgramPickerCatalog 补充搜索、
/// SystemPresetList、ShellTools 与 PluginHost，不维护重复动作清单，也不会在初始化时静默扫描磁盘或启动插件系统。
/// </summary>
public static class ActionCatalogService
{
    private static readonly HashSet<string> ControlCategories = new(StringComparer.Ordinal)
    {
        "媒体音效",
        "电源控制"
    };

    private static readonly HashSet<string> ControlKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "VolumeUp", "VolumeDown", "VolumeMute", "PlayPause", "NextTrack", "PrevTrack", "StopMedia",
        "Sleep", "Restart", "Shutdown", "Settings", "ControlPanel"
    };

    private static readonly (string Keys, string LabelZh, string IconKey)[] HotkeyPresets =
    [
        ("Ctrl+C", "复制", "Copy"),
        ("Ctrl+V", "粘贴", "Paste"),
        ("Ctrl+Shift+V", "纯文本粘贴", "Paste"),
        ("Ctrl+X", "剪切", "Cut"),
        ("Ctrl+Z", "撤销", "Undo"),
        ("Ctrl+Y", "重做", "Redo"),
        ("Ctrl+A", "全选", "SelectAll"),
        ("Ctrl+S", "保存", "Save"),
        ("Ctrl+F", "查找", "Search"),
        ("Ctrl+W", "关闭标签", "CloseWindow"),
        ("Ctrl+Shift+T", "恢复标签", "Refresh"),
        ("Alt+Tab", "切换窗口", "TaskView"),
        ("Win+Tab", "任务视图", "TaskView"),
        ("Win+V", "系统剪贴板", "Clipboard")
    ];

    public static void RefreshAppsCache()
    {
        ProgramPickerWindow.ClearLibraryCache();
        ProgramPickerCatalog.ClearCaches();
    }

    public static async Task<ActionCatalogSearchResult> SearchAppsDetailedAsync(
        string query,
        string sourceFilter = "all",
        CancellationToken token = default,
        bool forceRescan = false)
    {
        string filter = string.IsNullOrWhiteSpace(sourceFilter) ? "all" : sourceFilter.Trim().ToLowerInvariant();
        string text = (query ?? "").Trim();
        var library = await ProgramPickerWindow.LoadProgramLibraryAsync(forceRescan, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        int totalMatchingSource = 0;
        var filteredPool = new List<ProgramPickerWindow.ProgramItem>(library.Count);
        foreach (var p in library)
        {
            string src = ClassifyProgramSource(p);
            if (filter == "all" || string.Equals(src, filter, StringComparison.OrdinalIgnoreCase))
            {
                totalMatchingSource++;
                filteredPool.Add(p);
            }
        }

        List<ProgramPickerWindow.ProgramItem> ranked = string.IsNullOrEmpty(text)
            ? filteredPool
                .OrderByDescending(p => p.UsageCount)
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList()
            : filteredPool
                .Select(p => (Item: p, Score: FuzzyMatcher.Score(p, text)))
                .Where(x => x.Score > 0.0)
                .OrderByDescending(x => x.Score)
                .Take(150)
                .Select(x => x.Item)
                .ToList();

        var items = new List<ActionCatalogItem>(ranked.Count);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in ranked)
        {
            token.ThrowIfCancellationRequested();
            if (!seenPaths.Add(p.Path)) continue;
            string subtitle = !string.IsNullOrWhiteSpace(p.FriendlyPath) ? FormatShortPath(p.FriendlyPath) : FormatShortPath(p.Path);
            items.Add(new ActionCatalogItem
            {
                Id = "app:" + p.Path,
                Category = ActionCatalogCategory.Apps,
                Title = p.Name,
                Subtitle = subtitle,
                IconKey = "Launch",
                AppIconSource = p.IconSource,
                ActionType = "Launch",
                Parameter = p.Path,
                SourceTag = ClassifyProgramSource(p),
                SearchText = $"{p.Name} {p.ExeName} {p.Pinyin} {p.PinyinInitials} {p.Path}"
            });
        }

        // 与「软件库选择…」保持一致：输入关键词 ≥ 2 字时补充扫描免安装绿色程序
        if (text.Length >= 2 && (filter == "all" || filter == "portable"))
        {
            var extra = await ProgramPickerCatalog.SearchAsync(text, token).ConfigureAwait(false);
            foreach (var ev in extra)
            {
                token.ThrowIfCancellationRequested();
                if (!seenPaths.Add(ev.FullPath)) continue;
                string name = Path.GetFileNameWithoutExtension(ev.FileName);
                items.Add(new ActionCatalogItem
                {
                    Id = "app:" + ev.FullPath,
                    Category = ActionCatalogCategory.Apps,
                    Title = string.IsNullOrWhiteSpace(name) ? ev.FileName : name,
                    Subtitle = FormatShortPath(ev.FullPath),
                    IconKey = "Launch",
                    AppIconSource = IconHelper.GetIcon(ev.FullPath),
                    ActionType = "Launch",
                    Parameter = ev.FullPath,
                    SourceTag = "portable",
                    SearchText = $"{name} {ev.FullPath}"
                });
            }
        }

        return new ActionCatalogSearchResult(items, totalMatchingSource);
    }

    public static async Task<List<ActionCatalogItem>> SearchAppsAsync(
        string query,
        string sourceFilter = "all",
        CancellationToken token = default)
    {
        var result = await SearchAppsDetailedAsync(query, sourceFilter, token).ConfigureAwait(false);
        return result.Items;
    }

    public static string ClassifyProgramSource(ProgramPickerWindow.ProgramItem item) => item.AppType switch
    {
        "WinStore" or "MSIX" or "System" => "store",
        "Portable" => "portable",
        _ => "desktop"
    };

    public static string ClassifyAppSource(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return "portable";
        string norm = fullPath.Replace('/', '\\');
        if (norm.Contains(@"\Start Menu\", StringComparison.OrdinalIgnoreCase)) return "start";
        if (norm.Contains(@"\Desktop\", StringComparison.OrdinalIgnoreCase)) return "desktop";
        if (norm.Contains(@"\Program Files", StringComparison.OrdinalIgnoreCase) ||
            norm.Contains(@"\Windows\System32", StringComparison.OrdinalIgnoreCase) ||
            norm.Contains(@"\AppData\Local\Programs\", StringComparison.OrdinalIgnoreCase))
            return "start";
        return "portable";
    }

    public static List<ActionCatalogItem> GetHotkeyPresets()
    {
        var list = new List<ActionCatalogItem>(HotkeyPresets.Length);
        foreach (var (keys, label, icon) in HotkeyPresets)
        {
            list.Add(new ActionCatalogItem
            {
                Id = "hk:" + keys,
                Category = ActionCatalogCategory.Hotkeys,
                Title = label,
                Subtitle = keys,
                IconKey = icon,
                ActionType = "Hotkey",
                Parameter = keys,
                SearchText = $"{label} {keys}"
            });
        }
        return list;
    }

    public static ActionCatalogItem? CreateCustomHotkey(string? displayName, string? keys)
    {
        string trimmedKeys = (keys ?? "").Trim();
        if (string.IsNullOrEmpty(trimmedKeys)) return null;
        string name = string.IsNullOrWhiteSpace(displayName) ? trimmedKeys : displayName.Trim();
        return new ActionCatalogItem
        {
            Id = "hk-custom:" + trimmedKeys,
            Category = ActionCatalogCategory.Hotkeys,
            Title = name,
            Subtitle = trimmedKeys,
            IconKey = "Hotkey",
            ActionType = "Hotkey",
            Parameter = trimmedKeys,
            SearchText = $"{name} {trimmedKeys}"
        };
    }

    public static List<ActionCatalogItem> GetSystemFunctionItems()
    {
        var list = new List<ActionCatalogItem>();
        foreach (var preset in SlotViewModel.SystemPresetList)
        {
            if (IsControlPreset(preset)) continue;
            list.Add(new ActionCatalogItem
            {
                Id = "sys:" + preset.Key,
                Category = ActionCatalogCategory.System,
                Title = preset.DefaultName,
                Subtitle = preset.Category,
                IconKey = preset.DefaultIconKey,
                ActionType = "System",
                Parameter = preset.Key,
                SearchText = $"{preset.DefaultName} {preset.DisplayName} {preset.Category} {preset.Key}"
            });
        }

        foreach (var tool in ShellActionPickerWindow.ShellTools)
        {
            list.Add(new ActionCatalogItem
            {
                Id = "shell:" + tool.Verb,
                Category = ActionCatalogCategory.System,
                Title = tool.Title,
                Subtitle = tool.Provider,
                IconKey = tool.DefaultIconKey,
                ActionType = "ShellTool",
                Parameter = tool.Verb,
                SearchText = $"{tool.Title} {tool.Description} {tool.Verb} {tool.Provider}"
            });
        }

        return list;
    }

    public static List<ActionCatalogItem> GetSystemControlItems()
    {
        var list = new List<ActionCatalogItem>();
        foreach (var preset in SlotViewModel.SystemPresetList)
        {
            if (!IsControlPreset(preset)) continue;
            list.Add(new ActionCatalogItem
            {
                Id = "ctl:" + preset.Key,
                Category = ActionCatalogCategory.Control,
                Title = preset.DefaultName,
                Subtitle = preset.Category,
                IconKey = preset.DefaultIconKey,
                ActionType = "System",
                Parameter = preset.Key,
                SearchText = $"{preset.DefaultName} {preset.DisplayName} {preset.Category} {preset.Key}"
            });
        }

        list.Add(new ActionCatalogItem
        {
            Id = "ctl-url:bluetooth",
            Category = ActionCatalogCategory.Control,
            Title = "蓝牙与设备",
            Subtitle = "ms-settings:bluetooth",
            IconKey = "Settings",
            ActionType = "WebUrl",
            Parameter = "ms-settings:bluetooth",
            SearchText = "蓝牙 bluetooth 设备 settings ms-settings:bluetooth"
        });
        list.Add(new ActionCatalogItem
        {
            Id = "ctl-url:display",
            Category = ActionCatalogCategory.Control,
            Title = "显示设置",
            Subtitle = "ms-settings:display",
            IconKey = "Settings",
            ActionType = "WebUrl",
            Parameter = "ms-settings:display",
            SearchText = "显示 display 亮度 缩放 ms-settings:display"
        });

        return list;
    }

    /// <summary>仅在宿主已初始化插件系统时读取已注册动作，绝不静默初始化 PluginHost。</summary>
    public static List<ActionCatalogItem> GetPluginActionItems()
    {
        if (!PluginHost.IsInitialized) return [];
        var regs = PluginHost.GetRegisteredActions();
        var list = new List<ActionCatalogItem>(regs.Count);
        foreach (var reg in regs)
        {
            list.Add(new ActionCatalogItem
            {
                Id = "plugin:" + reg.FullId,
                Category = ActionCatalogCategory.Plugins,
                Title = reg.DisplayName,
                Subtitle = reg.PluginId,
                IconKey = reg.IconKey ?? "Plugin",
                ActionType = PluginActionBinding.TypeName,
                Parameter = "",
                PluginActionFullId = reg.FullId,
                SearchText = $"{reg.DisplayName} {reg.PluginId} {reg.FullId}"
            });
        }
        return list;
    }

    public static List<ActionCatalogItem> FilterItems(IEnumerable<ActionCatalogItem> items, string query)
    {
        string text = (query ?? "").Trim();
        if (text.Length == 0) return items.ToList();
        return items.Where(it =>
            it.SearchText.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            it.Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            it.Parameter.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static bool IsPresentInLayer(WheelProfile? profile, WheelLayer? layer, ActionCatalogItem item)
    {
        if (profile == null || layer == null || item == null) return false;
        if (MatchesAction(profile.CenterAction, item)) return true;
        if (layer.Actions != null)
        {
            foreach (var act in layer.Actions)
            {
                if (MatchesAction(act, item)) return true;
                if (act.SubActions != null && act.SubActions.Any(sub => MatchesAction(sub, item))) return true;
            }
        }
        if (layer.ActiveFixedRings?.Tiers != null)
        {
            foreach (var tier in layer.ActiveFixedRings.Tiers)
            {
                if (tier?.Slots == null) continue;
                if (tier.Slots.Any(slot => slot?.Action != null && MatchesAction(slot.Action, item))) return true;
            }
        }
        return false;
    }

    private static bool MatchesAction(ActionItem? action, ActionCatalogItem item)
    {
        if (action == null) return false;
        if (string.Equals(item.ActionType, PluginActionBinding.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(action.Type, PluginActionBinding.TypeName, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(action.PluginActionRef?.FullId, item.PluginActionFullId, StringComparison.OrdinalIgnoreCase);
        }
        return !string.IsNullOrEmpty(item.Parameter) &&
               string.Equals(action.Type, item.ActionType, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(action.Parameter, item.Parameter, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsControlPreset(SystemPresetItem preset) =>
        ControlKeys.Contains(preset.Key) || ControlCategories.Contains(preset.Category);

    private static string FormatShortPath(string fullPath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(fullPath);
            string file = Path.GetFileName(fullPath);
            if (string.IsNullOrEmpty(dir)) return file;
            string parent = Path.GetFileName(dir.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(parent) ? file : parent + "\\" + file;
        }
        catch
        {
            return fullPath;
        }
    }
}
