using StarPie.Plugin;

namespace WinPieGestures;

/// <summary>动作面板复用通用字段控件；主编辑器只需要其中的启动权限选项。</summary>
internal static class NativeActionFields
{
    internal static readonly (string Id, string TextKey)[] Terminals =
    [
        ("cmd", "TerminalCmd"), ("powershell", "TerminalPowerShell"), ("wsl", "TerminalWsl"),
        ("cmd_hidden", "TerminalCmdHidden"), ("powershell_hidden", "TerminalPowerShellHidden"), ("wsl_hidden", "TerminalWslHidden"),
    ];

    private static ParameterOption Option(string value, string label) => new() { Value = value, Label = label };

    private static ParameterField Mode(bool launch) => new()
    {
        Key = NativeActionParameters.ModeKey, Label = I18n.T("NativeLaunchMode"), Type = ParameterFieldType.Enum,
        DefaultValue = nameof(ProcessLaunchMode.Default),
        FallbackParameterKey = launch ? HostActionFields.RunAsStandardUser : null,
        FallbackValueMap = launch ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["true"] = nameof(ProcessLaunchMode.StandardUser), ["false"] = nameof(ProcessLaunchMode.Default),
        } : null,
        Options = [Option(nameof(ProcessLaunchMode.Default), I18n.T("NativeLaunchDefault")),
            Option(nameof(ProcessLaunchMode.Administrator), I18n.T("NativeLaunchAdmin")),
            Option(nameof(ProcessLaunchMode.StandardUser), I18n.T("NativeLaunchStandard"))],
    };

    internal static IReadOnlyList<ParameterField> Extra(string? type) => NativeActionTypes.CanonicalType(type) switch
    {
        "Launch" => [Mode(true)],
        "Command" or "ShellTool" => [Mode(false)],
        _ => [],
    };

    internal static IReadOnlyList<ParameterField> Panel(string? type)
    {
        static ParameterField Primary(string labelKey, ParameterFieldType kind = ParameterFieldType.Text,
            string? initial = null, ParameterOption[]? options = null, double? min = null, double? max = null) => new()
        {
            Key = HostActionFields.Parameter, Label = I18n.T(labelKey), Required = true, Type = kind,
            DefaultValue = initial, Options = options ?? [], Min = min, Max = max,
        };
        return NativeActionTypes.CanonicalType(type) switch
        {
            "Launch" => [Primary("EditLaunchPath", ParameterFieldType.File),
                new() { Key = HostActionFields.Arguments, Label = I18n.T("FocusLaunchArgsLabel") }, Mode(true)],
            "Command" => [Primary("EditCommand"), new() { Key = HostActionFields.CommandTerminal, Label = I18n.T("EditTerminal"),
                Type = ParameterFieldType.Enum, DefaultValue = "cmd", Options = Terminals.Select(t => Option(t.Id, I18n.T(t.TextKey))).ToArray() }, Mode(false)],
            "ShellTool" => [Primary("ActionTypeShellToolShort"), Mode(false)],
            "Folder" => [Primary("EditFolderPath", ParameterFieldType.Folder)],
            "WebUrl" => [Primary("EditUrl"), new() { Key = HostActionFields.BrowserChoice, Label = I18n.T("EditBrowser"),
                Type = ParameterFieldType.Enum, DefaultValue = "Default", Options = [Option("Default", I18n.T("BrowserChoiceDefault")),
                    Option("Chrome", "Google Chrome"), Option("Edge", "Microsoft Edge"), Option("Firefox", "Mozilla Firefox"),
                    Option("Custom", I18n.T("BrowserChoiceCustom"))] },
                new() { Key = HostActionFields.BrowserPath, Label = I18n.T("EditBrowserPath"), Type = ParameterFieldType.File }],
            "SwitchWindow" => [Primary("FocusSwitchWindowIndexLabel", ParameterFieldType.Number, "1", min: 1, max: NativeActionValidator.MaxSlot)],
            "WindowOpacity" => [Primary("FocusTileOpacityLabel", ParameterFieldType.Number, "80",
                min: WindowTiler.MinOpacityPercent, max: WindowTiler.MaxOpacityPercent)],
            "System" => [Primary("ActionTypeSystemShort", ParameterFieldType.Enum,
                options: SlotViewModel.SystemPresetList.Select(p => Option(p.Key, p.FormattedDisplay)).ToArray())],
            "Tile" => [Primary("ActionTypeTileShort", ParameterFieldType.Enum, "2L",
                [.. WindowTiler.LayoutKeys.Select(k => Option(k, WindowTiler.LayoutDisplayName(k))),
                    Option(WindowTiler.CycleParam, I18n.T("TileCycleLabel")), Option(WindowTiler.CycleBackParam, I18n.T("TileCycleBackLabel")),
                    Option(WindowTiler.RestoreParam, I18n.T("ActionTypeTileRestoreShort"))])],
            _ => [],
        };
    }
}
