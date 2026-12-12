using System;
using System.Collections.Generic;
using StarPie.Plugin;

namespace WinPieGestures.Plugins;

/// <summary>原生动作编辑器与队列共用的参数投影。显式扩展值优先于旧字段。</summary>
internal static class ActionParameterProjection
{
    /// <summary>
    /// 投影一份参数。<b>返回的是私有拷贝</b>：插件改写它污染不到用户正在编辑的配置对象。
    /// </summary>
    /// <remarks>
    /// <b>顺序很关键</b>：先铺 <see cref="ActionItem.ExtensionData"/>，再补裸字段。
    /// 将来参数真正迁移到新模型时，这个函数一行都不用改就能读到新值；
    /// 而在迁移之前，它读到的就是用户配置里的原值。
    /// </remarks>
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

        // nameof 而不是字面量：宿主重命名字段时这里会变成编译错误，
        // 而不是在运行期把一份空字典交给插件（插件侧只会看到「参数没填」，
        // 而用户明明填过 —— 这类静默失效最难查）。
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
