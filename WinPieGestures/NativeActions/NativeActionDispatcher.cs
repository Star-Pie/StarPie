using System.Windows.Input;
using StarPie.Plugin;

namespace WinPieGestures;

internal enum NativeActionResult { Completed, InvalidParameters, Failed }

/// <summary>唯一的原生动作执行分派点。由队列完成目标复核，执行模块不反调队列。</summary>
internal static class NativeActionDispatcher
{
    // 在校验后、任何实际副作用前截获，便于对轮盘和面板使用同一套无输入回归。
    internal delegate bool ExecutionProbe(string type, string parameter, ProcessLaunchMode mode, string? monitor, bool privateInput);
    internal static ExecutionProbe? ExecutionOverride { get; set; }

    internal static NativeActionResult Dispatch(ActionItem item, string? monitor, bool privateInput)
        => Dispatch(item, monitor, privateInput, ModifierKeys.None);

    internal static NativeActionResult Dispatch(ActionItem item, string? monitor, bool privateInput, ModifierKeys triggerModifiers)
    {
        string? type = NativeActionTypes.CanonicalType(item.Type);
        if (type == null) return NativeActionResult.InvalidParameters;
        string value = NativeActionParameters.Value(item, type, privateInput);
        // 空快捷键是未配置的默认槽位。空白文本则是用户要输入的真实内容。
        if ((type == "Hotkey" && string.IsNullOrWhiteSpace(value)) || (type == "Text" && value.Length == 0))
            return NativeActionResult.Completed;
        if (!NativeActionValidator.TryValidate(item, type, value, out var mode))
            return NativeActionResult.InvalidParameters;
        if (ExecutionOverride is { } probe) return Result(probe(type, value, mode, monitor, privateInput));

        switch (type)
        {
            case "Hotkey": InputActions.ExecuteHotkey(value, privateInput, triggerModifiers); break;
            case "Text": InputActions.SendTextInput(value, triggerModifiers); break;
            case "Launch": return Result(LaunchActions.ExecuteLaunchWithMode(value, NativeActionParameters.Arguments(item), mode, targetMonitor: monitor));
            case "Folder": LaunchActions.ExecuteFolder(value); break;
            case "WebUrl": LaunchActions.ExecuteWebUrl(value, NativeActionParameters.Browser(item), NativeActionParameters.BrowserPath(item), privateInput); break;
            case "Command": return Result(LaunchActions.ExecuteCommandWithMode(value, mode, NativeActionParameters.Terminal(item)));
            case "ShellTool": return Result(ShellActions.ExecuteShellToolWithMode(value, mode));
            case "System": return Result(SystemActions.ExecuteSystem(value, triggerModifiers));
            case "Tile": WindowTiler.ExecuteTile(value); break;
            case "ToggleTopmost": WindowTiler.ToggleWindowTopmost(""); break;
            case "MoveMonitor": WindowTiler.MoveWindowToNextMonitor(); break;
            case "WindowOpacity": WindowTiler.SetWindowOpacity(value); break;
            case "SwitchWindow": WindowActions.ExecuteSwitchWindow(value); break;
            default: return NativeActionResult.InvalidParameters;
        }
        return NativeActionResult.Completed;
    }

    private static NativeActionResult Result(bool success) => success ? NativeActionResult.Completed : NativeActionResult.Failed;
}
