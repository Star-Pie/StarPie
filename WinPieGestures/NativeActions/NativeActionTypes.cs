namespace WinPieGestures;

/// <summary>按配置中的稳定名称识别原生动作，不提供注册、覆盖或启停接口。</summary>
internal static class NativeActionTypes
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Hotkey", "Text", "Launch", "Folder", "WebUrl", "Command", "ShellTool", "System", "Ocr",
        "Tile", "ToggleTopmost", "MoveMonitor", "WindowOpacity", "SwitchWindow",
    };

    internal static string? CanonicalType(string? type)
    {
        if (string.IsNullOrWhiteSpace(type)) return null;
        string key = type.Trim();
        if (Names.TryGetValue(key, out var canonical)) return canonical;
        if (key.Equals("String", StringComparison.OrdinalIgnoreCase)) return "Text";
        if (key.Equals("OpenFolder", StringComparison.OrdinalIgnoreCase)) return "Folder";
        if (key.Equals("Url", StringComparison.OrdinalIgnoreCase)) return "WebUrl";
        if (key.Equals("ScreenOcr", StringComparison.OrdinalIgnoreCase)) return "Ocr";
        if (key.Equals("TileRestore", StringComparison.OrdinalIgnoreCase)) return "Tile";
        return null;
    }
}
