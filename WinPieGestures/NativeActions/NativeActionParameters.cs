using StarPie.Plugin;

namespace WinPieGestures;

/// <summary>只读当前动作所需字段。显式空值不能被旧字段覆盖，读取不改写配置。</summary>
internal static class NativeActionParameters
{
    internal const string ModeKey = "launchMode";

    // 队列快照通常已使用 OrdinalIgnoreCase。直接反序列化的旧字典按原投影规则取最后一个同名键。
    private static string? Read(ActionItem item, string key, string? fallback)
    {
        if (item.ExtensionData is not { Count: > 0 } extra) return fallback;
        if (extra.Comparer == StringComparer.OrdinalIgnoreCase)
            return extra.TryGetValue(key, out var value) ? value ?? "" : fallback;
        foreach (var pair in extra)
            if (string.Equals(key, pair.Key, StringComparison.OrdinalIgnoreCase)) fallback = pair.Value ?? "";
        return fallback;
    }

    internal static string Value(ActionItem item, string type, bool privateInput)
    {
        // 面板热键只允许调用者提交的单组组合键，不能被历史扩展值替换。文本始终逐字保留。
        if (type == "Hotkey")
            return !privateInput && item.ExtensionData?.TryGetValue("hotkey", out var hotkey) == true
                ? hotkey ?? "" : item.Parameter ?? "";
        if (type == "Text") return item.Parameter ?? "";
        string value = Read(item, nameof(item.Parameter), item.Parameter) ?? "";
        if (type == "Tile" && string.IsNullOrWhiteSpace(value) &&
            string.Equals(item.Type?.Trim(), "TileRestore", StringComparison.OrdinalIgnoreCase)) return WindowTiler.RestoreParam;
        return value;
    }

    internal static string Arguments(ActionItem item) => Read(item, nameof(item.Arguments), item.Arguments) ?? "";
    internal static string Terminal(ActionItem item) => Read(item, nameof(item.CommandTerminal), item.CommandTerminal) ?? "";
    internal static string Browser(ActionItem item) => Read(item, nameof(item.BrowserChoice), item.BrowserChoice) ?? "";
    internal static string BrowserPath(ActionItem item) => Read(item, nameof(item.BrowserPath), item.BrowserPath) ?? "";

    internal static bool PassSelectedFiles(ActionItem item)
    {
        if (Read(item, nameof(item.PassSelectedFiles), null) is { } raw)
            return bool.TryParse(raw, out bool enabled) && enabled;
        return item.PassSelectedFiles;
    }

    internal static bool TryGetMode(ActionItem item, string type, out ProcessLaunchMode mode)
    {
        mode = ProcessLaunchMode.Default;
        if (Read(item, ModeKey, null) is { } raw)
        {
            // 不接受数字、空值和未知模式，避免错误配置静默回退到更高权限。
            if (raw == nameof(ProcessLaunchMode.Administrator)) mode = ProcessLaunchMode.Administrator;
            else if (raw == nameof(ProcessLaunchMode.StandardUser)) mode = ProcessLaunchMode.StandardUser;
            else if (raw != nameof(ProcessLaunchMode.Default)) return false;
        }
        else if (type == "Launch")
        {
            var legacy = Read(item, nameof(item.RunAsStandardUser), null);
            if (legacy == null ? item.RunAsStandardUser : bool.TryParse(legacy, out bool standard) && standard)
                mode = ProcessLaunchMode.StandardUser;
        }
        return true;
    }
}
