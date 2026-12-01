using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinPieGestures;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static readonly MethodInfo OnGotKeyboardFocusMethod =
        typeof(UIElement).GetMethod("OnGotKeyboardFocus", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo OnLostKeyboardFocusMethod =
        typeof(UIElement).GetMethod("OnLostKeyboardFocus", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo OnPreviewKeyDownMethod =
        typeof(UIElement).GetMethod("OnPreviewKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;

    [STAThread]
    private static int Main()
    {
        Run("HotkeyRecorderBox passive GotKeyboardFocus never starts recording", TestHotkeyPassiveFocusDoesNotRecord);
        Run("HotkeyRecorderBox Space/Enter start recording; other keys do not", TestHotkeyKeyboardActivation);
        Run("HotkeyRecorderBox exit paths clear logical focus and stay idle if focus returns", TestHotkeyExitAndRefocus);
        Run("HotkeyRecorderBox LostKeyboardFocus guards OldFocus and preserves other control focus", TestHotkeyLostFocusGuards);
        Run("HotkeyRecorderBox template clear button is non-focusable", TestHotkeyClearButtonNotFocusable);
        Run("SingleKeyRecorderBox passive GotKeyboardFocus never starts recording", TestSingleKeyPassiveFocusDoesNotRecord);
        Run("SingleKeyRecorderBox Space/Enter start recording; other keys do not", TestSingleKeyKeyboardActivation);
        Run("SingleKeyRecorderBox exit paths clear logical focus and stay idle if focus returns", TestSingleKeyExitAndRefocus);
        Run("SingleKeyRecorderBox LostKeyboardFocus guards OldFocus and preserves other control focus", TestSingleKeyLostFocusGuards);
        Run("SingleKeyRecorderBox template clear button is non-focusable", TestSingleKeyClearButtonNotFocusable);

        Console.WriteLine($"Summary: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"FAIL {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static (Window window, T recorder, Button otherButton) CreateHost<T>() where T : UIElement, new()
    {
        var window = new Window { ShowActivated = false };
        var scope = new Grid();
        var recorder = new T();
        var otherButton = new Button { Content = "Save" };
        scope.Children.Add(recorder);
        scope.Children.Add(otherButton);
        window.Content = scope;
        return (window, recorder, otherButton);
    }

    private static void InvokeGotKeyboardFocus(UIElement target, IInputElement? oldFocus, IInputElement? newFocus)
    {
        var args = new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, oldFocus, newFocus)
        {
            RoutedEvent = Keyboard.GotKeyboardFocusEvent
        };
        OnGotKeyboardFocusMethod.Invoke(target, new object[] { args });
    }

    private static void InvokeLostKeyboardFocus(UIElement target, IInputElement? oldFocus, IInputElement? newFocus)
    {
        var args = new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, oldFocus, newFocus)
        {
            RoutedEvent = Keyboard.LostKeyboardFocusEvent
        };
        OnLostKeyboardFocusMethod.Invoke(target, new object[] { args });
    }

    private static KeyEventArgs InvokePreviewKeyDown(UIElement target, Key key)
    {
        var source = new DummyPresentationSource(target);
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        OnPreviewKeyDownMethod.Invoke(target, new object[] { args });
        return args;
    }

    private static void TestHotkeyPassiveFocusDoesNotRecord()
    {
        var (_, recorder, otherButton) = CreateHost<HotkeyRecorderBox>();
        int startedCount = 0;
        recorder.RecordingStarted += (_, _) => startedCount++;

        // Passive focus restoration (WM_ACTIVATE / HwndSource._restoreFocus / ContextMenu close / Tab)
        InvokeGotKeyboardFocus(recorder, null, recorder);
        Assert(!recorder.IsRecording, "passive GotKeyboardFocus on self must not start recording");
        Assert(startedCount == 0, $"expected 0 RecordingStarted, got {startedCount}");

        InvokeGotKeyboardFocus(recorder, null, otherButton);
        Assert(!recorder.IsRecording && startedCount == 0, "bubbled GotKeyboardFocus must not start recording");
    }

    private static void TestHotkeyKeyboardActivation()
    {
        var (_, recorder, _) = CreateHost<HotkeyRecorderBox>();
        int startedCount = 0;
        recorder.RecordingStarted += (_, _) => startedCount++;

        var aArgs = InvokePreviewKeyDown(recorder, Key.A);
        Assert(!recorder.IsRecording && startedCount == 0 && !aArgs.Handled,
            "ordinary key while not recording must not start recording or swallow key");

        var spaceArgs = InvokePreviewKeyDown(recorder, Key.Space);
        Assert(recorder.IsRecording && startedCount == 1 && spaceArgs.Handled,
            "Space while focused and idle should start recording");

        recorder.IsRecording = false;
        var enterArgs = InvokePreviewKeyDown(recorder, Key.Return);
        Assert(recorder.IsRecording && startedCount == 2 && enterArgs.Handled,
            "Enter while focused and idle should start recording");
    }

    private static void TestHotkeyExitAndRefocus()
    {
        var (window, recorder, _) = CreateHost<HotkeyRecorderBox>();
        int startedCount = 0;
        recorder.RecordingStarted += (_, _) => startedCount++;

        FocusManager.SetFocusedElement(window, recorder);
        recorder.ShowExclusiveRecordingState("Recording...");
        recorder.SetRecordedHotkey("Ctrl + K");

        Assert(!recorder.IsRecording, "SetRecordedHotkey should exit recording");
        Assert(recorder.HotkeyText == "Ctrl + K", $"expected 'Ctrl + K', got '{recorder.HotkeyText}'");
        Assert(FocusManager.GetFocusedElement(window) == null, "SetRecordedHotkey should clear logical focus");

        // Even if WPF restores keyboard focus directly (e.g. HwndSource._restoreFocus / ContextMenu close),
        // recording must not restart.
        InvokeGotKeyboardFocus(recorder, null, recorder);
        Assert(!recorder.IsRecording && startedCount == 0,
            "focus return after SetRecordedHotkey must not restart recording");

        // Matches SettingsWindow.CancelExclusiveRecordingIfActive() on Deactivated / Esc
        FocusManager.SetFocusedElement(window, recorder);
        recorder.ShowExclusiveRecordingState("Recording...");
        recorder.IsRecording = false;
        Assert(FocusManager.GetFocusedElement(window) == null, "external IsRecording=false should clear logical focus");

        InvokeGotKeyboardFocus(recorder, null, recorder);
        Assert(!recorder.IsRecording && startedCount == 0,
            "focus return after external cancel must not restart recording");
    }

    private static void TestHotkeyLostFocusGuards()
    {
        var (window, recorder, otherButton) = CreateHost<HotkeyRecorderBox>();
        int cancelledCount = 0;
        recorder.RecordingCancelled += (_, _) => cancelledCount++;

        // Bubbled LostKeyboardFocus from another element must not cancel active recording
        recorder.IsRecording = true;
        InvokeLostKeyboardFocus(recorder, otherButton, null);
        Assert(recorder.IsRecording && cancelledCount == 0,
            "LostKeyboardFocus with OldFocus != recorder must not cancel recording");

        // LostKeyboardFocus on self cancels recording and does not disturb another control's logical focus
        FocusManager.SetFocusedElement(window, otherButton);
        InvokeLostKeyboardFocus(recorder, recorder, otherButton);
        Assert(!recorder.IsRecording && cancelledCount == 1,
            "LostKeyboardFocus on self should exit recording and fire RecordingCancelled once");
        Assert(ReferenceEquals(FocusManager.GetFocusedElement(window), otherButton),
            "other control's logical focus must remain intact");
    }

    private static void TestHotkeyClearButtonNotFocusable()
    {
        var (_, recorder, _) = CreateHost<HotkeyRecorderBox>();
        var template = new ControlTemplate(typeof(HotkeyRecorderBox));
        var borderFactory = new FrameworkElementFactory(typeof(Border), "PART_Border");
        var gridFactory = new FrameworkElementFactory(typeof(Grid));
        gridFactory.AppendChild(new FrameworkElementFactory(typeof(TextBlock), "PART_DisplayText"));
        gridFactory.AppendChild(new FrameworkElementFactory(typeof(Button), "PART_ClearButton"));
        borderFactory.AppendChild(gridFactory);
        template.VisualTree = borderFactory;
        recorder.Template = template;

        Assert(recorder.ApplyTemplate(), "HotkeyRecorderBox template should apply");
        var clearBtn = recorder.Template.FindName("PART_ClearButton", recorder) as Button;
        Assert(clearBtn != null && !clearBtn.Focusable, "HotkeyRecorderBox PART_ClearButton must not be focusable");
    }

    private static void TestSingleKeyPassiveFocusDoesNotRecord()
    {
        var (_, recorder, otherButton) = CreateHost<SingleKeyRecorderBox>();
        int startedCount = 0;
        recorder.RecordingStarted += (_, _) => startedCount++;

        InvokeGotKeyboardFocus(recorder, null, recorder);
        Assert(!recorder.IsRecording && startedCount == 0,
            "SingleKeyRecorderBox passive GotKeyboardFocus must not start recording");

        InvokeGotKeyboardFocus(recorder, null, otherButton);
        Assert(!recorder.IsRecording && startedCount == 0,
            "SingleKeyRecorderBox bubbled GotKeyboardFocus must not start recording");
    }

    private static void TestSingleKeyKeyboardActivation()
    {
        var (_, recorder, _) = CreateHost<SingleKeyRecorderBox>();
        int startedCount = 0;
        recorder.RecordingStarted += (_, _) => startedCount++;

        var aArgs = InvokePreviewKeyDown(recorder, Key.A);
        Assert(!recorder.IsRecording && startedCount == 0 && !aArgs.Handled,
            "SingleKeyRecorderBox ordinary key while idle must not start recording");

        var spaceArgs = InvokePreviewKeyDown(recorder, Key.Space);
        Assert(recorder.IsRecording && startedCount == 1 && spaceArgs.Handled,
            "SingleKeyRecorderBox Space while idle should start recording");

        recorder.CancelRecording();
        var enterArgs = InvokePreviewKeyDown(recorder, Key.Return);
        Assert(recorder.IsRecording && startedCount == 2 && enterArgs.Handled,
            "SingleKeyRecorderBox Enter while idle should start recording");
    }

    private static void TestSingleKeyExitAndRefocus()
    {
        var (window, recorder, _) = CreateHost<SingleKeyRecorderBox>();
        int startedCount = 0;
        recorder.RecordingStarted += (_, _) => startedCount++;

        FocusManager.SetFocusedElement(window, recorder);
        recorder.StartRecording();
        Assert(startedCount == 1, "explicit StartRecording should fire RecordingStarted once");
        recorder.SetKey("F1");
        Assert(!recorder.IsRecording && FocusManager.GetFocusedElement(window) == null,
            "SetKey should exit recording and clear logical focus");

        InvokeGotKeyboardFocus(recorder, null, recorder);
        Assert(!recorder.IsRecording && startedCount == 1,
            "focus return after SetKey must not restart recording");

        FocusManager.SetFocusedElement(window, recorder);
        recorder.StartRecording();
        recorder.CancelRecording();
        Assert(!recorder.IsRecording && FocusManager.GetFocusedElement(window) == null,
            "CancelRecording should exit recording and clear logical focus");

        InvokeGotKeyboardFocus(recorder, null, recorder);
        Assert(!recorder.IsRecording && startedCount == 2,
            "focus return after CancelRecording must not restart recording");
    }

    private static void TestSingleKeyLostFocusGuards()
    {
        var (window, recorder, otherButton) = CreateHost<SingleKeyRecorderBox>();
        int cancelledCount = 0;
        recorder.RecordingCancelled += (_, _) => cancelledCount++;

        recorder.StartRecording();
        InvokeLostKeyboardFocus(recorder, otherButton, null);
        Assert(recorder.IsRecording && cancelledCount == 0,
            "SingleKeyRecorderBox LostKeyboardFocus with OldFocus != recorder must not cancel recording");

        FocusManager.SetFocusedElement(window, otherButton);
        InvokeLostKeyboardFocus(recorder, recorder, otherButton);
        Assert(!recorder.IsRecording && cancelledCount == 1,
            "SingleKeyRecorderBox LostKeyboardFocus on self should cancel recording once");
        Assert(ReferenceEquals(FocusManager.GetFocusedElement(window), otherButton),
            "SingleKeyRecorderBox LostKeyboardFocus must preserve other control's logical focus");
    }

    private static void TestSingleKeyClearButtonNotFocusable()
    {
        var (_, recorder, _) = CreateHost<SingleKeyRecorderBox>();
        Assert(recorder.ApplyTemplate(), "SingleKeyRecorderBox default template should apply");
        var clearBtn = recorder.Template.FindName("PART_ClearButton", recorder) as Button;
        Assert(clearBtn != null && !clearBtn.Focusable, "SingleKeyRecorderBox PART_ClearButton must not be focusable");
    }

    private sealed class DummyPresentationSource : PresentationSource
    {
        private Visual _rootVisual;

        public DummyPresentationSource(Visual rootVisual) => _rootVisual = rootVisual;

        public override Visual RootVisual
        {
            get => _rootVisual;
            set => _rootVisual = value;
        }

        public override bool IsDisposed => false;

        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }
}
