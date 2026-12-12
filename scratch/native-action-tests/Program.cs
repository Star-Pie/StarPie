using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using StarPie.Plugin;
using WinPieGestures;
using WinPieGestures.Plugins;

// No application, windows, invocation, input hooks or plugin loading. All storage is isolated.
string candidate = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CandidateDll").Value!;
int checks = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    checks++;
}
Check(SHA256.HashData(File.ReadAllBytes(candidate)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(typeof(ActionItem).Assembly.Location))), "stale candidate");
string root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
Environment.SetEnvironmentVariable("LOCALAPPDATA", root);
PluginPaths.OverrideRootsForTesting(root, Path.Combine(root, "scan"));
var registry = PluginPaths.RegistryFile;
File.WriteAllText(registry, """{"entries":[{"id":"starpie.builtin.command","enabled":false,"official":true,"claimedTypes":["Command=command"]},{"id":"starpie.builtin.launch","enabled":true,"official":true,"preload":true,"claimedTypes":["Launch=launch"]}]}""");
var cold = ActionTypeCatalog.BuildLocalizedActionTypes();
Check(!cold.Any(a => a.Tag == "Plugin"), "only retired registry entries must not expose an empty picker");
Check(!PluginHost.IsInitialized, "no runtime initialized");
ActionItem Old(string type, string parameter = "placeholder") => new()
{
    Type = "Plugin", Name = type, Parameter = "stale", PluginActionRef = new() { PluginId = "starpie.builtin." + type.ToLowerInvariant(), ContributionId = char.ToLowerInvariant(type[0]) + type[1..] },
    ExtensionData = new() { ["Parameter"] = parameter, ["future"] = "retained" },
};
var parameters = new Dictionary<string, string> { ["Launch"] = "demo.exe", ["Command"] = "sentinel", ["WebUrl"] = "https://example.invalid/",
    ["Folder"] = "demo", ["ShellTool"] = "copy_path", ["System"] = "Minimize", ["Ocr"] = "", ["Tile"] = "2L", ["MoveMonitor"] = "",
    ["ToggleTopmost"] = "", ["SwitchWindow"] = "2", ["WindowOpacity"] = "80" };
foreach (var (type, value) in parameters)
{
    var old = Old(type, value);
    var config = new AppConfig { CancelAction = old };
    LegacyActionMigration.Upgrade(config, Path.Combine(root, "absent.json"));
    Check(old.Type == type && old.PluginActionRef == null && old.Parameter == value && old.ExtensionData!["future"] == "retained", type + " migration");
    Check(NativeAction.TryPrepare(old, out var prepared) && prepared.Type == type && prepared.Parameter == value, type + " preparation");
    Check(cold.Count(item => item.Tag == type) == 1 && ActionTypeCatalog.BuildActionTypeOptions().Count(item => item.Tag == type) == 1, type + " visible without plugins");
    Check(ActionPanelManager.Prepare(old) is { } clone && clone.Type == type && clone != old, type + " panel snapshot");
    old.PluginActionRef = new() { PluginId = "example.other", ContributionId = "stale" };
    Check(!PluginActionRequest.TryCreate(old, out _) && old.IsMenuActionAvailable, type + " must not use stale reference");
}
// Intercept after routing/validation and before the first real host side effect.
var calls = new List<(NativeAction Action, string? Monitor, bool Private)>();
ActionExecutor.NativeExecutionOverride = (action, monitor, privacy) => { calls.Add((action, monitor, privacy)); return true; };
try
{
    foreach (var (type, parameter) in parameters)
    {
        int prior = calls.Count;
        var item = new ActionItem { Type = type, Parameter = parameter };
        var context = new ActionExecutionContext(0, 0, "fixture", () => true, null, new ActionContext(), default);
        var queued = new ActionEnvelope(ActionPanelManager.Prepare(item)!, context, type == "Launch" ? "monitor" : null);
        item.Parameter = "edited";
        Check(ActionExecutor.ProcessActionEnvelope(queued) && calls.Count == prior + 1 && calls[^1].Private &&
            calls[^1].Action.Type == type && calls[^1].Action.Parameter == parameter, type + " panel consumer");
        Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(queued.Action)) && calls.Count == prior + 2 &&
            !calls[^1].Private && calls[^1].Action.Type == type, type + " wheel consumer");
    }
    var invalid = new ActionItem { Type = "Command", Parameter = "sentinel", ExtensionData = new() { ["launchMode"] = "1" } };
    int before = calls.Count;
    var guard = new ActionExecutionContext(0, 0, "fixture", () => true, null, new ActionContext(), default);
    Check(!ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(invalid, guard)) && calls.Count == before, "bad permissions never reach native execution");
    foreach (var type in new[] { "Launch", "Command", "ShellTool" })
    {
        var fields = NativeActionFields.Extra(type).Single();
        Check(fields.Options?.Count == 3 && fields.DefaultValue == "Default", type + " three-state editor");
        foreach (var mode in Enum.GetValues<ProcessLaunchMode>())
        {
            var item = new ActionItem { Type = type, Parameter = "Windows.Terminal", RunAsStandardUser = true,
                ExtensionData = new() { [NativeAction.ModeKey] = mode.ToString() } };
            Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(item, guard)) && calls[^1].Action.Mode == mode,
                type + " explicit permission " + mode);
        }
    }
}
finally { ActionExecutor.ResetTestSeams(); }
var command = Old("Command");
var panel = Old("Launch", "demo.exe");
panel.RunAsStandardUser = true;
panel.ExtensionData!["Arguments"] = "--old";
panel.ExtensionData["launchMode"] = "Administrator";
var other = Old("Launch"); other.PluginActionRef!.ContributionId = "different";
var outside = Old("Launch"); outside.PluginActionRef!.PluginId = "example.launch";
var nested = Old("WebUrl"); var ring = Old("Ocr"); var snapshot = Old("Folder");
var layer = new WheelLayer { Actions = [new ActionItem { SubActions = [nested] }], SectorCountSnapshots = new() { ["4"] = [snapshot] },
    FixedRings = new() { Tiers = [new() { Count = 0, Slots = [null, new() { Action = ring }] }] } };
