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
    ["Folder"] = "demo", ["ShellTool"] = "copy_path", ["System"] = "Minimize", ["Tile"] = "2L", ["MoveMonitor"] = "",
    ["ToggleTopmost"] = "", ["SwitchWindow"] = "2", ["WindowOpacity"] = "80" };
foreach (var (type, value) in parameters)
{
    var old = Old(type, value);
    var config = new AppConfig { CancelAction = old };
    LegacyActionMigration.Upgrade(config, Path.Combine(root, "absent.json"));
    Check(old.Type == type && old.PluginActionRef == null && old.Parameter == value && old.ExtensionData!["future"] == "retained", type + " migration");
    Check(NativeActionValidator.IsValid(old) && NativeActionTypes.CanonicalType(old.Type) == type && NativeActionParameters.Value(old, type, false) == value, type + " preparation");
    Check(cold.Count(item => item.Tag == type) == 1 && ActionTypeCatalog.BuildActionTypeOptions().Count(item => item.Tag == type) == 1, type + " visible without plugins");
    Check(ActionPanelManager.Prepare(old) is { } clone && clone.Type == type && clone != old, type + " panel snapshot");
    old.PluginActionRef = new() { PluginId = "example.other", ContributionId = "stale" };
    Check(!PluginActionRequest.TryCreate(old, out _) && old.IsMenuActionAvailable, type + " must not use stale reference");
}
// Input has never belonged to the twelve retired modules, even with colliding extension keys.
foreach (var type in new[] { "Hotkey", "Text", "String" })
{
    var input = new ActionItem { Type = type, Parameter = " Q ", ExtensionData = new() { ["Parameter"] = "stale", ["hotkey"] = "K" } };
    string original = JsonSerializer.Serialize(input);
    LegacyActionMigration.Upgrade(new AppConfig { CancelAction = input }, registry);
    Check(JsonSerializer.Serialize(input) == original, type + " unaffected by module migration");
    Check(NativeActionTypes.CanonicalType(type) == (type == "String" ? "Text" : type), type + " native identity");
    Check(!PluginActionRequest.TryCreate(input, out _), type + " is never a plugin request");
}
parameters["Hotkey"] = "Ctrl+Q";
parameters["Text"] = " \t\n";
Check(parameters.Count == 13, "all native action families covered");
// Prevent real input even if the input cases are accidentally routed around the dispatcher.
InputActions.KeyboardInputSenderOverride = _ => throw new InvalidOperationException("input bypassed dispatcher");
InputActions.LegacyKeyboardInputOverride = (_, _, _, _) => throw new InvalidOperationException("legacy bypass");
InputActions.KeyboardKeyStateOverride = _ => 0;
InputActions.KeyboardMapVirtualKeyOverride = (key, _) => key;
// Intercept after routing/validation and before the first real host side effect.
var calls = new List<(string Type, string Parameter, ProcessLaunchMode Mode, string? Monitor, bool Private)>();
NativeActionDispatcher.ExecutionOverride = (type, parameter, mode, monitor, privacy) =>
{
    calls.Add((type, parameter, mode, monitor, privacy));
    return true;
};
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
            calls[^1].Type == type && calls[^1].Parameter == parameter, type + " panel consumer");
        Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(queued.Action)) && calls.Count == prior + 2 &&
            !calls[^1].Private && calls[^1].Type == type, type + " wheel consumer");
    }
    var invalid = new ActionItem { Type = "Command", Parameter = "sentinel", ExtensionData = new() { ["launchMode"] = "1" } };
    int before = calls.Count;
    var guard = new ActionExecutionContext(0, 0, "fixture", () => true, null, new ActionContext(), default);
    Check(!ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(invalid, guard)) && calls.Count == before, "bad permissions never reach native execution");
    var hotkey = new ActionItem { Type = "Hotkey", Parameter = "Q", ExtensionData = new() { ["hotkey"] = "W", ["Parameter"] = "Z" } };
    Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(hotkey)) && calls[^1].Parameter == "W", "legacy hotkey key wins");
    Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(hotkey, guard)) && calls[^1].Parameter == "Q" && calls[^1].Private,
        "private panel ignores stale shortcut and generic extension values");
    var text = new ActionItem { Type = "String", Parameter = "  ", ExtensionData = new() { ["Parameter"] = "shadow" } };
    Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(text, guard)) && calls[^1].Type == "Text" && calls[^1].Parameter == "  ",
        "String alias and whitespace retained verbatim");
    before = calls.Count;
    foreach (var empty in new[] { new ActionItem(), new ActionItem { Type = "Hotkey", Parameter = "  " }, new ActionItem { Type = "Text" } })
        Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(empty, guard)) && calls.Count == before, "empty input no-op");
    Check(NativeActionDispatcher.Dispatch(new() { Type = "Plugin" }, null, false) == NativeActionResult.InvalidParameters && calls.Count == before,
        "plugin type cannot enter native execution");
    Check(!ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(new ActionItem { Type = "Future" }, guard)) && calls.Count == before,
        "unknown action rejected");
    foreach (var type in new[] { "Launch", "Command", "ShellTool" })
    {
        var fields = NativeActionFields.Extra(type).Single();
        Check(fields.Options?.Count == 3 && fields.DefaultValue == "Default", type + " three-state editor");
        foreach (var mode in Enum.GetValues<ProcessLaunchMode>())
        {
            var item = new ActionItem { Type = type, Parameter = "Windows.Terminal", RunAsStandardUser = true,
                ExtensionData = new() { [NativeActionParameters.ModeKey] = mode.ToString() } };
            Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(item, guard)) && calls[^1].Mode == mode,
                type + " explicit permission " + mode);
        }
    }
}
finally { ActionExecutor.ResetTestSeams(); }
// Use fake senders to exercise the real switch as well as the dispatch boundary.
var packets = new List<(ushort Key, ushort Scan, uint Flags, nint ExtraInfo)>();
InputActions.KeyboardInputSenderOverride = batch => { packets.AddRange(batch); return (uint)batch.Length; };
InputActions.LegacyKeyboardInputOverride = (_, _, _, _) => throw new InvalidOperationException("legacy sender");
InputActions.KeyboardKeyStateOverride = _ => 0;
InputActions.KeyboardMapVirtualKeyOverride = (key, _) => key;
try
{
    // The SDK service must reach the same native sender, not enqueue or redispatch an ActionItem.
    var host = new PluginHostActionInvoker("fixture.extension");
    int reentries = 0;
    ActionExecutor.ActionExecutionOverride = (_, _) => reentries++;
    NativeActionDispatcher.ExecutionOverride = (_, _, _, _, _) => { reentries++; return false; };
    Check(host.SendHotkey("Q") && packets.Count == 2 && packets.All(p => p.Key == 81), "SDK uses the keyboard backend directly");
    packets.Clear();
    Check(host.SendText(" ") && packets.Count == 2 && packets.All(p => p.Scan == 32 && (p.Flags & 4) != 0), "SDK uses the Unicode backend directly");
    Check(reentries == 0, "SDK host calls do not reenter the queue or native dispatcher");
    bool denied = false;
    try { host.LaunchWithMode("", ProcessLaunchMode.Default); }
    catch (PluginCapabilityDeniedException) { denied = true; }
    Check(denied, "capability gate still precedes empty-path handling");
    ActionExecutor.ActionExecutionOverride = null;
    NativeActionDispatcher.ExecutionOverride = null;
    packets.Clear();
    var panelTarget = new ActionExecutionContext(0, 0, "fixture", () => true, null, new ActionContext(), default);
    var shortcut = new ActionItem { Type = "Hotkey", Parameter = "Q", ExtensionData = new() { ["hotkey"] = "W" } };
    Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(shortcut, panelTarget)) && packets.Count == 2 && packets.All(p => p.Key == 81),
        "panel shortcut reaches the shared keyboard backend");
    packets.Clear();
    Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(shortcut)) && packets.Count == 2 && packets.All(p => p.Key == 87),
        "wheel shortcut honors the legacy override");
    packets.Clear();
    shortcut.Parameter = "Ctrl+A,Ctrl+B";
    Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(shortcut, panelTarget)) && packets.Count == 0, "private input never falls back to a sequence");
    foreach (string alias in new[] { "Text", "String" })
    {
        packets.Clear();
        Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(new ActionItem { Type = alias, Parameter = " \t" }, panelTarget)) &&
            packets.Select(p => p.Scan).SequenceEqual(new ushort[] { 32, 32, 9, 9 }) && packets.All(p => p.Key == 0 && (p.Flags & 4) != 0), alias + " Unicode whitespace");
    }
}
finally { ActionExecutor.ResetTestSeams(); }
// Compare execution reads with the form projection, including raw JSON's case-sensitive dictionaries.
var overrides = new ActionItem
{
    Type = "Launch", Parameter = "old", Arguments = "--stale", BrowserChoice = "Chrome", BrowserPath = "legacy",
    RunAsStandardUser = true, CommandTerminal = "powershell",
    ExtensionData = new() { ["parameter"] = "first", ["Parameter"] = "last", ["ARGUMENTS"] = "", ["BrowserChoice"] = "Custom",
        ["browserpath"] = "device", ["commandterminal"] = "cmd_hidden", ["RUNASSTANDARDUSER"] = "false" },
};
var originalJson = JsonSerializer.Serialize(overrides);
var projected = ActionParameterProjection.Project(overrides);
Check(NativeActionParameters.Value(overrides, "Launch", false) == projected["Parameter"] && projected["Parameter"] == "last", "case variant parameter precedence");
Check(NativeActionParameters.Arguments(overrides) == projected["Arguments"] && projected["Arguments"] == "", "explicit empty overrides stale launch arguments");
Check(NativeActionParameters.Terminal(overrides) == projected["CommandTerminal"] && projected["CommandTerminal"] == "cmd_hidden", "terminal precedence");
Check(NativeActionParameters.Browser(overrides) == projected["BrowserChoice"] && NativeActionParameters.BrowserPath(overrides) == projected["BrowserPath"], "custom browser precedence");
Check(NativeActionParameters.TryGetMode(overrides, "Launch", out var fallbackMode) && fallbackMode == ProcessLaunchMode.Default, "explicit legacy false wins");
Check(JsonSerializer.Serialize(overrides) == originalJson, "field reads do not normalize or write back to the source");
overrides.Type = "WebUrl";
Check(NativeActionValidator.IsValid(overrides), "valid custom browser accepted");
overrides.ExtensionData["browserpath"] = "";
Check(!NativeActionValidator.IsValid(overrides), "custom browser requires a path even when a stale path exists");
overrides.Type = "Command";
overrides.ExtensionData["commandterminal"] = "invalid";
Check(!NativeActionValidator.IsValid(overrides), "unknown terminal cannot fall back to the old field");
var legacySearch = new ActionItem { Type = "System", Parameter = "Minimize", ExtensionData = new() { ["parameter"] = "QuickFinder" } };
Check(LegacyQuickSearchBinding.Matches(legacySearch) && LegacyQuickSearchBinding.Project(null).Type == "Plugin", "old search redirects to a plugin");
legacySearch.ExtensionData["parameter"] = "Minimize";
Check(!LegacyQuickSearchBinding.Matches(legacySearch) && NativeActionValidator.IsValid(legacySearch), "regular system preset stays native");
// OCR no longer participates in native dispatch, including profiles already upgraded by the previous host.
Check(!cold.Any(a => a.Tag is "Ocr" or "ScreenOcr") && !ActionTypeCatalog.BuildAggregatedActionTypes().Any(a => a.Tag == "Ocr"), "no native OCR picker");
Check(NativeActionTypes.CanonicalType("Ocr") == null && NativeActionTypes.CanonicalType("ScreenOcr") == null, "no native OCR handler");
foreach (bool migrated in new[] { false, true })
{
    var bindings = new[] { new ActionItem { Type = "Ocr" }, new ActionItem { Type = "ScreenOcr" }, Old("Ocr"),
        new ActionItem { Type = "ShellTool", Parameter = "builtin_ocr" }, new ActionItem { Type = "ShellTool", Parameter = "StarPie.Builtin.ScreenOCR" },
        new ActionItem { Type = "ShellTool", Parameter = "Ocr" }, new ActionItem { Type = "ShellTool", Parameter = "ScreenOcr" },
        new ActionItem { Type = "ShellTool", Parameter = "stale", ExtensionData = new() { ["Parameter"] = "builtin_ocr" } },
        Old("ShellTool", "builtin_ocr") };
    foreach (var binding in bindings)
    {
        binding.Name = "custom"; binding.IconKey = "custom-icon"; binding.SubActions.Add(new() { Type = "Text", Parameter = "stay" });
        var previous = new AppConfig { NativeActionsMigrated = migrated, CancelAction = binding };
        LegacyActionMigration.Upgrade(previous, registry);
        Check(binding.Type == "Plugin" && binding.PluginActionRef?.FullId == "starpie.plugin.ocr.recognize" &&
            PluginActionRequest.TryCreate(binding, out var request) && request!.FullId == "starpie.plugin.ocr.recognize", "ordinary OCR request");
        Check(binding.Name == "custom" && binding.IconKey == "custom-icon" && binding.SubActions.Single().Parameter == "stay", "presentation and subtree preserved");
        var savedBinding = JsonSerializer.Serialize(binding);
        LegacyActionMigration.Upgrade(previous, registry);
        Check(JsonSerializer.Serialize(binding) == savedBinding && !binding.IsMenuActionAvailable, "missing plugin retains idempotent binding");
    }
}
var savedOcr = JsonSerializer.Deserialize<AppConfig>("""{"OcrConfig":{"Provider":"Custom","AutoCopyToClipboard":false,"future":120},"NativeActionsMigrated":true,"CancelAction":{"Type":"ScreenOcr"}}""")!;
LegacyActionMigration.Upgrade(savedOcr, registry);
using (var roundtrip = JsonDocument.Parse(JsonSerializer.Serialize(savedOcr)))
{
    var config = roundtrip.RootElement.GetProperty("OcrConfig");
    Check(!config.GetProperty("AutoCopyToClipboard").GetBoolean() && config.GetProperty("future").GetInt32() == 120 &&
        config.GetProperty("Provider").GetString() == "Custom", "old OCR settings roundtrip without a host model");
}
Check(!JsonSerializer.Serialize(new AppConfig()).Contains("OcrConfig"), "no default OCR settings on new installs");
string disabledOcr = Path.Combine(root, "disabled-ocr.json");
File.WriteAllText(disabledOcr, """{"entries":[{"id":"starpie.builtin.ocr","enabled":false}]}""");
var noOcr = new AppConfig { CancelAction = Old("Ocr"), GestureMappings = [new() { Action = new() { Type = "Ocr" } }] };
LegacyActionMigration.Upgrade(noOcr, disabledOcr);
Check(noOcr.CancelAction.Type == "None" && noOcr.GestureMappings[0].Action.Type == "None", "explicit old OCR disable survives");
var invalidShell = new AppConfig { CancelAction = new() { Type = "ShellTool", Parameter = "builtin_ocr", ExtensionData = new() { ["launchMode"] = "Administrator" } } };
LegacyActionMigration.Upgrade(invalidShell, registry);
Check(invalidShell.CancelAction.Type == "None", "invalid legacy shell mode never activates capture");
var unrelated = Old("Ocr"); unrelated.PluginActionRef!.ContributionId = "future";
LegacyActionMigration.Upgrade(new AppConfig { CancelAction = unrelated }, registry);
Check(unrelated.PluginActionRef.FullId == "starpie.builtin.ocr.future", "do not redirect unknown contributions");
var unknownBuiltin = Old("Launch");
unknownBuiltin.PluginActionRef!.PluginId = "starpie.builtin.launch.future";
string beforeMigration = JsonSerializer.Serialize(unknownBuiltin);
LegacyActionMigration.Upgrade(new AppConfig { CancelAction = unknownBuiltin }, registry);
Check(JsonSerializer.Serialize(unknownBuiltin) == beforeMigration, "unknown builtin binding preserved even with a known contribution");
Check(typeof(IHostScreenCaptureService).GetMethod("CaptureAndRecognize")!.IsDefined(typeof(ObsoleteAttribute)), "legacy public SDK entry remains available");
// On a cold host, a missing plugin must never dispatch a real action or open the selector.
Check(typeof(ActionItem).Assembly.GetType("WinPieGestures.OcrManager") == null &&
    typeof(ActionItem).Assembly.GetType("WinPieGestures.ScreenSnipWindow") != null, "only the common capture surface belongs to the host");
