using StarPie.Plugin;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace WinPieGestures.Plugins;

internal static class LegacyQuickSearchBinding
{
    internal static bool Matches(ActionItem action)
    {
        bool system = string.Equals(action.Type, "System", StringComparison.OrdinalIgnoreCase);
        if (!system) return false;
        return LegacyActionMigration.IsQuickSearchPreset(NativeActionParameters.Value(action, "System", privateInput: false));
    }

    internal static ActionItem Project(AppConfig? config) => new()
    {
        Type = "Plugin",
        PluginActionRef = new PluginActionRef { PluginId = "starpie.plugin.quicksearch", ContributionId = "show" },
        ExtensionData = config == null ? null : new Dictionary<string, string>
        {
            [nameof(config.QuickSearchWidth)] = config.QuickSearchWidth.ToString(CultureInfo.InvariantCulture),
            [nameof(config.QuickSearchHeight)] = config.QuickSearchHeight.ToString(CultureInfo.InvariantCulture),
            [nameof(config.QuickSearchPinned)] = config.QuickSearchPinned ? "true" : "false",
        },
    };

    internal static void Execute(ActionExecutionContext? context)
    {
        var action = Project(ConfigManager.CurrentConfig);
        var outcome = PluginHost.ExecutePluginAction(action, context?.PluginTargetContext != null ? context : null);
        if (!outcome.Success && !outcome.QueuedToBackground)
        {
            AppLogger.LogWarn($"Quick Search unavailable: {outcome.Message}");
            PluginHost.NotifyUser(I18n.T("QuickSearchUnavailableTitle"), I18n.T("QuickSearchUnavailableHint"));
        }
    }
}
