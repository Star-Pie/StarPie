using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace WinPieGestures;

public class MouseHook
{
	private struct POINT
	{
		public int x;

		public int y;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct MSG
	{
		public nint hwnd;
		public uint message;
		public nuint wParam;
		public nint lParam;
		public uint time;
		public POINT pt;
		public uint lPrivate;
	}

	private struct MSLLHOOKSTRUCT
	{
		public POINT pt;

		public uint mouseData;

		public uint flags;

		public uint time;

		public nint dwExtraInfo;
	}

	private delegate nint LowLevelMouseProc(int nCode, nint wParam, nint lParam);

	private const int WH_MOUSE_LL = 14;

	private const int WM_MOUSEMOVE = 512;

	private const int WM_LBUTTONDOWN = 513;

	private const int WM_LBUTTONUP = 514;

	private const int WM_RBUTTONDOWN = 516;

	private const int WM_RBUTTONUP = 517;

	private const int WM_MBUTTONDOWN = 519;

	private const int WM_MBUTTONUP = 520;

	private const int WM_XBUTTONDOWN = 523;

	private const int WM_XBUTTONUP = 524;

	private const uint WM_QUIT = 18u;

	private const uint PM_NOREMOVE = 0u;

	private const uint MOUSEEVENTF_RIGHTDOWN = 8u;

	private const uint MOUSEEVENTF_RIGHTUP = 16u;

	private const uint MOUSEEVENTF_MIDDLEDOWN = 32u;

	private const uint MOUSEEVENTF_MIDDLEUP = 64u;

	private const uint MOUSEEVENTF_XDOWN = 128u;

	private const uint MOUSEEVENTF_XUP = 256u;

	private const uint XBUTTON1 = 1u;

	private const uint XBUTTON2 = 2u;

	public const nint StarPieExtraInfo = 0x53544152;

	private readonly LowLevelMouseProc _proc;

	private nint _hookId = IntPtr.Zero;

	private readonly object _lifecycleSync = new object();

	private Thread? _hookThread;

	private uint _hookThreadId;

	private ManualResetEventSlim? _hookReady;

	private Exception? _hookStartException;

	private volatile bool _stopRequested;

	private int _isPaused;

	private string? _activeMouseTriggerButton;

	private ProfileTriggerActivation? _activeMouseTriggerActivation;

	private readonly MouseChordTracker _chordTracker = new();

	public bool IsPaused
	{
		get
		{
			return Volatile.Read(ref _isPaused) != 0;
		}
		set
		{
			Volatile.Write(ref _isPaused, value ? 1 : 0);
		}
	}

	public event EventHandler<MouseEventArgs>? OnTriggerButtonDown;

	public event EventHandler<MouseEventArgs>? OnTriggerButtonUp;

	public event EventHandler<MouseEventArgs>? OnMouseMove;

	public event EventHandler<MouseEventArgs>? OnRawMouseEvent;

	public event EventHandler<RawMouseEventArgs>? OnRawMouseButtonEvent;

	public event EventHandler<MouseWheelHookEventArgs>? OnMouseWheel;
	internal event Func<string, bool>? PinnedReleaseDrain;

	internal bool TryDrainPinnedRelease(int message, uint data)
	{
		string? button = message switch
		{
			WM_LBUTTONUP => "LeftButton", WM_RBUTTONUP => "RightButton", WM_MBUTTONUP => "MiddleButton",
			WM_XBUTTONUP => ((data >> 16) & 0xFFFF) == 2 ? "XButton2" : "XButton1", _ => null
		};
		if (button == null || PinnedReleaseDrain?.Invoke(button) != true) return false;
		ForgetActiveTrigger(button);
		return true;
	}

	// 钩子回调线程专用的复用事件实例：订阅方必须同步消费，严禁跨线程或异步持有。
	// 消除每次鼠标移动/滚轮/按键的堆分配，避免 Gen0 GC 抖动干扰手势流畅度。
	private readonly MouseEventArgs _moveArgs = new MouseEventArgs(0.0, 0.0);

	private readonly MouseEventArgs _rawArgs = new MouseEventArgs(0.0, 0.0);