string? unavailable = null;
PluginHost.NotificationSink = (_, message) => unavailable = message;
try
{
    Check(ActionExecutor.ProcessActionEnvelope(new ActionEnvelope(savedOcr.CancelAction)) &&
        unavailable == I18n.T("OcrPluginUnavailable") && PluginHost.InstalledCount == 0,
        "missing OCR reaches PluginHost and reports unavailability without installation");
}
finally { PluginHost.NotificationSink = null; }
var screenshot = new ActionItem { Type = "System", Parameter = "Screenshot" };
Check(NativeActionValidator.IsValid(screenshot), "system screenshot preset remains native");
// Issue #270: ControlPanel preset, case-insensitive/legacy aliases, and invalid preset rejection.
foreach (string cpParam in new[] { "ControlPanel", "controlpanel", "控制面板" })
{
    var cpItem = new ActionItem { Type = "System", Parameter = cpParam };
    Check(NativeActionValidator.IsValid(cpItem), $"ControlPanel valid: {cpParam}");
}
Check(SlotViewModel.SystemPresetList.Any(p => p.Key == "ControlPanel"), "ControlPanel in SystemPresetList");
Check(NativeActionDispatcher.Dispatch(new ActionItem { Type = "System", Parameter = "NotARealSystemPreset" }, null, false) == NativeActionResult.InvalidParameters,
    "unknown system preset rejected");
