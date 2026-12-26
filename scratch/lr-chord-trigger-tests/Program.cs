using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WinPieGestures;
using WinPieGestures.Plugins;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Check(bool condition, string message)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"PASS: {message}");
        }
        else
        {
            _failed++;
            Console.Error.WriteLine($"FAIL: {message}");
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "StarPie-LrChordTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        Environment.SetEnvironmentVariable("APPDATA", tempRoot);
        Environment.SetEnvironmentVariable("LOCALAPPDATA", tempRoot);
        Environment.SetEnvironmentVariable("TEMP", tempRoot);
        Environment.SetEnvironmentVariable("TMP", tempRoot);

        try
        {
            ConfigManager.DisableAutoStartSync = true;
            var cfg = ConfigManager.CurrentConfig;
            cfg.AutoCheckUpdate = false;
            cfg.ConfigMode = "Simple";

            // 1. MouseChordTracker state machine tests
            // 1a. Single Left click & drag passes through cleanly
            var t = new MouseChordTracker();
            Check(t.OnButtonDown("LeftButton", 100, 100, 1000, 120, 10, () => true) == ChordDownResult.PassThroughFirst,
                "Single Left down passes through as first button");
            Check(t.OnButtonUp("LeftButton") == ChordUpResult.Ignore && !t.IsChordActive,
                "Single Left up ignores chord and stays inactive");

            // 1b. Single Right click passes through cleanly
            Check(t.OnButtonDown("RightButton", 100, 100, 2000, 120, 10, () => true) == ChordDownResult.PassThroughFirst,
                "Single Right down passes through as first button");
            Check(t.OnButtonUp("RightButton") == ChordUpResult.Ignore,
                "Single Right up ignores chord");

            // 1c. Left -> Right within window triggers chord; Right up releases & swallows
            Check(t.OnButtonDown("LeftButton", 100, 100, 3000, 120, 10, () => true) == ChordDownResult.PassThroughFirst,
                "L->R: Left down passes through");
            Check(t.OnButtonDown("RightButton", 104, 103, 3060, 120, 10, () => true) == ChordDownResult.TriggerChord,
                "L->R: Right down within 60ms / 5px triggers chord");
            Check(t.IsChordActive && t.OwnedSecondButton == "RightButton",
                "L->R: RightButton recorded as owned second button");
            Check(t.OnButtonUp("RightButton") == ChordUpResult.ReleaseAndSwallow,
                "L->R: Releasing owned second button (Right) releases and swallows UP2");
            Check(t.OnButtonUp("LeftButton") == ChordUpResult.Ignore,
                "L->R: Subsequent Left UP1 passes through");

            // 1d. Right -> Left within window triggers chord; releasing FIRST button (Right) first passes UP1 through and STILL swallows UP2 (Left)!
            Check(t.OnButtonDown("RightButton", 200, 200, 4000, 120, 10, () => true) == ChordDownResult.PassThroughFirst,
                "R->L: Right down passes through");
            Check(t.OnButtonDown("LeftButton", 202, 198, 4050, 120, 10, () => true) == ChordDownResult.TriggerChord,
                "R->L: Left down within 50ms triggers chord");
            Check(t.OnButtonUp("RightButton") == ChordUpResult.ReleaseAndPassThrough,
                "R->L: Releasing FIRST button (Right) passes UP1 through (anti-stuck-button)");
            Check(t.PendingOwnedSecondUpButton == "LeftButton",
                "R->L: Owned second button (Left) remains pending for swallowing");
            Check(t.TryConsumeOwnedSecondUp("LeftButton"),
                "R->L: TryConsumeOwnedSecondUp swallows pending UP2 (Left) even while paused");
            Check(t.PendingOwnedSecondUpButton == null,
                "R->L: Pending owned second up cleared after consume");

            // 1e. Timeout prevents chord
            Check(t.OnButtonDown("LeftButton", 0, 0, 5000, 120, 10, () => true) == ChordDownResult.PassThroughFirst,
                "Timeout test: Left down passes through");
            Check(t.OnButtonDown("RightButton", 0, 0, 5121, 120, 10, () => true) == ChordDownResult.Ignore,
                "Timeout test: Right down at 121ms ignored (> 120ms)");
            t.OnButtonUp("RightButton");
            t.OnButtonUp("LeftButton");

            // 1f. Intermediate move exceeding tolerance prevents chord even if cursor returns
            Check(t.OnButtonDown("LeftButton", 100, 100, 6000, 120, 10, () => true) == ChordDownResult.PassThroughFirst,
                "Move tolerance test: Left down passes through");
            t.OnMouseMove(115, 100, 10);
            Check(t.OnButtonDown("RightButton", 100, 100, 6040, 120, 10, () => true) == ChordDownResult.Ignore,
                "Move tolerance test: Right down ignored after cursor moved 15px (> 10px) and returned");
            t.OnButtonUp("RightButton");
            t.OnButtonUp("LeftButton");

            // 1g. canStartChord == false prevents chord
            Check(t.OnButtonDown("LeftButton", 100, 100, 7000, 120, 10, () => false) == ChordDownResult.PassThroughFirst,
                "Eligibility test: Left down passes through");
            Check(t.OnButtonDown("RightButton", 100, 100, 7020, 120, 10, () => false) == ChordDownResult.Ignore,
                "Eligibility test: Right down ignored when router rejects chord");
            t.OnButtonUp("RightButton");
            t.OnButtonUp("LeftButton");

            // 1h. AbortChordActivation & ForgetActiveChord
            t.OnButtonDown("LeftButton", 0, 0, 8000, 120, 10, () => true);
            Check(t.OnButtonDown("RightButton", 0, 0, 8030, 120, 10, () => true) == ChordDownResult.TriggerChord,
                "Abort test: chord triggered");
            t.AbortChordActivation();
            Check(!t.IsChordActive && t.OwnedSecondButton == null,
                "Abort test: AbortChordActivation clears active chord");
            t.OnButtonUp("RightButton");
            t.OnButtonUp("LeftButton");

            // 2. Config round-trip & clamping
            cfg.ChordWindowMs = 185;
            cfg.ChordMoveTolerancePx = 14;
            string json = JsonSerializer.Serialize(cfg);
            var roundTrip = JsonSerializer.Deserialize<AppConfig>(json)!;
            Check(roundTrip.ChordWindowMs == 185 && roundTrip.ChordMoveTolerancePx == 14,
                "AppConfig JSON round-trip preserves ChordWindowMs & ChordMoveTolerancePx");
            roundTrip.ChordWindowMs = 5;
            roundTrip.ChordMoveTolerancePx = 999;
            Check(roundTrip.EffectiveChordWindowMs == 40 && roundTrip.EffectiveChordMoveTolerancePx == 30,
                "EffectiveChordWindowMs/MoveTolerancePx clamp out-of-range values");
            roundTrip.ChordWindowMs = 0;
            roundTrip.ChordMoveTolerancePx = 0;
            Check(roundTrip.EffectiveChordWindowMs == 120 && roundTrip.EffectiveChordMoveTolerancePx == 10,
                "Zero chord values fall back to 120ms / 10px defaults");

            // 3. Router & TriggerSceneRules (Global + Per-App Override allowed; Dedicated profile/layer rejected)
            var chordTrigger = new TriggerConfig
            {
                TriggerType = "Mouse",
                MouseButton = TriggerConfig.LeftRightChordMouseButton
            };
            Check(!ProfileTriggerRouter.IsValidMouseButton(TriggerConfig.LeftRightChordMouseButton),
                "IsValidMouseButton excludes LeftRightChord so standalone profiles/layers reject it");
            Check(!ProfileTriggerRouter.TryCreateDedicatedSignature(chordTrigger, out _),
                "TryCreateDedicatedSignature rejects LeftRightChord");

            cfg.Trigger = chordTrigger.Clone();
            cfg.TriggerButton = TriggerConfig.LeftRightChordMouseButton;
            ProfileTriggerRouter.Publish(cfg);
            Check(ProfileTriggerRouter.TryResolveMouse("explorer.exe", TriggerConfig.LeftRightChordMouseButton, ModifierKeys.None, out var gAct) == ProfileTriggerResolution.Match &&
                  gAct != null && TriggerConfig.IsLeftRightChord(gAct.Trigger.MouseButton),
                "Router matches Global LeftRightChord trigger");
            Check(TriggerSceneRules.Simulate(cfg, "explorer.exe", TriggerSceneInput.Global, false, ModifierKeys.None) == TriggerSceneOutcome.WheelAllowed,
                "TriggerSceneRules allows Global LeftRightChord");

            // Per-app override
            cfg.Trigger = new TriggerConfig { TriggerType = "Mouse", MouseButton = "RightButton" };
            cfg.TriggerButton = "RightButton";
            cfg.BlacklistedProcesses = new List<string> { "blender.exe" };
            cfg.BlacklistTriggerOverrides = new Dictionary<string, TriggerConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["blender.exe"] = chordTrigger.Clone()
            };
            cfg.GestureEnabled = true;
            cfg.GestureTriggerButton = "RightButton";
            ProfileTriggerRouter.Publish(cfg);
            Check(ProfileTriggerRouter.TryResolveMouse("blender.exe", TriggerConfig.LeftRightChordMouseButton, ModifierKeys.None, out var pAct) == ProfileTriggerResolution.Match &&
                  pAct != null && TriggerConfig.IsLeftRightChord(pAct.Trigger.MouseButton),
                "Router matches per-app override LeftRightChord for blender.exe");
            Check(TriggerSceneRules.Simulate(cfg, "blender.exe", TriggerSceneInput.ProcessOverride, false, ModifierKeys.None) == TriggerSceneOutcome.WheelAllowed,
                "TriggerSceneRules allows ProcessOverride LeftRightChord for blender.exe");
            Check(TriggerSceneRules.Simulate(cfg, "blender.exe", TriggerSceneInput.MouseGesture, false, ModifierKeys.None) == TriggerSceneOutcome.WheelPriority,
                "TriggerSceneRules gives LeftRightChord priority over RightButton mouse gesture");

            // 4. Offscreen SettingsWindow UI & 4-language I18n checks
            if (Application.Current == null)
            {
                var app = new WinPieGestures.App();
                app.InitializeComponent();
            }
            ConfigManager.DisableAutoStartSync = true;
            ConfigManager.LoadConfig();
            cfg = ConfigManager.CurrentConfig;
            cfg.AutoCheckUpdate = false;
            cfg.ConfigMode = "Simple";
            var window = new SettingsWindow();
            T Find<T>(string name) where T : class => (T)window.FindName(name)!;

            Check(!PluginHost.IsInitialized, "SettingsWindow does not initialize PluginHost");
            Check(Find<Button>("UseLeftRightChordTriggerButton") != null,
                "UseLeftRightChordTriggerButton exists beside ResetDefaultTriggerButton");
            Check(Find<Button>("UseProcessLeftRightChordButton") != null,
                "UseProcessLeftRightChordButton exists beside ResetProcessTriggerButton");

            var winSlider = Find<Slider>("ChordWindowSlider");
            var tolSlider = Find<Slider>("ChordMoveToleranceSlider");
            Check(winSlider != null && tolSlider != null, "Chord tuning sliders exist in TriggerAdvancedPanel");
            Check(window.FindName("TriggerAddAppExpander") == null &&
                  Find<Border>("TriggerAddAppPanel").Visibility == Visibility.Visible &&
                  Find<TextBlock>("TriggerAddAppTitleText").Visibility == Visibility.Visible &&
                  Find<TextBox>("NewBlacklistProcessTextBox").Visibility == Visibility.Visible,
                "TriggerAddAppPanel stays permanently expanded and visible");

            // Clicking global chord button sets Trigger to LeftRightChord
            cfg.Trigger = new TriggerConfig { TriggerType = "Mouse", MouseButton = "RightButton" };
            cfg.TriggerButton = "RightButton";
            var globalChordClick = typeof(SettingsWindow).GetMethod("UseLeftRightChordTriggerButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            globalChordClick.Invoke(window, [Find<Button>("UseLeftRightChordTriggerButton"), new RoutedEventArgs()]);
            Check(TriggerConfig.IsLeftRightChord(cfg.Trigger.MouseButton) &&
                  cfg.TriggerButton == TriggerConfig.LeftRightChordMouseButton &&
                  Find<TextBlock>("CurrentTriggerBadgeText").Text == I18n.T("TriggerBtnLeftRightChord"),
                "UseLeftRightChordTriggerButton_Click updates Global trigger and badge");

            // Process trigger card opens in ready state (does NOT auto-start recording)
            cfg.IsolationMode = "Blacklist";
            cfg.BlacklistedProcesses = new List<string> { "sldworks.exe" };
            cfg.BlacklistTriggerOverrides = new Dictionary<string, TriggerConfig>(StringComparer.OrdinalIgnoreCase);
            var isRecField = typeof(SettingsWindow).GetField("_isRecordingProcessTrigger", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var procCard = Find<Border>("BlacklistProcessTriggerCard");
            var showCard = typeof(SettingsWindow).GetMethod("ShowProcessTriggerCard", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var configProcClick = typeof(SettingsWindow).GetMethod("ConfigProcessTriggerBtn_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var procChordClick = typeof(SettingsWindow).GetMethod("UseProcessLeftRightChordButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var recProcClick = typeof(SettingsWindow).GetMethod("RecordProcessTriggerButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;

            var refreshProcList = typeof(SettingsWindow).GetMethod("RefreshProcessListUI", BindingFlags.Instance | BindingFlags.NonPublic)!;
            refreshProcList.Invoke(window, null);
            var procListBox = Find<ListBox>("BlacklistListBox");
            var fakeBtn = new Button { Tag = procListBox.Items[0] };
            configProcClick.Invoke(window, [fakeBtn, new RoutedEventArgs()]);
            Check(procCard.Visibility == Visibility.Visible && !(bool)isRecField.GetValue(window)!,
                "ConfigProcessTriggerBtn_Click expands card WITHOUT auto-starting recording");

            // Clicking UseProcessLeftRightChordButton immediately sets override and keeps card visible
            procChordClick.Invoke(window, [Find<Button>("UseProcessLeftRightChordButton"), new RoutedEventArgs()]);
            Check(procCard.Visibility == Visibility.Visible &&
                  cfg.BlacklistTriggerOverrides.TryGetValue("sldworks.exe", out var swTrig) &&
                  TriggerConfig.IsLeftRightChord(swTrig.MouseButton),
                "UseProcessLeftRightChordButton_Click sets LeftRightChord override and keeps card visible");

            // Clicking RecordProcessTriggerButton explicitly starts recording
            recProcClick.Invoke(window, [Find<Button>("RecordProcessTriggerButton"), new RoutedEventArgs()]);
            Check((bool)isRecField.GetValue(window)!,
                "RecordProcessTriggerButton_Click explicitly starts process trigger recording");

            // Re-opening ShowProcessTriggerCard stops recording and stays in ready state
            showCard.Invoke(window, ["sldworks.exe"]);
            Check(procCard.Visibility == Visibility.Visible && !(bool)isRecField.GetValue(window)!,
                "ShowProcessTriggerCard exits active recording and keeps card ready");

            // 4-language I18n verification
            LanguageCode[] langs = [LanguageCode.ZhCn, LanguageCode.ZhTw, LanguageCode.En, LanguageCode.Ja];
            string[] keys = [
                "TriggerBtnLeftRightChord", "TriggerBtnLeftRightChordShort", "TriggerBtnLeftRightChordTip",
                "TriggerChordSelectedTip", "TriggerChordTuningTitle", "TriggerChordTuningDesc",
                "TriggerChordWindowTitle", "TriggerChordWindowDesc", "TriggerChordMoveTolTitle",
                "TriggerChordMoveTolDesc", "SettingsSearchChordWords"
            ];
            foreach (var lang in langs)
            {
                I18n.CurrentLanguage = lang;
                foreach (var k in keys)
                {
                    string val = I18n.T(k);
                    Check(!string.IsNullOrWhiteSpace(val) && val != k, $"I18n [{lang}] {k} non-empty");
                }
            }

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
