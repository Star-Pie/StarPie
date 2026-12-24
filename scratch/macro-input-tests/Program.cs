using System.Reflection;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Input;
using WinPieGestures;

internal static class Program
{
    private readonly record struct Event(ushort Key, ushort Scan, uint Flags, nint Extra, bool Legacy = false);
    private static readonly List<Event> Events = new();
    private static readonly List<Event[]> Batches = new();
    private static readonly HashSet<int> PhysicalKeys = new();
    private static int _passed, _failed;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("Expected candidate DLL, SHA256 and owned sandbox.");
        string dll = Path.GetFullPath(args[0]);
        if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dll))) != args[1] ||
            !File.ReadAllBytes(dll).SequenceEqual(File.ReadAllBytes(typeof(ActionExecutor).Assembly.Location)))
            throw new InvalidOperationException("Loaded candidate does not match the expected SHA256.");
        string sandbox = Path.GetFullPath(args[2]);
        Directory.CreateDirectory(sandbox);
        foreach (string name in new[] { "LOCALAPPDATA", "APPDATA", "TEMP", "TMP" }) Environment.SetEnvironmentVariable(name, sandbox);
        ConfigManager.DisableAutoStartSync = true;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            Run("Alt has one down and one up", () => { InputActions.ExecuteHotkey("Alt"); Exact((164, false), (164, true)); });
            Run("macro Alt A E contains exactly six events", () =>
            {
                foreach (string key in new[] { "Alt", "A", "E" }) InputActions.ExecuteHotkey(key);
                Exact((164, false), (164, true), (65, false), (65, true), (69, false), (69, true));
            });
            Run("multi-step Alt A E uses the same event sequence", () =>
            {
                InputActions.ExecuteHotkey("Alt, A, E");
                Exact((164, false), (164, true), (65, false), (65, true), (69, false), (69, true));
            });
            Run("ordinary key is paired", () => { InputActions.ExecuteHotkey("A"); Exact((65, false), (65, true)); });
            Run("Ctrl C releases once without generic aliases", () =>
            {
                InputActions.ExecuteHotkey("Ctrl+C"); Exact((162, false), (67, false), (67, true), (162, true));
            });
            Run("chord releases in reverse order", () =>
            {
                InputActions.ExecuteHotkey("Ctrl+Shift+A");
                Exact((162, false), (160, false), (65, false), (65, true), (160, true), (162, true));
            });
            Run("held physical Alt is borrowed without release", () =>
            {
                PhysicalKeys.Add(164); InputActions.ExecuteHotkey("Alt+A"); Exact((65, false), (65, true));
            });
            Run("held opposite-side Ctrl is borrowed", () =>
            {
                PhysicalKeys.Add(163); InputActions.ExecuteHotkey("Ctrl+C"); Exact((67, false), (67, true));
            });
            Run("borrowed modifier loss stops before the main key", () =>
            {
                int reads = 0;
                InputActions.KeyboardKeyStateOverride = key => key == 18 && ++reads == 1 ? unchecked((short)0x8000) : (short)0;
                MustThrow(() => InputActions.ExecuteHotkey("Alt+A"));
                Require(Events.Count == 0, "unmodified A was sent after Alt was released");
            });
            Run("concurrent host calls do not borrow each other's modifiers", ConcurrentChords);
            Run("standalone modifier refuses to steal a held key", () =>
            {
                PhysicalKeys.Add(164); MustThrow(() => InputActions.ExecuteHotkey("Alt"));
                Require(Events.Count == 0, "held modifier was changed");
            });
            Run("private panel chord shares balanced input", () =>
            {
                InputActions.ExecuteHotkey("Ctrl+C", true); Exact((162, false), (67, false), (67, true), (162, true));
            });
            Run("PrintScreen retains one atomic pair with zero scan", () =>
            {
                InputActions.ExecuteHotkey("PrintScreen"); Exact((44, false), (44, true));
                Require(Batches.Count == 1 && Batches[0].Length == 2 && Events.All(e => e.Scan == 0), "PrintScreen batch/scan changed");
            });
            Run("extended keys retain extended flag", () =>
            {
                InputActions.ExecuteHotkey("Right"); Exact((39, false), (39, true));
                Require(Events.All(e => (e.Flags & 1) != 0), "missing extended flag");
            });
            Run("Win chord never emits delayed releases into later input", () =>
            {
                InputActions.ExecuteHotkey("Win+Shift+S"); int count = Events.Count;
                InputActions.ExecuteHotkey("Alt"); Thread.Sleep(140);
                Require(count == 6, "unexpected Win chord events");
                Exact((91, false), (160, false), (83, false), (83, true), (160, true), (91, true), (164, false), (164, true));
            });
            Run("text remains Unicode and does not become menu keys", () =>
            {
                InputActions.SendTextInput("AE");
                Require(Events.Count == 4 && Events.All(e => e.Key == 0 && (e.Flags & 4) != 0), "TEXT is not Unicode");
                Require(Events.Select(e => e.Scan).SequenceEqual(new ushort[] { 65, 65, 69, 69 }), "TEXT units changed");
            });
            Run("partial modifier batch releases only accepted downs and stops", () =>
            {
                int calls = 0;
                InputActions.KeyboardInputSenderOverride = packets => Accept(packets, ++calls == 1 ? 1u : (uint)packets.Length);
                MustThrow(() => InputActions.ExecuteHotkey("Ctrl+Shift+A")); Exact((162, false), (162, true));
            });
            Run("zero accepted inputs fails before later macro steps", () =>
            {
                InputActions.KeyboardInputSenderOverride = packets => Accept(packets, 0);
                MustThrow(() => { InputActions.ExecuteHotkey("Alt"); InputActions.ExecuteHotkey("A"); });
                Require(Events.Count == 0, "failed input continued or emitted legacy releases");
            });
            Run("exception releases an owned modifier once", () =>
            {
                int calls = 0;
                InputActions.KeyboardInputSenderOverride = packets => ++calls == 2 ? throw new IOException("fake send failure") : Accept(packets, (uint)packets.Length);
                MustThrow(() => InputActions.ExecuteHotkey("Ctrl+C")); Exact((162, false), (162, true));
            });
            Run("partial PrintScreen batch balances the accepted down", () =>
            {
                int calls = 0;
                InputActions.KeyboardInputSenderOverride = packets => Accept(packets, ++calls == 1 ? 1u : (uint)packets.Length);
                MustThrow(() => InputActions.ExecuteHotkey("PrintScreen")); Exact((44, false), (44, true));
            });
            Run("normal release failure is retried only for the owned key", () =>
            {
                int calls = 0;
                InputActions.KeyboardInputSenderOverride = packets => Accept(packets, ++calls == 2 ? 0u : (uint)packets.Length);
                MustThrow(() => InputActions.ExecuteHotkey("Alt")); Exact((164, false), (164, true));
            });
            Run("empty hotkey produces no input", () => { InputActions.ExecuteHotkey(""); Require(Events.Count == 0, "empty input emitted events"); });
            Run("recorded Ctrl + comma/semicolon and Ctrl + plus chords", () =>
            {
                InputActions.ExecuteHotkey(HotkeyRecorderBox.BuildHotkeyString(Key.OemComma, ModifierKeys.Control));
                Exact((162, false), (188, false), (188, true), (162, true));
                Reset();
                InputActions.ExecuteHotkey(HotkeyRecorderBox.BuildHotkeyString(Key.OemSemicolon, ModifierKeys.Control));
                Exact((162, false), (186, false), (186, true), (162, true));
                Reset();
                InputActions.ExecuteHotkey("Ctrl + +");
                Exact((162, false), (187, false), (187, true), (162, true));
                Reset();
                InputActions.ExecuteHotkey("Ctrl++");
                Exact((162, false), (187, false), (187, true), (162, true));
            });
            Run("standalone comma, semicolon, and plus send their OEM keys", () =>
            {
                InputActions.ExecuteHotkey(","); Exact((188, false), (188, true));
                Reset();
                InputActions.ExecuteHotkey(";"); Exact((186, false), (186, true));
                Reset();
                InputActions.ExecuteHotkey("+"); Exact((187, false), (187, true));
            });
            Run("multi-step sequences preserve punctuation chords and skip trailing separators", () =>
            {
                InputActions.ExecuteHotkey("Ctrl + , , Ctrl + ;");
                Exact((162, false), (188, false), (188, true), (162, true), (162, false), (186, false), (186, true), (162, true));
                Reset();
                InputActions.ExecuteHotkey("Ctrl + + , Ctrl + ,");
                Exact((162, false), (187, false), (187, true), (162, true), (162, false), (188, false), (188, true), (162, true));
                Reset();
                InputActions.ExecuteHotkey("Ctrl+K -> Ctrl+,");
                Exact((162, false), (75, false), (75, true), (162, true), (162, false), (188, false), (188, true), (162, true));
                Reset();
                InputActions.ExecuteHotkey("Ctrl+K,");
                Exact((162, false), (75, false), (75, true), (162, true));
            });
            Run("arrow separators do not fabricate comma keys", () =>
            {
                InputActions.ExecuteHotkey(">"); Require(Events.Count == 0, "'>' must not emit input");
                Reset();
                InputActions.ExecuteHotkey("->"); Require(Events.Count == 0, "'->' must not emit input");
                Reset();
                InputActions.ExecuteHotkey("Ctrl+>"); Exact((162, false), (162, true));
                Reset();
                InputActions.ExecuteHotkey("Ctrl+->"); Exact((162, false), (162, true));
                Reset();
                InputActions.ExecuteHotkey("Ctrl+-->Ctrl+C");
                Exact((162, false), (189, false), (189, true), (162, true), (162, false), (67, false), (67, true), (162, true));
            });
            Run("fallback WPF keys map to virtual keys and unrecognized hotkeys are ignored", () =>
            {
                InputActions.ExecuteHotkey(HotkeyRecorderBox.BuildHotkeyString(Key.Apps, ModifierKeys.None));
                Exact((93, false), (93, true));
                Reset();
                InputActions.ExecuteHotkey(HotkeyRecorderBox.BuildHotkeyString(Key.MediaNextTrack, ModifierKeys.None));
                Exact((176, false), (176, true));
                foreach (string unrecognized in new[] { "OemOpenBrackets", "DefinitelyNotAKey", "hello world" })
                {
                    Reset();
                    InputActions.ExecuteHotkey(unrecognized);
                    Require(Events.Count == 0, $"unrecognized hotkey '{unrecognized}' emitted {Events.Count} events");
                }
            });
            Run("raw and plus-delimited key sequences send virtual key sequences", () =>
            {
                InputActions.ExecuteHotkey("UU");
                Exact((85, false), (85, true), (85, false), (85, true));
                Reset();
                InputActions.ExecuteHotkey("U+U");
                Exact((85, false), (85, true), (85, false), (85, true));
            });
            Run("cancelled empty wheel does not clean up unrelated keys", () => CheckWheelCleanup("CancelGestureTracking", new object[] { "TestCancelled" }));
            Run("ending empty wheel does not clean up unrelated keys", () => CheckWheelCleanup("EndActiveGesture", new object[] { Type.Missing }));
            Run("trigger Ctrl is suppressed before Shift+B without re-press", () =>
            {
                PhysicalKeys.Add(162);
                InputActions.ExecuteHotkey("Shift+B", false, ModifierKeys.Control);
                Exact((162, true), (160, false), (66, false), (66, true), (160, true));
            });
            Run("trigger Ctrl is borrowed when target hotkey also requires Ctrl", () =>
            {
                PhysicalKeys.Add(162);
                InputActions.ExecuteHotkey("Ctrl+C", false, ModifierKeys.Control);
                Exact((67, false), (67, true));
            });
            Run("trigger Ctrl is suppressed before Win+Shift+S screenshot", () =>
            {
                PhysicalKeys.Add(162);
                InputActions.ExecuteHotkey("Win+Shift+S", false, ModifierKeys.Control);
                Exact((162, true), (91, false), (160, false), (83, false), (83, true), (160, true), (91, true));
            });
            Run("trigger Alt emits menu mask key before releasing Alt", () =>
            {
                PhysicalKeys.Add(164);
                InputActions.ExecuteHotkey("Shift+B", false, ModifierKeys.Alt);
                Exact((0xE8, false), (0xE8, true), (164, true), (160, false), (66, false), (66, true), (160, true));
            });
            Run("trigger Ctrl is suppressed before Unicode text input", () =>
            {
                PhysicalKeys.Add(162);
                InputActions.SendTextInput("A", ModifierKeys.Control);
                Require(Events.Count == 3 && Events[0].Key == 162 && (Events[0].Flags & 2) != 0 &&
                    Events[1].Key == 0 && (Events[1].Flags & 4) != 0 && Events[1].Scan == 65 &&
                    Events[2].Key == 0 && (Events[2].Flags & 6) == 6 && Events[2].Scan == 65,
                    "unexpected Ctrl-suppressed text sequence");
            });
            Run("non-modifier key tracking blocks mouse trigger and self-heals stale bits", () =>
            {
                var downKeys = new HashSet<int>();
                KeyboardHook.ResetTrackedNonModifierKeysForTesting();
                KeyboardHook.KeyStateOverride = vk => downKeys.Contains(vk) ? unchecked((short)0x8000) : (short)0;
                try
                {
                    Require(!KeyboardHook.HasNonModifierKeyDown(), "fresh state must be clear");
                    downKeys.Add(32); // Space
                    KeyboardHook.TrackPhysicalNonModifierKey(32, true);
                    Require(KeyboardHook.HasNonModifierKeyDown(), "held Space must block mouse trigger");
                    downKeys.Remove(32);
                    KeyboardHook.TrackPhysicalNonModifierKey(32, false);
                    Require(!KeyboardHook.HasNonModifierKeyDown(), "released Space must unblock");

                    // Missed WM_KEYUP self-healing
                    KeyboardHook.TrackPhysicalNonModifierKey(32, true);
                    Require(!KeyboardHook.HasNonModifierKeyDown(), "stale Space bit must self-heal when OS reports up");
                    downKeys.Add(32);
                    Require(!KeyboardHook.HasNonModifierKeyDown(), "healed Space bit must stay cleared until next KeyDown");

                    // Modifiers and lock keys are not tracked as non-modifier blockers
                    downKeys.Clear();
                    downKeys.Add(162); // LCtrl
                    downKeys.Add(160); // LShift
                    downKeys.Add(20);  // CapsLock
                    KeyboardHook.TrackPhysicalNonModifierKey(162, true);
                    KeyboardHook.TrackPhysicalNonModifierKey(160, true);
                    KeyboardHook.TrackPhysicalNonModifierKey(20, true);
                    Require(!KeyboardHook.HasNonModifierKeyDown(), "modifiers and CapsLock must not block");
                }
                finally
                {
                    KeyboardHook.ResetTrackedNonModifierKeysForTesting();
                }
            });
        }
        finally { ActionExecutor.ResetTestSeams(); app.Shutdown(); }
        Console.WriteLine($"RESULT: {_passed} passed, {_failed} failed; all senders fake; no product windows or hooks.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Reset()
    {
        Events.Clear(); Batches.Clear(); PhysicalKeys.Clear();
        InputActions.KeyboardInputSenderOverride = p => Accept(p, (uint)p.Length);
        InputActions.LegacyKeyboardInputOverride = (key, scan, flags, extra) => Events.Add(new(key, scan, flags, extra, true));
        InputActions.KeyboardKeyStateOverride = key => PhysicalKeys.Contains(key) ? unchecked((short)0x8000) : (short)0;
        InputActions.KeyboardMapVirtualKeyOverride = (key, _) => key;
        ActionExecutor.ReleaseStuckModifiersOverride = null;
    }
    private static uint Accept((ushort Key, ushort Scan, uint Flags, nint ExtraInfo)[] packets, uint count)
    {
        var batch = packets.Take((int)count).Select(p => new Event(p.Key, p.Scan, p.Flags, p.ExtraInfo)).ToArray();
        lock (Events) { Batches.Add(batch); Events.AddRange(batch); }
        return count;
    }
    private static void ConcurrentChords()
    {
        using var firstDown = new ManualResetEventSlim();
        using var continueFirst = new ManualResetEventSlim();
        using var secondStarted = new ManualResetEventSlim();
        int held = 0, stopped = 0;
        InputActions.KeyboardKeyStateOverride = key => (key is 17 or 162) && Volatile.Read(ref held) != 0 ? unchecked((short)0x8000) : (short)0;
        InputActions.KeyboardInputSenderOverride = packets =>
        {
            uint accepted = Accept(packets, (uint)packets.Length);
            foreach (var packet in packets)
                if (packet.Key == 162) Volatile.Write(ref held, (packet.Flags & 2) == 0 ? 1 : 0);
            if (packets.Any(p => p.Key == 162 && (p.Flags & 2) == 0) && Interlocked.Exchange(ref stopped, 1) == 0)
            {
                firstDown.Set();
                if (!continueFirst.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("fake sender was not resumed");
            }
            return accepted;
        };
        var first = Task.Factory.StartNew(() => InputActions.ExecuteHotkey("Ctrl+A"), TaskCreationOptions.LongRunning);
        Task? second = null;
        try
        {
            Require(firstDown.Wait(TimeSpan.FromSeconds(5)), "first fake modifier was not reached");
            second = Task.Factory.StartNew(() => { secondStarted.Set(); InputActions.ExecuteHotkey("Ctrl+C"); }, TaskCreationOptions.LongRunning);
            Require(secondStarted.Wait(TimeSpan.FromSeconds(5)), "second call did not start");
            Require(!second.Wait(100), "second input interleaved while the first owned Ctrl");
        }
        finally
        {
            continueFirst.Set();
            if (second != null) Task.WaitAll(first, second); else first.GetAwaiter().GetResult();
        }
        Exact((162, false), (65, false), (65, true), (162, true), (162, false), (67, false), (67, true), (162, true));
    }
    private static void Exact(params (int Key, bool Up)[] expected)
    {
        Require(Events.All(e => !e.Legacy && e.Extra == InputActions.StarPieExtraInfo), "legacy/unmarked input emitted");
        var actual = Events.Select(e => ((int)e.Key, (e.Flags & 2) != 0)).ToArray();
        Require(actual.SequenceEqual(expected), "unexpected input sequence: " + string.Join(",", actual));
    }
    private static void CheckWheelCleanup(string method, object[] args)
    {
        int cleanups = 0;
        ActionExecutor.ReleaseStuckModifiersOverride = () => cleanups++;
        using (var controller = new GestureController(new MouseHook(), new KeyboardHook()))
            typeof(GestureController).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(controller, args);
        Require(cleanups == 0 && Events.Count == 0, "wheel released keys it did not press");
    }
    private static void MustThrow(Action action)
    {
        bool threw = false; try { action(); } catch { threw = true; }
        Require(threw, "failed input was reported as success");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Run(string name, Action action)
    {
        Reset();
        try { action(); _passed++; Console.WriteLine("PASS " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
    }
}
