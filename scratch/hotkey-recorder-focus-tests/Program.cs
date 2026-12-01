using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinPieGestures;

// Headless (never Window.Show) regression: passive focus restore must not auto-start recorder recording.
internal static class Program
{
    private static readonly (string Name, Action<Subject> Test)[] Tests =
    {
        ("passive GotKeyboardFocus never starts recording", PassiveFocus),
        ("Space/Enter start recording; other keys pass through", KeyboardActivation),
        ("exit paths clear logical focus and stay idle on refocus", ExitClearsFocus),
        ("LostKeyboardFocus cancels only for OldFocus == self and keeps other focus", LostFocusGuard),
        ("PART_ClearButton is non-focusable", ClearButtonNotFocusable),
    };

    [STAThread]
    private static int Main()
    {
        int passed = 0, failed = 0;
        foreach (Func<Subject> make in new Func<Subject>[] { Hotkey, SingleKey })
        {
            foreach (var (name, test) in Tests)
            {
                var s = make();
                string label = $"{s.Box.GetType().Name} {name}";
                try { test(s); passed++; Console.WriteLine($"PASS {label}"); }
                catch (Exception ex) { failed++; Console.WriteLine($"FAIL {label}: {ex.Message}"); }
            }
        }
        Console.WriteLine($"Summary: {passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    private static Subject Hotkey()
    {
        // HotkeyRecorderBox's themed template is unavailable headless; only PART_ClearButton matters here.
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.AppendChild(new FrameworkElementFactory(typeof(Button), "PART_ClearButton"));
        var box = new HotkeyRecorderBox { Template = new ControlTemplate(typeof(HotkeyRecorderBox)) { VisualTree = grid } };
        var s = new Subject(box, () => box.IsRecording,
            start: () => box.ShowExclusiveRecordingState("Recording..."),
            commit: () =>
            {
                box.SetRecordedHotkey("Ctrl + K");
                Assert(box.HotkeyText == "Ctrl + K", $"expected 'Ctrl + K', got '{box.HotkeyText}'");
            },
            // Mirrors SettingsWindow.CancelExclusiveRecordingIfActive() on Deactivated / Esc.
            cancel: () => box.IsRecording = false);
        box.RecordingStarted += (_, _) => s.Started++;
        box.RecordingCancelled += (_, _) => s.Cancelled++;
        return s;
    }

    private static Subject SingleKey()
    {
        var box = new SingleKeyRecorderBox();
        var s = new Subject(box, () => box.IsRecording, box.StartRecording, () => box.SetKey("F1"), box.CancelRecording);
        box.RecordingStarted += (_, _) => s.Started++;
        box.RecordingCancelled += (_, _) => s.Cancelled++;
        return s;
    }

    private static void PassiveFocus(Subject s)
    {
        // WM_ACTIVATE / HwndSource._restoreFocus / ContextMenu close / Tab all arrive as plain GotKeyboardFocus.
        GotFocus(s.Box);
        Assert(!s.IsRecording() && s.Started == 0, "passive GotKeyboardFocus must not start recording");
    }

    private static void KeyboardActivation(Subject s)
    {
        Assert(!Press(s.Box, Key.A).Handled && !s.IsRecording() && s.Started == 0, "ordinary key while idle must pass through");
        Assert(Press(s.Box, Key.Space).Handled && s.IsRecording() && s.Started == 1, "Space while idle must start recording");
        s.Cancel();
        Assert(Press(s.Box, Key.Return).Handled && s.IsRecording() && s.Started == 2, "Enter while idle must start recording");
    }

    private static void ExitClearsFocus(Subject s)
    {
        foreach (var (name, exit) in new[] { ("commit", s.Commit), ("cancel", s.Cancel) })
        {
            FocusManager.SetFocusedElement(s.Window, s.Box);
            s.Start();
            int started = s.Started;
            exit();
            Assert(!s.IsRecording() && FocusManager.GetFocusedElement(s.Window) == null, $"{name} must exit recording and clear logical focus");
            GotFocus(s.Box);
            Assert(!s.IsRecording() && s.Started == started, $"focus return after {name} must not restart recording");
        }
    }

    private static void LostFocusGuard(Subject s)
    {
        s.Start();
        LostFocus(s.Box, s.Other, null);
        Assert(s.IsRecording() && s.Cancelled == 0, "bubbled LostKeyboardFocus (OldFocus != self) must not cancel recording");

        FocusManager.SetFocusedElement(s.Window, s.Other);
        LostFocus(s.Box, s.Box, s.Other);
        Assert(!s.IsRecording() && s.Cancelled == 1, "own LostKeyboardFocus must cancel recording exactly once");
        Assert(ReferenceEquals(FocusManager.GetFocusedElement(s.Window), s.Other), "another control's logical focus must survive");
    }

    private static void ClearButtonNotFocusable(Subject s)
    {
        Assert(s.Box.ApplyTemplate(), "template should apply");
        Assert(s.Box.Template.FindName("PART_ClearButton", s.Box) is Button { Focusable: false }, "PART_ClearButton must not be focusable");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // The recorder overrides are protected; invoke them directly instead of routing through a shown window.
    private static T Call<T>(UIElement target, string method, T args)
    {
        typeof(UIElement).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, new object?[] { args });
        return args;
    }

    private static void GotFocus(UIElement target) => Call(target, "OnGotKeyboardFocus",
        new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, null, target) { RoutedEvent = Keyboard.GotKeyboardFocusEvent });

    private static void LostFocus(UIElement target, IInputElement oldFocus, IInputElement? newFocus) => Call(target, "OnLostKeyboardFocus",
        new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, oldFocus, newFocus) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });

    private static KeyEventArgs Press(UIElement target, Key key) => Call(target, "OnPreviewKeyDown",
        new KeyEventArgs(Keyboard.PrimaryDevice, new NullSource(), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    private sealed class Subject
    {
        public readonly Window Window = new();
        public readonly Button Other = new();
        public readonly Control Box;
        public readonly Func<bool> IsRecording;
        public readonly Action Start, Commit, Cancel;
        public int Started, Cancelled;

        public Subject(Control box, Func<bool> isRecording, Action start, Action commit, Action cancel)
        {
            (Box, IsRecording, Start, Commit, Cancel) = (box, isRecording, start, commit, cancel);
            Window.Content = new Grid { Children = { box, Other } };
        }
    }

    // KeyEventArgs rejects a null input source.
    private sealed class NullSource : PresentationSource
    {
        public override Visual? RootVisual { get; set; }
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }
}
