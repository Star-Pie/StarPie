using System;
using System.Collections.Generic;
using StarPie.Plugin;

namespace WinPieGestures.Plugins;

/// <summary>表单与旧配置迁移需要可枚举的参数字典，动作执行直接读取所需字段。</summary>
internal static class ActionParameterProjection
{
    /// <summary>返回独立的表单快照，显式扩展值优先于旧字段。</summary>
    public static Dictionary<string, string> Project(ActionItem action)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (action == null) return map;

        if (action.ExtensionData != null)
        {
            foreach (KeyValuePair<string, string> pair in action.ExtensionData)
            {
                if (pair.Key != null) map[pair.Key] = pair.Value ?? "";
            }
        }

        Seed(map, nameof(action.Parameter), action.Parameter);
        Seed(map, nameof(action.Arguments), action.Arguments);
        Seed(map, nameof(action.CommandTerminal), action.CommandTerminal);
        Seed(map, nameof(action.BrowserChoice), action.BrowserChoice);
        Seed(map, nameof(action.BrowserPath), action.BrowserPath);

        // 布尔投影成不变文化字面量：宿主与插件两侧都按 InvariantCulture 解析，
        // 否则同一份配置在不同区域设置下会解析成不同的值。
        Seed(map, nameof(action.RunAsStandardUser), action.RunAsStandardUser ? "true" : "false");

        return map;
    }

    /// <summary>
    /// 某个参数键能否被投影出来。<b>供自检用</b>：
    /// <see cref="HostActionFields.All"/> 与上面的映射一旦对不上，
    /// 插件侧读到的就是空值，而且不会有任何报错 —— 只能靠自检把这条钉死。
    /// </summary>
    public static bool CanProject(string key) =>
        !string.IsNullOrWhiteSpace(key) && Project(new ActionItem()).ContainsKey(key);

    /// <summary>只在字典里没有这个键时补上；已有值（扩展数据或先补的裸字段）一律不覆盖。</summary>
    private static void Seed(Dictionary<string, string> map, string key, string? value)
    {
        if (!map.ContainsKey(key)) map[key] = value ?? "";
    }
}
