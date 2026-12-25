using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using WinPieGestures;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Check(bool ok, string label)
    {
        if (ok)
        {
            _passed++;
            Console.WriteLine("PASS: " + label);
        }
        else
        {
            _failed++;
            Console.Error.WriteLine("FAIL: " + label);
        }
    }

    private static bool IsPluginHostInitialized()
    {
        var phType = typeof(SettingsWindow).Assembly.GetType("WinPieGestures.Plugins.PluginHost")!;
        return (bool)phType.GetProperty("IsInitialized", BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!;
    }

    [STAThread]
    private static int Main()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "starpie-issue282-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        Environment.SetEnvironmentVariable("LOCALAPPDATA", tempRoot);
        Environment.SetEnvironmentVariable("APPDATA", tempRoot);

        try
        {
            var app = new WinPieGestures.App();
            app.InitializeComponent();
            ConfigManager.DisableAutoStartSync = true;
            ConfigManager.LoadConfig();
            var cfg = ConfigManager.CurrentConfig;
            cfg.AutoCheckUpdate = false;
            cfg.ConfigMode = "Simple";

            // 1. Catalog service pure checks (must NOT initialize PluginHost)
            Check(!IsPluginHostInitialized(), "PluginHost starts uninitialized");
            Check(ActionCatalogService.GetHotkeyPresets().Count >= 12, "Hotkey presets loaded");
            var customHk = ActionCatalogService.CreateCustomHotkey("Reopen", "Ctrl+Shift+T");
            Check(customHk != null && customHk.ActionType == "Hotkey" && customHk.Parameter == "Ctrl+Shift+T",
                "CreateCustomHotkey produces valid Hotkey item");
            Check(ActionCatalogService.CreateCustomHotkey("Empty", "   ") == null,
                "CreateCustomHotkey rejects blank keys");
            var sysItems = ActionCatalogService.GetSystemFunctionItems();
            var ctlItems = ActionCatalogService.GetSystemControlItems();
            Check(sysItems.Count >= 15 && sysItems.Any(i => i.ActionType == "System") && sysItems.Any(i => i.ActionType == "ShellTool"),
                "System functions reuse SystemPresetList and ShellTools");
            Check(ctlItems.Count >= 8 && ctlItems.Any(i => i.Parameter == "VolumeMute"),
                "System controls expose media/volume/power items");
            Check(ActionCatalogService.GetPluginActionItems().Count == 0 && !IsPluginHostInitialized(),
                "GetPluginActionItems does not silently initialize PluginHost");
            Check(ActionCatalogService.ClassifyAppSource(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Edge.lnk") == "start",
                "ClassifyAppSource identifies Start Menu");
            Check(ActionCatalogService.ClassifyAppSource(@"C:\Users\Demo\Desktop\Code.lnk") == "desktop",
                "ClassifyAppSource identifies Desktop");
            Check(ActionCatalogService.ClassifyAppSource(@"D:\Portable\Everything\Everything.exe") == "portable",
                "ClassifyAppSource identifies Portable");

            // 2. SettingsWindow checks (no HWND, no network, no real hooks)
            var window = new SettingsWindow();
            Check(new WindowInteropHelper(window).Handle == IntPtr.Zero, "SettingsWindow constructed without HWND");
            Check(!IsPluginHostInitialized(), "SettingsWindow did not initialize PluginHost");

            T Find<T>(string name) where T : FrameworkElement => (T)window.FindName(name)!;

            // Default tab & sidebar order (ShowSettings(-1) switches to _lastSelectedTabIndex = 2)
            var nav2 = Find<RadioButton>("NavTab2");
            var navPanel = (StackPanel)nav2.Parent;
            Check(ReferenceEquals(navPanel.Children[0], nav2), "NavTab2 (Wheel Actions) is first sidebar item");
            int lastTab = (int)typeof(SettingsWindow).GetField("_lastSelectedTabIndex", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            Check(lastTab == 2, "_lastSelectedTabIndex defaults to 2 (Wheel Actions)");
            window.SwitchToTab(lastTab);
            Check(nav2.IsChecked == true, "NavTab2 is checked after opening default tab");
            Check(Find<Grid>("MappingsSettingsGrid").Visibility == Visibility.Visible, "MappingsSettingsGrid visible on default tab");
            Check(Find<Grid>("TriggerSettingsGrid").Visibility == Visibility.Collapsed, "TriggerSettingsGrid collapsed on default tab");
            Check(window.FindName("StudioPalette") == null, "No obsolete StudioPalette control");
            Check(window.FindName("StudioActionCatalog") is StudioActionCatalog, "StudioActionCatalog present");
            Check(Find<StudioActionCatalog>("StudioActionCatalog").Visibility == Visibility.Collapsed,
                "StudioActionCatalog starts collapsed so StudioProfileRail stays visible");
            Check(Find<FrameworkElement>("StudioProfileRail").Visibility == Visibility.Visible,
                "StudioProfileRail visible by default");

            // Simple vs Expert thinning
            window.SwitchToTab(0);
            Check(Find<RadioButton>("TriggerAdvancedTab").Visibility == Visibility.Collapsed,
                "Simple mode hides TriggerAdvancedTab");
            Check(Find<Border>("TriggerSimpleUpsellBanner").Visibility == Visibility.Visible,
                "Simple mode shows TriggerSimpleUpsellBanner");

            // Trigger feel presets
            var presetMethod = typeof(SettingsWindow).GetMethod("TriggerFeelPreset_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            presetMethod.Invoke(window, [Find<Button>("TriggerPresetFastBtn"), new RoutedEventArgs()]);
            Check(!cfg.LongPressTrigger && cfg.DragThreshold == 16 && !cfg.PinWheelAfterTrigger,
                "Fast preset updates config cleanly");
            presetMethod.Invoke(window, [Find<Button>("TriggerPresetPinnedBtn"), new RoutedEventArgs()]);
            Check(cfg.LongPressTrigger && cfg.LongPressOnlyTrigger && cfg.PinWheelAfterTrigger,
                "Pinned preset updates config cleanly");
            presetMethod.Invoke(window, [Find<Button>("TriggerPresetBalancedBtn"), new RoutedEventArgs()]);
            Check(cfg.LongPressTrigger && !cfg.LongPressOnlyTrigger && cfg.DragThreshold == 25 && !cfg.PinWheelAfterTrigger,
                "Balanced preset restores defaults");

            // Search reveal of TriggerAdvancedTab in Simple mode
            var revealAdv = typeof(SettingsWindow).GetMethod("ShowSearchTriggerAdvanced", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var clearReveal = typeof(SettingsWindow).GetMethod("ClearSettingsSearchReveal", BindingFlags.Instance | BindingFlags.NonPublic)!;
            revealAdv.Invoke(window, null);
            Check(Find<RadioButton>("TriggerAdvancedTab").Visibility == Visibility.Visible &&
                  Find<RadioButton>("TriggerAdvancedTab").IsChecked == true,
                "Search temporarily reveals TriggerAdvancedTab in Simple mode");
            clearReveal.Invoke(window, null);
            Check(Find<RadioButton>("TriggerAdvancedTab").Visibility == Visibility.Collapsed &&
                  Find<RadioButton>("TriggerCommonTab").IsChecked == true,
                "ClearSettingsSearchReveal restores Simple mode hiding");

            // Expert mode restores full visibility
            window.ApplyConfigMode("Pro", save: false);
            Check(Find<RadioButton>("TriggerAdvancedTab").Visibility == Visibility.Visible,
                "Expert mode shows TriggerAdvancedTab");
            Check(Find<Border>("TriggerSimpleUpsellBanner").Visibility == Visibility.Collapsed,
                "Expert mode hides TriggerSimpleUpsellBanner");

            // Appearance link banner, filters, and anim speed sync
            window.SwitchToTab(1);
            Check(Find<Border>("AppearanceStructureLinkBanner").Visibility == Visibility.Visible,
                "Appearance structure link banner visible");
            Check(Find<Border>("AppearanceAnimSpeedCardBorder").Visibility == Visibility.Visible,
                "Appearance animation speed card visible");
            var apSlider = Find<Slider>("AppearanceAnimSpeedSlider");
            var trigSlider = Find<Slider>("AnimSpeedSlider");
            apSlider.Value = 210;
            Check(Math.Abs(cfg.CustomAnimationDurationMs - 210) < 0.5 && Math.Abs(trigSlider.Value - 210) < 0.5,
                "AppearanceAnimSpeedSlider stays synced with Trigger AnimSpeedSlider");

            // Ring Bar activation + Undo
            window.SwitchToTab(2);
            var getSelectedProfile = typeof(SettingsWindow).GetMethod("GetSelectedProfile", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var profile = (WheelProfile)getSelectedProfile.Invoke(window, null)!;
            var layer = profile.GetActiveLayer();
            int origDepth = layer.MaxMenuDepth;
            var origFixed = layer.FixedRings;
            var activateRing = typeof(SettingsWindow).GetMethod("ActivateRingFromBar", BindingFlags.Instance | BindingFlags.NonPublic)!;
            activateRing.Invoke(window, [3]);
            Check(layer.EffectiveMaxMenuDepth >= 3 && layer.ActiveFixedRings != null,
                "Ring bar activates 3-ring fixed layout in one click");
            window.ExecuteUndo();
            Check(layer.MaxMenuDepth == origDepth && layer.FixedRings == origFixed,
                "Undo cleanly reverts Ring bar 3-ring activation");

            // Persistent ring pills + target level preservation + auto-trim + explicit close
            var fixedLevelField = typeof(SettingsWindow).GetField("_fixedLevel", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var onFixedProp = typeof(SettingsWindow).GetProperty("OnFixedCanvas", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var closeOuterRing = typeof(SettingsWindow).GetMethod("CloseOuterRingFromBar", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var refreshRingBar = typeof(SettingsWindow).GetMethod("RefreshStudioRingControlBar", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var pillsPanel = Find<WrapPanel>("StudioRingPillsPanel");

            static Button? FindByAutoId(DependencyObject root, string id)
            {
                int count = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    if (child is Button b && System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id)
                        return b;
                    var nested = FindByAutoId(child, id);
                    if (nested != null) return nested;
                }
                return null;
            }

            Button? FindRingPill(string id)
            {
                foreach (var child in pillsPanel.Children)
                {
                    if (child is DependencyObject d)
                    {
                        var found = FindByAutoId(d, id);
                        if (found != null) return found;
                    }
                }
                return null;
            }

            refreshRingBar.Invoke(window, null);
            var ring1BtnBefore = FindRingPill("RingBar1");
            var ring4BtnBefore = FindRingPill("RingBar4");
            var ring5BtnBefore = FindRingPill("RingBar5");
            var ring4CloseBtn = FindRingPill("RingBarClose4");
            var ring5CloseBtn = FindRingPill("RingBarClose5");
            Check(ring1BtnBefore != null && ring4BtnBefore != null && ring5BtnBefore != null &&
                  ring4CloseBtn != null && ring5CloseBtn != null,
                "Persistent ring bar exposes RingBar1/4/5 and close buttons");

            activateRing.Invoke(window, [4]);
            Check(layer.EffectiveMaxMenuDepth == 4 && (int)fixedLevelField.GetValue(window)! == 4 &&
                  (bool)onFixedProp.GetValue(window)! && ring4CloseBtn!.Visibility == Visibility.Visible,
                "Activating Ring 4 stays on _fixedLevel=4 and shows RingBarClose4");

            activateRing.Invoke(window, [5]);
            Check(layer.EffectiveMaxMenuDepth == 5 && (int)fixedLevelField.GetValue(window)! == 5 &&
                  ring5CloseBtn!.Visibility == Visibility.Visible,
                "Activating Ring 5 stays on _fixedLevel=5 and shows RingBarClose5");

            refreshRingBar.Invoke(window, null);
            Check(ReferenceEquals(ring1BtnBefore, FindRingPill("RingBar1")) &&
                  ReferenceEquals(ring4BtnBefore, FindRingPill("RingBar4")) &&
                  ReferenceEquals(ring5BtnBefore, FindRingPill("RingBar5")),
                "Ring bar pill Button instances remain persistent across refreshes");

            // Stepping down when 3..5 are empty auto-trims back to depth 2 and exits fixed canvas
            activateRing.Invoke(window, [1]);
            Check(layer.EffectiveMaxMenuDepth == 2 && !(bool)onFixedProp.GetValue(window)!,
                "Stepping down to Ring 1 auto-trims empty outer rings 3..5");
            Check(ring4CloseBtn!.Visibility == Visibility.Collapsed && ring5CloseBtn!.Visibility == Visibility.Collapsed,
                "Closing outer rings hides RingBarClose4 and RingBarClose5");

            // Ring 5 empty + Ring 4 configured: stepping down trims only Ring 5
            activateRing.Invoke(window, [5]);
            layer.ActiveFixedRings!.SetSlot(4, 0, new FixedRingSlot
            {
                Action = new ActionItem { Name = "Keep4", Type = "Hotkey", Parameter = "Ctrl+K" }
            });
            activateRing.Invoke(window, [1]);
            Check(layer.EffectiveMaxMenuDepth == 4,
                "Stepping down trims empty Ring 5 while keeping configured Ring 4");

            // Explicit close on Ring 4 hides it, preserves hidden slot data, and Undo restores both
            closeOuterRing.Invoke(window, [4]);
            Check(layer.EffectiveMaxMenuDepth == 3 &&
                  layer.FixedRings?.GetSlot(4, 0)?.Action?.Parameter == "Ctrl+K",
                "CloseOuterRingFromBar(4) reduces depth to 3 while preserving hidden Ring 4 slot");
            window.ExecuteUndo();
            Check(layer.EffectiveMaxMenuDepth == 4 &&
                  layer.FixedRings?.GetSlot(4, 0)?.Action?.Parameter == "Ctrl+K",
                "Undo restores depth 4 and hidden Ring 4 slot");

            // Explicit close on Ring 3 from depth 4 lowers to 2 and Undo restores depth 4
            closeOuterRing.Invoke(window, [3]);
            Check(layer.EffectiveMaxMenuDepth == 2 && !(bool)onFixedProp.GetValue(window)!,
                "CloseOuterRingFromBar(3) reduces depth to 2 and exits fixed canvas");
            window.ExecuteUndo();
            Check(layer.EffectiveMaxMenuDepth == 4,
                "Undo restores depth 4 after CloseOuterRingFromBar(3) from depth 4");

            // Explicit close on Ring 3 from depth 3 lowers to 2 and Undo restores depth 3
            closeOuterRing.Invoke(window, [4]);
            Check(layer.EffectiveMaxMenuDepth == 3, "CloseOuterRingFromBar(4) lowers depth to 3");
            closeOuterRing.Invoke(window, [3]);
            Check(layer.EffectiveMaxMenuDepth == 2 && !(bool)onFixedProp.GetValue(window)!,
                "CloseOuterRingFromBar(3) from depth 3 lowers to 2 and exits fixed canvas");
            window.ExecuteUndo();
            Check(layer.EffectiveMaxMenuDepth == 3,
                "Undo restores depth 3 after CloseOuterRingFromBar(3) from depth 3");

            // Restore clean 2-ring state for subsequent drop/batch tests
            layer.MaxMenuDepth = origDepth;
            layer.FixedRings = origFixed;
            refreshRingBar.Invoke(window, null);

            // ActionCatalog drop (Ring 1 preserving SubActions, Shift+Ring 1 append Ring 2, Center, BatchFill + Undo)
            var applyDrop = typeof(SettingsWindow).GetMethod("ApplyCatalogItemToHitTarget", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var batchFill = typeof(SettingsWindow).GetMethod("BatchFillCatalogItems", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var quickFill = typeof(SettingsWindow).GetMethod("QuickFillCatalogItem", BindingFlags.Instance | BindingFlags.NonPublic)!;

            var slot0 = profile.Actions[0];
            slot0.SubActions ??= new List<ActionItem>();
            int origSubCount = slot0.SubActions.Count;
            var testHk = ActionCatalogService.CreateCustomHotkey("TestCut", "Ctrl+X")!;
            var hit1 = new CanvasHitItem { Geometry = Geometry.Empty, SlotIndex = 0 };
            bool dropped = (bool)applyDrop.Invoke(window, [profile, hit1, testHk, false])!;
            Check(dropped && profile.Actions[0].Name == "TestCut" && profile.Actions[0].Parameter == "Ctrl+X" &&
                  profile.Actions[0].SubActions.Count == origSubCount,
                "Dropping catalog item onto Ring 1 replaces action and preserves SubActions");
            Check(ActionCatalogService.IsPresentInLayer(profile, layer, testHk),
                "IsPresentInLayer detects newly dropped item");

            // Append as Ring 2 child (Shift+Drop)
            if (slot0.SubActions.Count >= 4 && cfg.SubmenuStyle != "Fan")
                slot0.SubActions.RemoveAt(slot0.SubActions.Count - 1);
            int beforeSub = profile.Actions[0].SubActions.Count;
            var testSys = ActionCatalogService.GetSystemFunctionItems().First(i => i.Parameter == "Lock");
            bool appended = (bool)applyDrop.Invoke(window, [profile, hit1, testSys, true])!;
            Check(appended && profile.Actions[0].SubActions.Count == beforeSub + 1,
                "Shift+Drop onto Ring 1 appends Ring 2 child");

            // Center drop + Undo
            string oldCenterName = profile.CenterAction?.Name ?? "";
            var centerHit = new CanvasHitItem { Geometry = Geometry.Empty, IsCenter = true, SlotIndex = -1 };
            bool centerOk = (bool)applyDrop.Invoke(window, [profile, centerHit, testHk, false])!;
            Check(centerOk && profile.CenterAction?.Parameter == "Ctrl+X", "Drop onto center updates CenterAction");
            window.ExecuteUndo();
            Check((profile.CenterAction?.Name ?? "") == oldCenterName, "Undo restores CenterAction");

            // Batch fill + single atomic Undo
            var batch = new List<ActionCatalogItem>
            {
                ActionCatalogService.CreateCustomHotkey("Batch1", "Ctrl+1")!,
                ActionCatalogService.CreateCustomHotkey("Batch2", "Ctrl+2")!,
                ActionCatalogService.CreateCustomHotkey("Batch3", "Ctrl+3")!,
            };
            int filled = (int)batchFill.Invoke(window, [batch])!;
            Check(filled == 3 && profile.Actions.Count(a => a.Parameter is "Ctrl+1" or "Ctrl+2" or "Ctrl+3") == 3,
                "Batch fill populates 3 selected items");
            window.ExecuteUndo();
            Check(profile.Actions.Count(a => a.Parameter is "Ctrl+1" or "Ctrl+2" or "Ctrl+3") == 0,
                "Single Undo reverts entire batch fill atomically");

            // Quick sequential fill advances selection
            window.SelectPrimarySlot(0);
            var qItem = ActionCatalogService.CreateCustomHotkey("Seq1", "Ctrl+9")!;
            quickFill.Invoke(window, [qItem]);
            Check(profile.Actions[0].Parameter == "Ctrl+9", "QuickFill assigns current slot");
            int selSlot = (int)typeof(SettingsWindow).GetField("_selectedSlotIndex", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Check(selSlot == 1, "QuickFill advances selection to next slot");

            // 4-language I18n check for SettingsUx keys
            LanguageCode[] langs = [LanguageCode.ZhCn, LanguageCode.ZhTw, LanguageCode.En, LanguageCode.Ja];
            string[] keys = [
                "SettingsUxModeSimple", "SettingsUxModeExpert", "SettingsUxRingCenter",
                "SettingsUxRailProfiles", "SettingsUxRailCatalog", "SettingsUxCatApps",
                "SettingsUxCatHotkeys", "SettingsUxCatSystem", "SettingsUxCatControl",
                "SettingsUxCatPlugins", "SettingsUxCatBatchFill", "SettingsUxSearchCatalog",
                "SettingsUxCatSearchBtnTip", "SettingsUxSrcDesktop", "SettingsUxSrcStore",
                "SettingsUxCatCountFilteredFmt", "SettingsUxRingCloseTip"
            ];
            foreach (var lang in langs)
            {
                I18n.CurrentLanguage = lang;
                foreach (var k in keys)
                {
                    string v = I18n.T(k);
                    Check(!string.IsNullOrWhiteSpace(v) && v != k, $"I18n [{lang}] {k} non-empty");
                }
            }

            // Catalog UX checks: search button, placeholder, icons, and ApplyLocalization ordering
            I18n.CurrentLanguage = LanguageCode.ZhCn;
            window.ApplyLocalization();
            Check(Equals(Find<RadioButton>("ConfigModeSimpleRadio").Content, I18n.T("SettingsUxModeSimple")),
                "ApplyLocalization keeps SettingsUxModeSimple label");
            Check(Equals(Find<RadioButton>("ConfigModeProRadio").Content, I18n.T("SettingsUxModeExpert")),
                "ApplyLocalization keeps SettingsUxModeExpert label");
            Check(Find<TextBlock>("BottomNoteText").Text == I18n.T("SettingsUxBottomNote"),
                "ApplyLocalization keeps instant auto-save BottomNoteText");
            var catalog = Find<StudioActionCatalog>("StudioActionCatalog");
            Check(catalog.FindName("SearchButton") is Button, "StudioActionCatalog exposes SearchButton");
            Check(catalog.FindName("SearchPlaceholderText") is TextBlock { Text.Length: > 0 },
                "StudioActionCatalog exposes localized SearchPlaceholderText");
            Check(catalog.FindName("SrcStoreRadio") is RadioButton, "StudioActionCatalog exposes SrcStoreRadio");
            var vm = new ActionCatalogEntryViewModel(ActionCatalogService.GetHotkeyPresets()[0], isAdded: false, isSelected: false);
            Check(vm.VectorIconGeometry != null && vm.VectorIconVisibility == Visibility.Visible && vm.AppIconVisibility == Visibility.Collapsed,
                "Non-app catalog entries expose frozen VectorIconGeometry");
            Check(ActionCatalogService.ClassifyProgramSource(new ProgramPickerWindow.ProgramItem { AppType = "WinStore" }) == "store",
                "ClassifyProgramSource maps WinStore to store");
            Check(ActionCatalogService.ClassifyProgramSource(new ProgramPickerWindow.ProgramItem { AppType = "Portable" }) == "portable",
                "ClassifyProgramSource maps Portable to portable");
            Check(ActionCatalogService.ClassifyProgramSource(new ProgramPickerWindow.ProgramItem { AppType = "Win32" }) == "desktop",
                "ClassifyProgramSource maps Win32 to desktop");

            window.Close();
        }
        catch (Exception ex)
        {
            _failed++;
            Console.Error.WriteLine("EXCEPTION: " + ex);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }

        Console.WriteLine($"SUMMARY: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }
}