var full = new AppConfig { Profiles = [new() { Layers = [layer], CenterAction = command }], ActionPanels = [new() { Keys = [panel] }],
    GestureMappings = [new() { Action = other }, new() { Action = outside }], CancelAction = new() { Type = "Command", Parameter = "sentinel" } };
LegacyActionMigration.Upgrade(full, registry);
Check(command.Type == "None" && command.Parameter == "placeholder" && full.CancelAction.Type == "None" && !WheelProfile.IsActionConfigured(command), "disabled plugin and native records stay blocked");
Check(nested.Type == "WebUrl" && ring.Type == "Ocr" && snapshot.Type == "Folder", "hidden branches migrate");
Check(other.Type == "Plugin" && outside.Type == "Plugin" && PluginActionRequest.TryCreate(outside, out _), "unrelated contributions remain plugins");
Check(NativeAction.TryPrepare(panel, out var launch) && launch.Mode == ProcessLaunchMode.Administrator && launch.Arguments == "--old", "explicit mode wins");
panel.Parameter = "updated"; panel.ExtensionData.Remove("launchMode");
Check(NativeAction.TryPrepare(panel, out launch) && launch.Mode == ProcessLaunchMode.StandardUser && launch.Parameter == "updated", "legacy fallback and edits");
foreach (string invalid in new[] { "1", "", "ADMINISTRATOR", "unknown" })
{
    panel.ExtensionData["launchMode"] = invalid;
    Check(!NativeAction.TryPrepare(panel, out _), "invalid mode rejected: " + invalid);
}
foreach (var (alias, canonical) in new[] { ("OpenFolder", "Folder"), ("Url", "WebUrl"), ("ScreenOcr", "Ocr"), ("TileRestore", "Tile") })
{
    var action = new ActionItem { Type = alias, Parameter = alias == "TileRestore" ? "" : "value" };
    Check(NativeAction.TryPrepare(action, out var parsed) && parsed.Type == canonical && (alias != "TileRestore" || parsed.Parameter == "Restore"), alias);
}
foreach (string invalid in new[] { "NaN", "Infinity", "0", "101" })
    Check(!NativeAction.TryPrepare(new() { Type = "WindowOpacity", Parameter = invalid }, out _), "opacity: " + invalid);
full.CancelAction.Type = "Command";
var saved = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(full))!;
LegacyActionMigration.Upgrade(saved, registry);
Check(saved.CancelAction.Type == "Command", "reconfigured actions survive reload");
Check(PluginRegistryStore.FindEntry("starpie.builtin.launch") is { Enabled: true, Preload: true }, "legacy registry read");
PluginRegistryStore.SetPreload("starpie.builtin.launch", false);
using var json = JsonDocument.Parse(File.ReadAllText(registry));
Check(json.RootElement.GetProperty("entries").EnumerateArray().All(e => !e.TryGetProperty("claimedTypes", out _)), "no registry claims on write");
var manifest = JsonSerializer.Deserialize<PluginManifest>("""{"ClaimedTypes":"malformed obsolete value"}""")!;
Check(!JsonSerializer.Serialize(manifest).Contains("ClaimedTypes") && typeof(PluginManifest).GetProperty("ClaimedTypes")!.IsDefined(typeof(ObsoleteAttribute)), "ignored manifest and retained SDK member");
Check(!PluginHost.IsInitialized, "no plugin runtime needed");
AppLogger.Shutdown();
Console.WriteLine($"PASS: {checks} native action checks");