NativeActionDispatcher.ExecutionOverride = (type, parameter, _, _, _) => type == "System" && parameter == "ControlPanel";
try
{
    Check(NativeActionDispatcher.Dispatch(new ActionItem { Type = "System", Parameter = "ControlPanel" }, null, false) == NativeActionResult.Completed,
        "ControlPanel dispatches cleanly through ExecutionOverride");
}
finally { NativeActionDispatcher.ExecutionOverride = null; }
foreach (string lang in new[] { "zh-CN", "zh-TW", "en", "ja" })
{
    I18n.SetLanguage(lang);
    var cpPreset = SlotViewModel.SystemPresetList.Single(p => p.Key == "ControlPanel");
    Check(!string.IsNullOrWhiteSpace(cpPreset.Category) && !cpPreset.Category.StartsWith("SysCategory_", StringComparison.Ordinal), $"ControlPanel category localized ({lang})");
    Check(!string.IsNullOrWhiteSpace(cpPreset.DisplayName) && !cpPreset.DisplayName.StartsWith("SysPreset_", StringComparison.Ordinal), $"ControlPanel display localized ({lang})");
    Check(!string.IsNullOrWhiteSpace(cpPreset.DefaultName) && !cpPreset.DefaultName.StartsWith("SysPresetName_", StringComparison.Ordinal), $"ControlPanel default name localized ({lang})");
}
I18n.SetLanguage("zh-CN");
// Issue #284: Built-in vector icons parse cleanly and VolumeDown is distinct from VolumeUp.
var builtIns = IconHelper.VectorIconList;
var volUp = builtIns.Single(i => i.Key == "VolumeUp");
var volDown = builtIns.Single(i => i.Key == "VolumeDown");
Check(!string.Equals(volUp.SvgData, volDown.SvgData, StringComparison.Ordinal), "VolumeDown distinct from VolumeUp");
foreach (var icon in builtIns)
{
    if (string.IsNullOrWhiteSpace(icon.SvgData)) continue;
    var geom = System.Windows.Media.Geometry.Parse(icon.SvgData);
    Check(!geom.Bounds.IsEmpty && double.IsFinite(geom.Bounds.Width) && double.IsFinite(geom.Bounds.Height), $"Built-in icon valid: {icon.Key}");
}
Check(System.Windows.Media.Geometry.Parse(volDown.SvgData).Bounds is { Left: >= 0, Top: >= 0, Right: <= 24, Bottom: <= 24 }, "VolumeDown bounds within 24x24");
// Issue #283: IconHelper.ImportCustomSvgData deduplicates identical SVG path data (only inside isolated fixture root).
string isolatedIconsDir = Path.GetFullPath(IconHelper.GetCustomIconsDirectory());
if (isolatedIconsDir.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
{
    var svg1 = IconHelper.ImportCustomSvgData("M2,2 L22,2 L12,22 Z", "DedupTri");
    var svg2 = IconHelper.ImportCustomSvgData("M2,2 L22,2 L12,22 Z", "DedupTriAgain");
    Check(svg1 != null && svg2 != null && string.Equals(svg1.Key, svg2.Key, StringComparison.OrdinalIgnoreCase), "ImportCustomSvgData deduplicates identical SVG content");
    Check(Directory.GetFiles(isolatedIconsDir, "*.svg").Length == 1, "ImportCustomSvgData writes only 1 file for duplicate content");
}
// Issue #272 / #281: Selection placeholder expansion and PassSelectedFiles without touching OS or clipboard.
try
{
    var sampleCtx = new ActionContextSnapshot(
        @"C:\My Photos",
        new[] { @"C:\My Photos\a 1.png", @"C:\My Photos\b""2.png" },
        "hello 世界");
    ActionContextVariables.CaptureOverride = (_, _, _) => sampleCtx;

    string expandedUnquoted = ActionContextVariables.ExpandLaunchArguments("--open %filepath%", sampleCtx);
    Check(expandedUnquoted == "--open \"C:\\My Photos\\a 1.png\"", "unquoted %filepath% auto-quoted");
    string expandedQuoted = ActionContextVariables.ExpandLaunchArguments("\"%FILEPATH%\"", sampleCtx);
    Check(expandedQuoted == "\"C:\\My Photos\\a 1.png\"", "already-quoted %FILEPATH% not double-quoted");
    string expandedAll = ActionContextVariables.ExpandLaunchArguments("%filepaths%", sampleCtx);
    Check(expandedAll == "\"C:\\My Photos\\a 1.png\" \"C:\\My Photos\\b\\\"2.png\"", "%filepaths% quotes and escapes multiple files");
    string expandedFolder = ActionContextVariables.ExpandLaunchArguments("%folder%", sampleCtx);
    Check(expandedFolder == "\"C:\\My Photos\"", "%folder% auto-quoted");
    string expandedUrl = ActionContextVariables.ExpandWebUrl("https://example.invalid/?q=%text%", sampleCtx);
    Check(expandedUrl == "https://example.invalid/?q=" + Uri.EscapeDataString("hello 世界"), "WebUrl URL-encodes %text%");
    string expandedCmd = ActionContextVariables.ExpandCommand("dir %folder% %text_url%", sampleCtx);
    Check(expandedCmd == "dir \"C:\\My Photos\" " + Uri.EscapeDataString("hello 世界"), "ExpandCommand handles folder and text_url");

    var passItem = new ActionItem { Type = "Launch", Parameter = "viewer.exe", PassSelectedFiles = true };
    Check(NativeActionDispatcher.ResolveLaunchArguments(passItem, "", 0, System.Windows.Input.ModifierKeys.None) == expandedAll, "PassSelectedFiles appends selected files when args empty");
    Check(NativeActionDispatcher.ResolveLaunchArguments(passItem, "--fast", 0, System.Windows.Input.ModifierKeys.None) == "--fast " + expandedAll, "PassSelectedFiles appends after existing args");
    Check(passItem.Clone().PassSelectedFiles, "ActionItem.Clone preserves PassSelectedFiles");
    ActionContextVariables.CaptureOverride = (_, _, _) => new ActionContextSnapshot("", Array.Empty<string>(), "");
    Check(NativeActionDispatcher.ResolveLaunchArguments(passItem, "", 0, System.Windows.Input.ModifierKeys.None) == "", "PassSelectedFiles with empty selection leaves args empty");
}
finally { ActionContextVariables.CaptureOverride = null; }

// Issue #271 Part 1: SettingsWindowBoundsStore persistence and multi-monitor clamping.
string boundsFile = Path.Combine(root, "bounds.json");
var savedBounds = new SettingsWindowBounds(100, 80, 1300, 820, true);
Check(SettingsWindowBoundsStore.TrySave(savedBounds, boundsFile), "bounds save succeeds");
Check(SettingsWindowBoundsStore.TryLoad(boundsFile) == savedBounds, "bounds load roundtrips");
Check(!SettingsWindowBoundsStore.TrySave(new SettingsWindowBounds(double.NaN, 0, 800, 600, false), boundsFile), "non-finite bounds rejected");
var monitors = new[] { new System.Windows.Rect(0, 0, 1920, 1040), new System.Windows.Rect(1920, 0, 1920, 1040) };
var keepOnSecond = SettingsWindowBoundsStore.ClampToWorkAreas(new System.Windows.Rect(2000, 100, 1200, 800), monitors, 1060, 660);
Check(keepOnSecond == new System.Windows.Rect(2000, 100, 1200, 800), "valid bounds on second monitor preserved");
var clampedOffscreen = SettingsWindowBoundsStore.ClampToWorkAreas(new System.Windows.Rect(5000, 200, 2400, 1500), monitors, 1060, 660);
Check(clampedOffscreen.Width == 1920 && clampedOffscreen.Height == 1040 && clampedOffscreen.Left >= 1920 && clampedOffscreen.Top >= 0, "off-screen oversized bounds clamped into nearest monitor");

// Issue #271 Part 2: WheelLayer shrink with custom selection & snapshot freshness.
var shrinkLayer = new WheelLayer { SectorCount = 12 };
var twelveActions = Enumerable.Range(0, 12).Select(i => new ActionItem { Type = "Hotkey", Name = $"S{i}", Parameter = $"K{i}" }).ToList();
var keepCustom = new[] { 0, 2, 3, 5, 6, 8, 9, 11 };
var shrunk = WheelLayer.SwitchSectorCountWithSelection(shrinkLayer, twelveActions, 12, 8, keepCustom, out var shrinkMap);
Check(shrunk.Select(a => a.Name).SequenceEqual(keepCustom.Select(i => $"S{i}")), "custom shrink keeps exact sectors in clockwise order");
Check(shrinkMap.Count == 8 && shrinkMap[11] == 7 && shrinkMap[2] == 1, "custom shrink emits accurate mapping");
Check(shrinkLayer.SectorCountSnapshots!.ContainsKey("12") && shrinkLayer.SectorCountSnapshots.ContainsKey("8"), "both 12 and 8 snapshots recorded");
Check(shrinkLayer.SectorCountSnapshots["8"].Select(a => a.Name).SequenceEqual(keepCustom.Select(i => $"S{i}")), "8 snapshot updated to latest selection");
var restoredTwelve = WheelLayer.SwitchSectorCountWithSnapshots(shrinkLayer, shrunk, 8, 12, (a, o, n, _) => a ?? new(), out _);
Check(restoredTwelve.Select(a => a.Name).SequenceEqual(twelveActions.Select(a => a.Name)), "switching 8->12 restores original 12 snapshot losslessly");
bool badShrinkRejected = false;
try { WheelLayer.SwitchSectorCountWithSelection(shrinkLayer, twelveActions, 12, 8, new[] { 0, 0, 2, 3, 4, 5, 6, 7 }, out _); }
catch (ArgumentException) { badShrinkRejected = true; }
Check(badShrinkRejected, "duplicate indices rejected by SwitchSectorCountWithSelection");
var capture = new PluginImageCaptureService("fixture", PluginCapability.None);
try { capture.SelectRegionAsync(default).GetAwaiter().GetResult(); throw new Exception("capture gate missing"); }
catch (PluginCapabilityDeniedException e) { Check(e.Capability == PluginCapability.ScreenCapture, "shared image gate precedes selector"); }
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    try { new PluginImageCaptureService("fixture", PluginCapability.ScreenCapture).SelectRegionAsync(cancelled.Token).GetAwaiter().GetResult(); throw new Exception("cancelled capture started"); }
    catch (OperationCanceledException) { Check(true, "cancelled selection exits before desktop access"); }
}
using (var ready = new ManualResetEventSlim())
{
    ActionItem? queuedOcr = null;
    ActionExecutor.ActionExecutionOverride = (action, _) => { queuedOcr = action; ready.Set(); };
    try
    {
        var denied = new PluginScreenCaptureService("fixture", PluginCapability.None);
        try { denied.CaptureAndRecognize(); throw new Exception("capture permission missing"); }
        catch (PluginCapabilityDeniedException e) { Check(e.Capability == PluginCapability.ScreenCapture && !ready.IsSet, "old endpoint still gated"); }
        var legacyHost = new PluginScreenCaptureService("fixture", PluginCapability.ScreenCapture);
        legacyHost.CaptureAndRecognize();
        Check(ready.Wait(3000) && queuedOcr != null && LegacyOcrBinding.IsCurrent(queuedOcr), "legacy SDK queues the new plugin ID without activation");
        ready.Reset();
        var restricted = new PluginShellService("fixture", PluginCapability.Process);
        try { restricted.Invoke("ScreenOcr"); throw new Exception("indirect capture gate missing"); }
        catch (PluginCapabilityDeniedException e) { Check(e.Capability == PluginCapability.ScreenCapture && !ready.IsSet, "legacy shell cannot bypass capture gate"); }
        var oldShell = new PluginShellService("fixture", PluginCapability.Process | PluginCapability.ScreenCapture);
        Check(oldShell.Invoke("builtin_ocr") && ready.Wait(3000) && queuedOcr != null && LegacyOcrBinding.IsCurrent(queuedOcr), "legacy shell request uses plugin queue");
    }
    finally { ActionExecutor.ResetTestSeams(); }
}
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
Check(nested.Type == "WebUrl" && LegacyOcrBinding.IsCurrent(ring) && snapshot.Type == "Folder", "hidden branches migrate");
Check(other.Type == "Plugin" && outside.Type == "Plugin" && PluginActionRequest.TryCreate(outside, out _), "unrelated contributions remain plugins");
Check(NativeActionValidator.IsValid(panel) && NativeActionParameters.TryGetMode(panel, "Launch", out var mode1) && mode1 == ProcessLaunchMode.Administrator && NativeActionParameters.Arguments(panel) == "--old", "explicit mode wins");
panel.Parameter = "updated"; panel.ExtensionData.Remove("launchMode");
Check(NativeActionValidator.IsValid(panel) && NativeActionParameters.TryGetMode(panel, "Launch", out var mode2) && mode2 == ProcessLaunchMode.StandardUser && NativeActionParameters.Value(panel, "Launch", false) == "updated", "legacy fallback and edits");
foreach (string invalid in new[] { "1", "", "ADMINISTRATOR", "unknown" })
{
    panel.ExtensionData["launchMode"] = invalid;
    Check(!NativeActionValidator.IsValid(panel), "invalid mode rejected: " + invalid);
}
foreach (var (alias, canonical) in new[] { ("OpenFolder", "Folder"), ("Url", "WebUrl"), ("TileRestore", "Tile") })
{
    var action = new ActionItem { Type = alias, Parameter = alias == "TileRestore" ? "" : "value" };
    Check(NativeActionValidator.IsValid(action) && NativeActionTypes.CanonicalType(action.Type) == canonical && (alias != "TileRestore" || NativeActionParameters.Value(action, canonical, false) == "Restore"), alias);
}
foreach (string invalid in new[] { "NaN", "Infinity", "0", "101" })
    Check(!NativeActionValidator.IsValid(new() { Type = "WindowOpacity", Parameter = invalid }), "opacity: " + invalid);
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
try { RetiredPluginCleanupTests.Run(root, Check); }
catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; AppLogger.Shutdown(); return; }
AppLogger.Shutdown();
Console.WriteLine($"PASS: {checks} native action checks");
