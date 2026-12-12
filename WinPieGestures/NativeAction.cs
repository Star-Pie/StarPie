using System.Globalization;
using StarPie.Plugin;
using WinPieGestures.Plugins;

namespace WinPieGestures;

/// <summary>原生动作在队列消费端准备参数；不加载插件，也不持有插件实例或租约。</summary>
internal readonly record struct NativeAction(string Type, string Parameter, ProcessLaunchMode Mode,
    string Arguments, string Terminal, string Browser, string BrowserPath)
{
    internal const int MaxSlot = 20;
    internal const string ModeKey = "launchMode";

    internal static string? CanonicalType(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "launch" => "Launch",
        "folder" or "openfolder" => "Folder",
        "weburl" or "url" => "WebUrl",
        "command" => "Command",
        "shelltool" => "ShellTool",
        "system" => "System",
        "ocr" or "screenocr" => "Ocr",
        "tile" or "tilerestore" => "Tile",
        "switchwindow" => "SwitchWindow",
        "movemonitor" => "MoveMonitor",
        "toggletopmost" => "ToggleTopmost",
        "windowopacity" => "WindowOpacity",
        _ => null,
    };

    internal static bool TryPrepare(ActionItem item, out NativeAction prepared)
    {
        prepared = default;
        string? type = CanonicalType(item.Type);
        if (type == null) return false;
        var fields = ActionParameterProjection.Project(item);
        string value = fields[HostActionFields.Parameter];
        if (string.Equals(item.Type?.Trim(), "TileRestore", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(value))
            value = WindowTiler.RestoreParam;
        if (type is not ("Ocr" or "ToggleTopmost" or "MoveMonitor") && string.IsNullOrWhiteSpace(value)) return false;

        if (value.Length > PluginApi.MaxParameterValueLength) return false;
        if (type == "Launch" && fields[HostActionFields.Arguments].Length > PluginApi.MaxParameterValueLength) return false;
        if (type == "Command" && fields[HostActionFields.CommandTerminal] is { Length: > 0 } terminal &&
            !NativeActionFields.Terminals.Any(option => option.Id == terminal)) return false;
        if (type == "WebUrl" && (fields[HostActionFields.BrowserChoice] is not ("" or "Default" or "Chrome" or "Edge" or "Firefox" or "Custom") ||
            fields[HostActionFields.BrowserPath].Length > PluginApi.MaxParameterValueLength)) return false;
        if (type == "Tile" && value is not (WindowTiler.RestoreParam or WindowTiler.CycleParam or WindowTiler.CycleBackParam) && !WindowTiler.IsValidLayout(value)) return false;
        var mode = ProcessLaunchMode.Default;
        if (type is "Launch" or "Command" or "ShellTool")
        {
            // 已保存的新权限值必须精确匹配；不允许数字枚举或损坏的值回退到更高权限。
            if (fields.TryGetValue(ModeKey, out string? raw))
            {
                if (raw is not (nameof(ProcessLaunchMode.Default) or nameof(ProcessLaunchMode.StandardUser) or
                    nameof(ProcessLaunchMode.Administrator))) return false;
                mode = Enum.Parse<ProcessLaunchMode>(raw);
            }
            else if (type == "Launch" && bool.TryParse(fields[HostActionFields.RunAsStandardUser], out bool standard) && standard)
                mode = ProcessLaunchMode.StandardUser;
            if (type == "ShellTool" && mode != ProcessLaunchMode.Default && !ActionExecutor.SupportsShellToolLaunchMode(value.Trim()))
                return false;
        }
        if (type == "System" && !SlotViewModel.SystemPresets.ContainsKey(value) && !LegacyQuickSearchBinding.IsSearchPreset(value)) return false;
        if (type == "SwitchWindow" && (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot) || slot is < 1 or > MaxSlot)) return false;
        if (type == "WindowOpacity" && (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double opacity) ||
            !double.IsFinite(opacity) || opacity < WindowTiler.MinOpacityPercent || opacity > WindowTiler.MaxOpacityPercent)) return false;
        string browser = fields[HostActionFields.BrowserChoice];
        if (type == "WebUrl" && browser.Trim().Equals("Custom", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(fields[HostActionFields.BrowserPath])) return false;
        prepared = new(type, value, mode, fields[HostActionFields.Arguments], fields[HostActionFields.CommandTerminal],
            browser, fields[HostActionFields.BrowserPath]);
        return true;
    }

    internal bool Execute(string? monitor, bool privateInput)
    {
        switch (Type)
        {
            case "Launch": return ActionExecutor.ExecuteLaunchWithMode(Parameter, Arguments, Mode, targetMonitor: monitor);
            case "Command": return ActionExecutor.ExecuteCommandWithMode(Parameter, Mode, Terminal);
            case "ShellTool": return ActionExecutor.ExecuteShellToolWithMode(Parameter, Mode);
            case "Folder": ActionExecutor.ExecuteFolder(Parameter); break;
            case "WebUrl": ActionExecutor.ExecuteWebUrl(Parameter, Browser, BrowserPath, privateInput); break;
            case "System": return ActionExecutor.ExecuteSystem(Parameter);
            case "Ocr": OcrManager.StartCaptureAndRecognize(); break;
            case "Tile": WindowTiler.ExecuteTile(Parameter); break;
            case "ToggleTopmost": WindowTiler.ToggleWindowTopmost(""); break;
            case "MoveMonitor": WindowTiler.MoveWindowToNextMonitor(); break;
            case "WindowOpacity": WindowTiler.SetWindowOpacity(Parameter); break;
            case "SwitchWindow": ActionExecutor.ExecuteSwitchWindow(Parameter); break;
            default: return false;
        }
        return true;
    }
}