	private readonly MouseEventArgs _triggerDownArgs = new MouseEventArgs(0.0, 0.0);

	private readonly MouseEventArgs _triggerUpArgs = new MouseEventArgs(0.0, 0.0);

	private readonly MouseWheelHookEventArgs _wheelArgs = new MouseWheelHookEventArgs(0, 0.0, 0.0);

	private readonly RawMouseEventArgs _rawButtonArgs = new RawMouseEventArgs(0, "", 0u, false, 0.0, 0.0);

	public event EventHandler<MouseEventArgs>? OnRightButtonDown
	{
		add
		{
			OnTriggerButtonDown += value;
		}
		remove
		{
			OnTriggerButtonDown -= value;
		}
	}

	public event EventHandler<MouseEventArgs>? OnRightButtonUp
	{
		add
		{
			OnTriggerButtonUp += value;
		}
		remove
		{
			OnTriggerButtonUp -= value;
		}
	}

	[DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
	private static extern nint SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, nint hMod, uint dwThreadId);

	[DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool UnhookWindowsHookEx(nint hhk);

	[DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
	private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

	[DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
	private static extern nint GetModuleHandle(string lpModuleName);

	[DllImport("kernel32.dll")]
	private static extern uint GetCurrentThreadId();

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool PeekMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern int GetMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool TranslateMessage(ref MSG lpMsg);

	[DllImport("user32.dll")]
	private static extern nint DispatchMessage(ref MSG lpMsg);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool PostThreadMessage(uint idThread, uint msg, nuint wParam, nint lParam);

	[DllImport("user32.dll")]
	private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, nuint dwExtraInfo);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetCursorPos(out POINT lpPoint);

	public MouseHook()
	{
		_proc = HookCallback;
	}

	public void Start()
	{
		ManualResetEventSlim ready;
		lock (_lifecycleSync)
		{
			if (_hookThread != null && _hookThread.IsAlive)
			{
				return;
			}
			_stopRequested = false;
			_hookStartException = null;
			ready = new ManualResetEventSlim(initialState: false);
			_hookReady = ready;
			_hookThread = new Thread(HookThreadMain)
			{
				IsBackground = true,
				Name = "StarPie.MouseHook",
				Priority = ThreadPriority.AboveNormal
			};
			_hookThread.Start();
		}

		try
		{
			if (!ready.Wait(TimeSpan.FromSeconds(5)))
			{
				throw new TimeoutException("Timed out while starting the low-level mouse hook.");
			}
			Exception? startException;
			lock (_lifecycleSync)
			{
				startException = _hookStartException;
			}
			if (startException != null)
			{
				throw new Exception("Failed to set low-level mouse hook.", startException);
			}
		}
		catch
		{
			Stop();
			throw;
		}
	}

	public void Stop()
	{
		Thread? hookThread;
		uint hookThreadId;
		lock (_lifecycleSync)
		{
			_stopRequested = true;
			hookThread = _hookThread;
			hookThreadId = _hookThreadId;
		}

		if (hookThreadId != 0)
		{
			PostThreadMessage(hookThreadId, WM_QUIT, 0u, IntPtr.Zero);
		}

		if (hookThread != null && hookThread.ManagedThreadId != Environment.CurrentManagedThreadId)
		{
			hookThread.Join(TimeSpan.FromMilliseconds(500));
		}

		lock (_lifecycleSync)
		{
			if (_hookThread == hookThread && (hookThread == null || !hookThread.IsAlive))
			{
				_hookThread = null;
				_hookThreadId = 0;
				_hookReady?.Dispose();
				_hookReady = null;
				_hookId = IntPtr.Zero;
			}
		}
	}

	private void HookThreadMain()
	{
		nint hookId = IntPtr.Zero;
		uint threadId = GetCurrentThreadId();
		lock (_lifecycleSync)
		{
			_hookThreadId = threadId;
		}

		try
		{
			// Force creation of this thread's message queue before Start() can
			// post WM_QUIT during shutdown.
			PeekMessage(out MSG _, IntPtr.Zero, 0u, 0u, PM_NOREMOVE);
			hookId = SetHook(_proc);
			if (hookId == IntPtr.Zero)
			{
				throw new InvalidOperationException("SetWindowsHookEx returned a null hook handle.");
			}
			lock (_lifecycleSync)
			{
				_hookId = hookId;
			}
			_hookReady?.Set();

			MSG message;
			while (!_stopRequested)
			{
				int result = GetMessage(out message, IntPtr.Zero, 0u, 0u);
				if (result <= 0)
				{
					break;
				}
				TranslateMessage(ref message);
				DispatchMessage(ref message);
			}
		}
		catch (Exception ex)
		{
			lock (_lifecycleSync)
			{
				_hookStartException = ex;
			}
			_hookReady?.Set();
		}
		finally
		{
			if (hookId != IntPtr.Zero)
			{
				UnhookWindowsHookEx(hookId);
			}
			lock (_lifecycleSync)
			{
				if (_hookId == hookId)
				{
					_hookId = IntPtr.Zero;
				}
				_hookThreadId = 0;
			}
			_hookReady?.Set();
		}
	}

	private nint SetHook(LowLevelMouseProc proc)
	{
		using Process process = Process.GetCurrentProcess();
		using ProcessModule processModule = process.MainModule;
		if (processModule == null)
		{
			throw new InvalidOperationException("MainModule is null.");
		}
		return SetWindowsHookEx(14, proc, GetModuleHandle(processModule.ModuleName), 0u);
	}

	private nint HookCallback(int nCode, nint wParam, nint lParam)
	{
		if (IsPaused)
		{
			if (nCode >= 0)
			{
				var input = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
				if (input.dwExtraInfo != StarPieExtraInfo)
				{
					int pausedMsg = (int)wParam;
					string? pausedBtn = pausedMsg switch
					{
						WM_LBUTTONDOWN or WM_LBUTTONUP => "LeftButton",
						WM_RBUTTONDOWN or WM_RBUTTONUP => "RightButton",
						_ => null
					};
					bool pausedDown = pausedMsg is WM_LBUTTONDOWN or WM_RBUTTONDOWN;
					if (pausedBtn != null && !pausedDown && _chordTracker.TryConsumeOwnedSecondUp(pausedBtn))
					{
						ForgetActiveTrigger(pausedBtn);
						return 1;
					}
					if (TryDrainPinnedRelease(pausedMsg, input.mouseData)) return 1;
					if (pausedBtn != null) _chordTracker.TrackPhysicalButton(pausedBtn, pausedDown);
				}
			}
			return CallNextHookEx(_hookId, nCode, wParam, lParam);
		}
		if (nCode >= 0)
		{
			MSLLHOOKSTRUCT mSLLHOOKSTRUCT = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
			if (mSLLHOOKSTRUCT.dwExtraInfo == StarPieExtraInfo)
			{
				// StarPie 自发模拟的鼠标事件直接快速放行，杜绝自身捕获与竞争
				return CallNextHookEx(_hookId, nCode, wParam, lParam);
			}

			int num = (int)wParam;
			if (num == 512)
			{
				_chordTracker.OnMouseMove(mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y, ConfigManager.CurrentConfig?.EffectiveChordMoveTolerancePx ?? 10);
				MouseEventArgs e = _moveArgs;
				e.Update(mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y);
				OnMouseMove?.Invoke(this, e);
				if (e.Handled)
				{
					return 1;
				}
				return CallNextHookEx(_hookId, nCode, wParam, lParam);
			}

			if (num == 522) // WM_MOUSEWHEEL
			{
				short delta = (short)((mSLLHOOKSTRUCT.mouseData >> 16) & 0xFFFF);
				MouseWheelHookEventArgs wheelArgs = _wheelArgs;
				wheelArgs.Update(delta, mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y);
				OnMouseWheel?.Invoke(this, wheelArgs);
				if (wheelArgs.Handled)
				{
					return 1; // 拦截原生滚轮滚动，杜绝背景应用程序意外翻页
				}
				return CallNextHookEx(_hookId, nCode, wParam, lParam);
			}

			MouseEventArgs e2 = _rawArgs;
			e2.Update(mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y);
			OnRawMouseEvent?.Invoke(this, e2);
			string text = "";
			bool flag = false;
			bool flag2 = false;
			switch (num)
			{
			case 519:
			case 520:
				text = "MiddleButton";
				flag = num == 519;
				flag2 = num == 520;
				break;
			case 516:
			case 517:
				text = "RightButton";
				flag = num == 516;
				flag2 = num == 517;
				break;
			case 523:
			case 524:
				text = ((((mSLLHOOKSTRUCT.mouseData >> 16) & 0xFFFF) == 2) ? "XButton2" : "XButton1");
				flag = num == 523;
				flag2 = num == 524;
				break;
			case 513:
			case 514:
				text = "LeftButton";
				flag = num == 513;
				flag2 = num == 514;
				break;
			}
			if (!string.IsNullOrEmpty(text))
			{
				System.Windows.Point mousePt = new System.Windows.Point(mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y);
				TargetWindowInfo targetAtPoint = WheelFocusSwitcher.ResolveTarget(mousePt);

				if (flag2 && _chordTracker.TryConsumeOwnedSecondUp(text))
				{
					ForgetActiveTrigger(text);
					return 1;
				}

				RawMouseEventArgs e3 = _rawButtonArgs;
				e3.Update(num, text, mSLLHOOKSTRUCT.mouseData, flag, mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y, targetAtPoint);
				OnRawMouseButtonEvent?.Invoke(this, e3);
				if (e3.Handled)
				{
					_chordTracker.TrackPhysicalButton(text, flag);
					return 1; // 手势等已接管该按键：拦截原生事件
				}

				string activeProc = targetAtPoint.MatchingProcessName;
				if (flag)
				{
					bool chordHandled = false;
					if (_activeMouseTriggerButton == null && !KeyboardHook.HasNonModifierKeyDown() && MouseChordTracker.IsChordParticipant(text))
					{
						var cfg = ConfigManager.CurrentConfig;
						ProfileTriggerActivation? chordActivation = null;
						ChordDownResult chordResult = _chordTracker.OnButtonDown(
							text,
							mSLLHOOKSTRUCT.pt.x,
							mSLLHOOKSTRUCT.pt.y,
							Environment.TickCount64,
							cfg?.EffectiveChordWindowMs ?? 120,
							cfg?.EffectiveChordMoveTolerancePx ?? 10,
							() =>
							{
								ProfileTriggerResolution chordRes = ProfileTriggerRouter.TryResolveMouse(
									activeProc,
									TriggerConfig.LeftRightChordMouseButton,
									KeyboardHook.GetCurrentModifiers(),
									out chordActivation);
								return chordRes == ProfileTriggerResolution.Match && chordActivation != null;
							});
						if (chordResult == ChordDownResult.TriggerChord && chordActivation != null)
						{
							MouseEventArgs e4 = _triggerDownArgs;
							e4.Update(mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y, targetAtPoint);
							e4.TriggerActivation = chordActivation;
							e4.PhysicalMouseButton = text;
							OnTriggerButtonDown?.Invoke(this, e4);
							if (e4.Handled)
							{
								_activeMouseTriggerButton = text;
								_activeMouseTriggerActivation = e4.TriggerActivation ?? chordActivation;
								return 1;
							}
							_chordTracker.AbortChordActivation();
							chordHandled = true;
						}
					}
					else if (MouseChordTracker.IsChordParticipant(text))
					{
						_chordTracker.TrackPhysicalButton(text, isDown: true);
					}

					if (!chordHandled && _activeMouseTriggerButton == null && !KeyboardHook.HasNonModifierKeyDown())
					{
						ProfileTriggerResolution resolution = ProfileTriggerRouter.TryResolveMouse(
							activeProc,
							text,
							KeyboardHook.GetCurrentModifiers(),
							out ProfileTriggerActivation? activation);
						if (resolution == ProfileTriggerResolution.Match && activation != null)
						{
							MouseEventArgs e4 = _triggerDownArgs;
							e4.Update(mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y, targetAtPoint);
							e4.TriggerActivation = activation;
							e4.PhysicalMouseButton = text;
							OnTriggerButtonDown?.Invoke(this, e4);
							if (e4.Handled)
							{
								_activeMouseTriggerButton = text;
								_activeMouseTriggerActivation = e4.TriggerActivation ?? activation;
								return 1;
							}
						}
					}
				}
				else if (flag2)
				{
					ChordUpResult chordUp = _chordTracker.OnButtonUp(text);
					if (chordUp == ChordUpResult.SwallowOwnedRemainder)
					{
						ForgetActiveTrigger(text);
						return 1;
					}
					if (chordUp is ChordUpResult.ReleaseAndSwallow or ChordUpResult.ReleaseAndPassThrough)
					{
						ProfileTriggerActivation? activation = _activeMouseTriggerActivation;
						_activeMouseTriggerButton = null;
						_activeMouseTriggerActivation = null;
						if (activation != null)
						{
							MouseEventArgs e5 = _triggerUpArgs;
							e5.Update(mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y, targetAtPoint);
							e5.TriggerActivation = activation;
							e5.PhysicalMouseButton = text;
							OnTriggerButtonUp?.Invoke(this, e5);
							if (chordUp == ChordUpResult.ReleaseAndSwallow && e5.Handled)
							{
								return 1;
							}
						}
						// First button DOWN was passed through, so its UP must never be swallowed.
						return CallNextHookEx(_hookId, nCode, wParam, lParam);
					}
					if (string.Equals(text, _activeMouseTriggerButton, StringComparison.OrdinalIgnoreCase))
					{
						ProfileTriggerActivation? activation = _activeMouseTriggerActivation;
						_activeMouseTriggerButton = null;
						_activeMouseTriggerActivation = null;
						if (activation != null)
						{
							MouseEventArgs e5 = _triggerUpArgs;
							e5.Update(mSLLHOOKSTRUCT.pt.x, mSLLHOOKSTRUCT.pt.y, targetAtPoint);
							e5.TriggerActivation = activation;
							e5.PhysicalMouseButton = text;
							OnTriggerButtonUp?.Invoke(this, e5);
							if (e5.Handled)
							{
								return 1;
							}
						}
					}
				}
			}
		}
		return CallNextHookEx(_hookId, nCode, wParam, lParam);
	}

	// Used only on the mouse hook thread when a cancelled pinned session drains its owned release.
	internal void ForgetActiveTrigger(string button)
	{
		_chordTracker.ForgetActiveChord(button);
		if (string.Equals(_activeMouseTriggerButton, button, StringComparison.OrdinalIgnoreCase))
		{
			_activeMouseTriggerButton = null;
			_activeMouseTriggerActivation = null;
		}
	}

	internal Action<string>? ReplayTriggerClickOverride { get; set; }

	public void ReplayTriggerClick(string? triggerButton = null)
	{
		string text = triggerButton ?? ConfigManager.CurrentConfig?.TriggerButton ?? "RightButton";
		if (ReplayTriggerClickOverride is { } replay)
		{
			replay(text);
			return;
		}
		nuint extra = (nuint)StarPieExtraInfo;
		switch (text)
		{
		case "LeftButton":
			mouse_event(2u, 0u, 0u, 0u, extra);
			System.Threading.Thread.Sleep(2);
			mouse_event(4u, 0u, 0u, 0u, extra);
			break;
		case "MiddleButton":
			mouse_event(32u, 0u, 0u, 0u, extra);
			System.Threading.Thread.Sleep(2);
			mouse_event(64u, 0u, 0u, 0u, extra);
			break;
		case "XButton1":
			mouse_event(128u, 0u, 0u, 1u, extra);
			System.Threading.Thread.Sleep(2);
			mouse_event(256u, 0u, 0u, 1u, extra);
			break;
		case "XButton2":
			mouse_event(128u, 0u, 0u, 2u, extra);
			System.Threading.Thread.Sleep(2);
			mouse_event(256u, 0u, 0u, 2u, extra);
			break;
		default:
			mouse_event(8u, 0u, 0u, 0u, extra);
			System.Threading.Thread.Sleep(2);
			mouse_event(16u, 0u, 0u, 0u, extra);
			break;
		}
	}

	public void ReplayRightClick()
	{
		ReplayTriggerClick("RightButton");
	}
}
