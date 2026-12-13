using System.Globalization;
using StarPie.Plugin;

namespace WinPieGestures;

/// <summary>编辑时和队列消费时共用的无副作用校验。热键解析与私有输入约束由输入模块负责。</summary>
internal static class NativeActionValidator
{
    internal const int MaxSlot = 20;

    internal static bool IsValid(ActionItem item, bool privateInput = false)
    {
        string? type = NativeActionTypes.CanonicalType(item.Type);
        return type != null && TryValidate(item, type, NativeActionParameters.Value(item, type, privateInput), out _);
    }

    internal static bool TryValidate(ActionItem item, string type, string value, out ProcessLaunchMode mode)
    {
        mode = ProcessLaunchMode.Default;
        if (type == "Text") return value.Length != 0;
        if (type == "Hotkey") return !string.IsNullOrWhiteSpace(value);
        if (type is not ("Ocr" or "ToggleTopmost" or "MoveMonitor") && string.IsNullOrWhiteSpace(value)) return false;
        if (value.Length > PluginApi.MaxParameterValueLength) return false;
        if (type is "Launch" or "Command" or "ShellTool")
        {
            if (!NativeActionParameters.TryGetMode(item, type, out mode)) return false;
            if (type == "Launch") return NativeActionParameters.Arguments(item).Length <= PluginApi.MaxParameterValueLength;
            if (type == "ShellTool") return mode == ProcessLaunchMode.Default || ShellActions.SupportsShellToolLaunchMode(value.Trim());
            var terminal = NativeActionParameters.Terminal(item);
            if (terminal.Length == 0) return true;
            foreach (var option in NativeActionFields.Terminals)
                if (option.Id == terminal) return true;
            return false;
        }
        if (type == "WebUrl")
        {
            string browser = NativeActionParameters.Browser(item);
            string path = NativeActionParameters.BrowserPath(item);
            return browser is "" or "Default" or "Chrome" or "Edge" or "Firefox" or "Custom" &&
                path.Length <= PluginApi.MaxParameterValueLength && (browser != "Custom" || !string.IsNullOrWhiteSpace(path));
        }
        return type switch
        {
            "Tile" => value is WindowTiler.RestoreParam or WindowTiler.CycleParam or WindowTiler.CycleBackParam || WindowTiler.IsValidLayout(value),
            "System" => SlotViewModel.SystemPresets.ContainsKey(value) || LegacyActionMigration.IsQuickSearchPreset(value),
            "SwitchWindow" => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot) && slot is >= 1 and <= MaxSlot,
            "WindowOpacity" => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double opacity) &&
                double.IsFinite(opacity) && opacity is >= WindowTiler.MinOpacityPercent and <= WindowTiler.MaxOpacityPercent,
            "Folder" or "Ocr" or "ToggleTopmost" or "MoveMonitor" => true,
            _ => false,
        };
    }
}
