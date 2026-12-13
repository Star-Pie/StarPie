namespace WinPieGestures;

/// <summary>原生动作和插件共用的非阻塞托盘通知。托盘未就绪时只记录日志。</summary>
internal static class ActionNotifications
{
    internal static Action<string, string>? Sink { get; set; }

    internal static void Show(string title, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        try
        {
            if (Sink is { } sink) { sink(title ?? "StarPie", message); return; }
        }
        catch { }
        AppLogger.LogInfo($"[action] {title} - {message}");
    }
}
