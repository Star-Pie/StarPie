using StarPie.Plugin;

namespace WinPieGestures.Plugins;

/// <summary>旧配置和旧 SDK 的固定兼容目标，不根据插件清单注册原生动作类型。</summary>
internal static class LegacyOcrBinding
{
    internal const string PluginId = "starpie.plugin.ocr";
    internal const string ContributionId = "recognize";

    internal static bool IsCurrent(ActionItem item) => item.Type == PluginApi.ActionTypeName &&
        item.PluginActionRef is { } reference && string.Equals(reference.PluginId, PluginId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(reference.ContributionId, ContributionId, StringComparison.OrdinalIgnoreCase);

    internal static bool IsLegacyType(string? type) =>
        string.Equals(type?.Trim(), "Ocr", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(type?.Trim(), "ScreenOcr", StringComparison.OrdinalIgnoreCase);

    internal static bool IsShellVerb(string? verb) => IsLegacyType(verb) ||
        string.Equals(verb?.Trim(), "StarPie.Builtin.ScreenOCR", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(verb?.Trim(), "builtin_ocr", StringComparison.OrdinalIgnoreCase);

    internal static void Bind(ActionItem item)
    {
        item.Type = PluginApi.ActionTypeName;
        item.PluginActionRef = new PluginActionRef { PluginId = PluginId, ContributionId = ContributionId };
        if (string.IsNullOrEmpty(item.IconKey)) item.IconKey = "Screenshot";
    }

    // SDK 调用可能处于 UI 线程或另一插件的租约中。只排队，随后由 PluginHost 校验启用状态并惰性加载。
    internal static void Enqueue()
    {
        var item = new ActionItem { Name = "OCR" };
        Bind(item);
        ActionExecutor.EnqueueAction(item);
    }
}
