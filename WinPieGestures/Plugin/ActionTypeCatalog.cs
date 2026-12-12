using System;
using System.Collections.Generic;
using System.Linq;

namespace WinPieGestures.Plugins;

/// <summary>
/// 主程序动作类型清单的唯一 UI 投影入口。
/// </summary>
internal static class ActionTypeCatalog
{
    private static void AddNative(List<ActionTypeItem> items, string type, string icon, string displayTextKey) =>
        items.Add(new ActionTypeItem { Tag = type, DisplayText = icon + I18n.T(displayTextKey) });

    /// <summary>构建平铺的动作类型列表，用于子动作编辑器。</summary>
    public static List<ActionTypeItem> BuildLocalizedActionTypes(bool includePortal = false) => BuildFlat(includePortal, showIcons: true);

    private static List<ActionTypeItem> BuildFlat(bool includePortal, bool showIcons)
    {
        var items = new List<ActionTypeItem>
        {
            new ActionTypeItem
            {
                Tag = "Hotkey",
                DisplayText = I18n.T("ActionTypeHotkeyShort"),
            },
        };

        AddNative(items, "Launch", showIcons ? "🚀 " : "", "ActionTypeLaunchShort");
        AddNative(items, "WebUrl", showIcons ? "🌐 " : "", "ActionTypeWebUrlShort");
        AddNative(items, "Folder", showIcons ? "📁 " : "", "ActionTypeFolderShort");
        AddNative(items, "Command", showIcons ? "💻 " : "", "ActionTypeCommandShort");
        AddNative(items, "SwitchWindow", showIcons ? "🔢 " : "", "ActionTypeSwitchWindowShort");
        AddNative(items, "Tile", showIcons ? "🔲 " : "", "ActionTypeTileShort");
        AddNative(items, "MoveMonitor", showIcons ? "🖥️ " : "", "ActionTypeMoveMonitorShort");
        AddNative(items, "ToggleTopmost", showIcons ? "📌 " : "", "ActionTypeTopmostShort");
        AddNative(items, "WindowOpacity", showIcons ? "👁️ " : "", "ActionTypeOpacityShort");
        AddNative(items, "Ocr", showIcons ? "📝 " : "", "ActionTypeOcrShort");
        AddNative(items, "ShellTool", showIcons ? "⚡ " : "", "ActionTypeShellToolShort");
        AddNative(items, "System", showIcons ? "⚙️ " : "", "ActionTypeSystemShort");

        if (ShouldShowPluginActionType())
        {
            items.Add(new ActionTypeItem
            {
                Tag = PluginActionBinding.TypeName,
                DisplayText = (showIcons ? "🔌 " : "") + I18n.T("ActionTypePluginShort"),
            });
        }

        items.Add(new ActionTypeItem { Tag = "ActionPanel", DisplayText = I18n.T("ActionPanelTitle") });
        if (includePortal) items.Add(new ActionTypeItem { Tag = "OpenWheel", DisplayText = I18n.T("PortalAction") });
        return items;
    }

    /// <summary>构建聚合动作类型列表，用于主动作/手势动作编辑器。</summary>
    public static List<ActionTypeItem> BuildAggregatedActionTypes(bool includePortal = false)
    {
        var items = new List<ActionTypeItem>
        {
            new ActionTypeItem
            {
                Tag = "Hotkey",
                DisplayText = "⌨️ " + I18n.T("ActionTypeHotkeyShort"),
            },
        };

        AddNative(items, "Launch", "🚀 ", "ActionTypeLaunchShort");
        AddNative(items, "WebUrl", "🌐 ", "ActionTypeWebUrlShort");
        AddNative(items, "Folder", "📁 ", "ActionTypeFolderShort");
        AddNative(items, "Command", "💻 ", "ActionTypeCommandShort");
        AddNative(items, "Ocr", "📝 ", "ActionTypeOcrShort");

        AddNative(items, "WindowManager", "🪟 ", "ActionTypeWindowManagerShort");

        AddNative(items, "ShellTool", "⚡ ", "ActionTypeShellToolShort");
        AddNative(items, "System", "⚙️ ", "ActionTypeSystemShort");

        if (ShouldShowPluginActionType())
        {
            items.Add(new ActionTypeItem
            {
                Tag = PluginActionBinding.TypeName,
                DisplayText = "🔌 " + I18n.T("ActionTypePluginShort"),
            });
        }

        items.Add(new ActionTypeItem { Tag = "ActionPanel", DisplayText = I18n.T("ActionPanelTitle") });
        if (includePortal) items.Add(new ActionTypeItem { Tag = "OpenWheel", DisplayText = I18n.T("PortalAction") });
        return items;
    }

    /// <summary>构建无图标的动作类型列表，供旧的子动作控件绑定使用。</summary>
    public static List<ActionTypeOption> BuildActionTypeOptions(bool includePortal = false)
    {
        return BuildFlat(includePortal, showIcons: false).Select(item => new ActionTypeOption
            { Tag = item.Tag, DisplayText = item.DisplayText }).ToList();
    }

    /// <summary>判断是否应当在动作类型列表中展示「插件动作」选项（当存在已注册动作、已安装插件或登记簿记录时）。</summary>
    public static bool ShouldShowPluginActionType()
    {
        try
        {
            if (PluginActionBinding.BuildPluginActionItems().Count > 0) return true;
            if (PluginHost.InstalledCount > 0) return true;
            if (PluginRegistryStore.SnapshotEntries().Any(entry => !LegacyActionMigration.IsRetired(entry.Id))) return true;
            if (PluginHost.Candidates.Count > 0) return true;
        }
        catch
        {
        }
        return false;
    }

    /// <summary>选择窗口管理聚合项时使用的第一个可用具体动作。</summary>
    public static string? GetPreferredWindowManagerType() =>
        "SwitchWindow";
}
