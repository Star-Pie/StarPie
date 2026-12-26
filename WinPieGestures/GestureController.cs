using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

using StarPie.Plugin;
using WinPieGestures.Plugins;

namespace WinPieGestures;

public partial class GestureController : IDisposable
{
	private struct POINT
	{
		public int x;

		public int y;
	}

	private readonly MouseHook _mouseHook;

	private readonly KeyboardHook? _keyboardHook;

	private RadialWindow? _radialWindow;

	private Point _startPoint;

	// 手势起点所在显示器的 DPI 缩放系数,用于将物理像素位移归一化为 DIP,
	// 保证多显示器混合 DPI 环境下滑动阈值与扇区命中判定一致。
	private double _currentDpiScaleX = 1.0;

	private double _currentDpiScaleY = 1.0;

	private volatile bool _isWaitingForThreshold;

	private volatile bool _isGestureActive;

	// 长按触发（可选）：钩子跑在独立后台线程，用 System.Threading.Timer（不依赖线程 Dispatcher），
	// 代数(Generation)防止旧回调触发到新手势；激活经主线程 Dispatcher 执行。
	private IDisposable? _longPressTimer;

	internal Func<Action, TimeSpan, IDisposable>? LongPressTimerFactoryOverride { get; set; }
	internal Func<Point, WheelProfile, long, WheelFocusSession?, bool>? LongPressPresentationOverride { get; set; }
	internal Func<Point>? LongPressPointerOverride { get; set; }
	internal Func<Point?>? KeyboardReleasePointerOverride { get; set; }

	private int _longPressGeneration;

	private readonly object _longPressLock = new object();

	private static bool IsLongPressOnlyTriggerEnabled =>
		ConfigManager.CurrentConfig.LongPressTrigger && ConfigManager.CurrentConfig.LongPressOnlyTrigger;

	private bool IsMovementTriggerSuppressed => IsLongPressOnlyTriggerEnabled ||
		(ConfigManager.CurrentConfig.LongPressTrigger && _activeTrigger?.TriggerType == "Mouse" &&
		 string.Equals(_activeTrigger.MouseButton ?? ConfigManager.CurrentConfig.TriggerButton, "LeftButton", StringComparison.OrdinalIgnoreCase));

	private bool _mouseTriggerDown;

	private volatile bool _disposed;

	private readonly SubmenuLockTracker _submenuLock = new();
	private bool _suppressPrimaryOnRelease;

	private WheelFocusSession? _currentWheelFocusSession;

	private WheelFocusSession? _pendingExecutionSession;

	// 鼠标右键释放防抖：UP 先进入短暂稳定等待，若窗口内再次收到 DOWN，
	// 则判定为微动抖动并继续当前手势，不关闭轮盘、不执行动作。
	private readonly object _mouseReleaseDebounceLock = new object();

	private System.Threading.Timer? _mouseReleaseDebounceTimer;

	private int _mouseReleaseDebounceGeneration;

	private bool _mouseReleasePending;

	private Point _pendingMouseReleasePosition;

	private string _pendingMouseReleaseButton = "RightButton";

	private ProfileTriggerActivation? _pendingMouseReleaseActivation;

	private PluginInteractionSession? _interactionSession;

	// ---- 键盘触发穿透模式 ----
	// 触发键 KeyDown/KeyUp 一律原生放行，仅用持握时长+拖动阈值唤出轮盘。
	// _kbTriggerWaiting 区分"键盘触发正在等待阈值"与鼠标触发的等待态（后者仍需吞键）。
	private volatile bool _kbTriggerWaiting;
	private TargetWindowInfo? _keyboardMatchingTarget;
	private nint _keyboardPanelTarget;
	private uint _keyboardPanelTargetPid;

	// 触发键按下时刻（Environment.TickCount64），用于 200ms 持握门槛，防止快速敲击+甩动误唤轮盘。
	private long _kbTriggerDownTick;

	private const int KeyboardTriggerMinHoldMs = 200;

	// ---- 鼠标手势（画轨迹识别；延迟分段缓冲：短段过滤 + 相邻同向合并 + 完全匹配才触发）----
	private bool _gestureMode;

	private bool _gestureWaiting;

	private bool _gestureTracking;

	private Point _gesturePressPoint;

	private Point _gestureLastSample;

	private readonly List<(int dir, double len)> _gestureRuns = new List<(int, double)>();

	// 图样缓存的有效性由“行程列表版本 + 待决段方向 + 待决段是否达到灵敏度阈值 + 当前灵敏度”共同决定。
	// 待决段长度在未跨越阈值前变化不会改变最终图样，因此可安全复用缓存。
	private int _gestureRunsVersion;

	private int _patternCacheRunsVersion = -1;

	private int _patternCachePendingDir = -2;

	private bool _patternCachePendingIncluded;

	private double _patternCacheSegmentMin = double.NaN;

	private string _cachedPattern = string.Empty;

	// 提示文本额外绑定图样和配置修订号，避免修改手势映射后继续显示旧动作名。
	private string _cachedHintPattern = string.Empty;

	private long _cachedHintConfigurationRevision = -1L;

	private string _cachedHint = string.Empty;

	private int _gesturePendingDir = -1;

	private double _gesturePendingLen;

	// 手势轨迹浮层（可视化）
	private GestureTrailOverlay? _trail;

	private double _trailLastX = double.NaN;

	private double _trailLastY = double.NaN;

	private double _trailScaleX = 1.0;

	private double _trailScaleY = 1.0;

	/// <summary>轻点回放后，下一次该键事件放行（SendInput 重放的按下需穿透给应用）。</summary>
	private bool _gestureReplayPending;

	private WheelProfile? _activeProfile;

	private int _selectedSectorIndex = -1;

	private int _selectedSubSectorIndex = -1;

	private Point _lastMovePoint;

	private bool _lastEscapedState;

	private bool _lastShowSubTier;

	// Mouse hooks can outpace WPF rendering. Keep one pending visual update and
	// overwrite it with the newest state instead of queueing every intermediate
	// sector transition on the UI dispatcher.
	private readonly object _uiUpdateSync = new object();

	private long _gestureVersion;

	private bool _highlightUpdateScheduled;

	private int _pendingSectorIndex = -1;

	private int _pendingSubSectorIndex = -1;

	private bool _pendingEscape;

	private bool _pendingShowSubTier;

	private long _pendingGestureVersion;

	// ---- 音量"拖距调音"（次级轮盘）：音量加/减扇区越过子轮盘触发距离后，
	//      以拖出距离增量映射系统音量并实时写盘；外甩取消恢复基准音量 ----
	private bool _volumeAdjustActive;

	private bool _volumeGestureTookOver;

	private float _volumeBaseline = -1f;

	private double _volumeBaselineDist;

	private float _volumeLastPercent = -1f;

	// Last system OSD (volume flyout) refresh tick; throttled to avoid flicker on fast drags
	private long _volumeLastOsdTick;

	// Sector locked at the moment the volume adjust takes over. Once active, small angle
	// drift into a neighbouring (non-volume) sector must never cancel the ongoing adjust.
	private int _volumeLockedSector = -1;
	// Distance of the previous processed frame while adjusting. A sudden large
	// positive jump is treated as an intentional flick-out and cancels to baseline.
	private double _volumeFlickPrevDist = -1.0;
	// Latches true when this gesture was cancelled by a flick-out. A cancelled gesture
	// must not re-enter adjust while the trigger button is still held, otherwise the
	// volume snaps back to baseline and is immediately dragged again in the same press.
	private bool _volumeFlickCancelled;
	// Over-travel past a pinned 0%/100% volume: -1.0 while not pinned. Once the clamp
	// kicks in this stores the travel at that instant, so a continued outward drag
	// beyond the over-travel cancel distance aborts the gesture and restores baseline.
	private double _volumeMaxedOutDist = -1.0;

	private bool _volumePreviewScheduled;

	private int _pendingVolumePercent = -1;

	private long _pendingVolumePreviewVersion;

	private TriggerConfig? _activeTrigger;

	private ProfileTriggerActivation? _activeActivation;

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetCursorPos(out POINT lpPoint);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetCursorPos(int X, int Y);

	[DllImport("user32.dll")]
	private static extern nint WindowFromPoint(POINT Point);

	[DllImport("user32.dll")]
	private static extern nint GetAncestor(nint hwnd, uint gaFlags);
	private const uint GA_ROOT = 2;

	[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
	private static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);

	/// <summary>
	/// 检测物理坐标是否位于 Windows 任务栏、辅助屏任务栏、托盘通知区或溢出窗口之上。
	/// 避免星盘低级鼠标钩子截断任务栏右键菜单、跳转列表 (JumpList) 或托盘图标原生点击。
	/// </summary>
	internal static bool IsTaskbarWindowClass(string? className) =>
		string.Equals(className, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(className, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(className, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(className, "TopLevelWindowForOverflowXamlIsland", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(className, "TrayNotifyWnd", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(className, "TaskListThumbnailWnd", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(className, "TaskListOverlayWnd", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(className, "MSTaskListWClass", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(className, "MSTaskSwWClass", StringComparison.OrdinalIgnoreCase);

	internal static bool IsTaskbarExplorerPopupClass(string? className, string? processName)
	{
		if (!string.Equals(className, "XamlExplorerHostIslandWindow", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		string clean = (processName ?? string.Empty).Trim();
		if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
		{
			clean = clean[..^4];
		}
		return string.Equals(clean, "explorer", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsPointOnTaskbar(Point physicalPt)
	{
		try
		{
			POINT pt = new POINT { x = (int)Math.Round(physicalPt.X), y = (int)Math.Round(physicalPt.Y) };
			nint hWnd = WindowFromPoint(pt);
			if (hWnd == IntPtr.Zero)
			{
				return false;
			}
			nint rootHwnd = GetAncestor(hWnd, GA_ROOT);
			if (rootHwnd == IntPtr.Zero)
			{
				rootHwnd = hWnd;
			}

			StringBuilder sb = new StringBuilder(128);
			if (GetClassName(rootHwnd, sb, 128) > 0)
			{
				string rootClass = sb.ToString();
				if (IsTaskbarWindowClass(rootClass))
				{
					return true;
				}
				if (string.Equals(rootClass, "XamlExplorerHostIslandWindow", StringComparison.OrdinalIgnoreCase) &&
				    IsTaskbarExplorerPopupClass(rootClass, ActiveWindowHelper.GetProcessNameForWindow(rootHwnd)))
				{
					return true;
				}
			}

			if (rootHwnd != hWnd)
			{
				sb.Clear();
				if (GetClassName(hWnd, sb, 128) > 0 && IsTaskbarWindowClass(sb.ToString()))
				{
					return true;
				}
			}
			return false;
		}
		catch
		{
			return false;
		}
	}

	public GestureController(MouseHook mouseHook, KeyboardHook? keyboardHook = null)
	{
		_mouseHook = mouseHook;
		_keyboardHook = keyboardHook;
		_mouseHook.OnTriggerButtonDown += Hook_OnTriggerButtonDown;
		_mouseHook.OnTriggerButtonUp += Hook_OnTriggerButtonUp;
		_mouseHook.OnMouseMove += Hook_OnMouseMove;
		_mouseHook.OnRawMouseButtonEvent += Hook_OnRawMouseButton;
		_mouseHook.OnMouseWheel += Hook_OnMouseWheel;
		_mouseHook.PinnedReleaseDrain += _pinState.ConsumeMouseUp;
		ConfigManager.ConfigurationChanged += PinnedConfigurationChanged;
		if (_keyboardHook != null)
		{
			_keyboardHook.OnKeyDown += KeyboardHook_OnKeyDown;
			_keyboardHook.OnKeyUp += KeyboardHook_OnKeyUp;
			_keyboardHook.PinnedReleaseDrain += DrainPinnedKey;
			_keyboardHook.PinnedArrowPressed += QueuePinnedArrow;
		}
	}

	private long BeginGestureTracking()
	{
		RequestPortalStop();
		EndPinnedTracking();
		_pinState.Begin(ConfigManager.CurrentConfig.PinWheelAfterTrigger);
		_keyboardMatchingTarget = null;
		_keyboardPanelTarget = 0;
		_keyboardPanelTargetPid = 0;
		lock (_uiUpdateSync)
		{
			ResetDeepNavigation(clearRoots: true);
			_gestureVersion++;
			_highlightUpdateScheduled = false;
			_pendingSectorIndex = -1;
			_pendingSubSectorIndex = -1;
			_pendingEscape = false;
			_pendingShowSubTier = false;
			_pendingGestureVersion = _gestureVersion;
			_selectedSectorIndex = -1;
			_selectedSubSectorIndex = -1;
			_lastEscapedState = false;
			_lastShowSubTier = false;
			_submenuLock.Reset();
			_suppressPrimaryOnRelease = false;
			_volumeAdjustActive = false;
			_volumeGestureTookOver = false;
			_volumeBaseline = -1f;
			_volumeBaselineDist = 0.0;
			_volumeLastPercent = -1f;
			_volumeLastOsdTick = 0L;
			_volumeLockedSector = -1;
			_volumeFlickPrevDist = -1.0;
			_volumeFlickCancelled = false;
			_volumeMaxedOutDist = -1.0;
			_volumePreviewScheduled = false;
			_pendingVolumePercent = -1;
			_pendingVolumePreviewVersion = 0L;
			return _gestureVersion;
		}
	}

	internal void OnHostPaused()
	{
		CancelMouseReleaseDebounce();
		CancelLongPressTimer();
		CancelGestureTracking();
	}

	internal void InvalidatePendingExecutionSession()
	{
		var pending = Interlocked.Exchange(ref _pendingExecutionSession, null);
		pending?.Cancel();
	}

	private void StartInteractionSession(WheelProfile profile)
	{
		lock (_uiUpdateSync)
		{
			_interactionSession?.End("Superseded");
			_interactionSession = new PluginInteractionSession(InteractionSource.NormalGesture, profile.ProcessName);
		}
	}
	private void CancelGestureTracking(string reason = "Interrupted")
	{
		RequestPortalStop();
		CancelLongPressTimer();
		// Keep the intercepted Down's release ownership after visibility/session
		// state is cleared. Raw input drains it even while the host is paused.
		if (_mouseTriggerDown && _activeTrigger?.TriggerType == "Mouse")
			_pinState.OwnMouseUp(_activePhysicalMouseButton ?? _activeTrigger.MouseButton ?? ConfigManager.CurrentConfig.TriggerButton ?? "RightButton");
		_mouseTriggerDown = false;
		_activePhysicalMouseButton = null;
		EndPinnedTracking();
		_keyboardMatchingTarget = null;
		_keyboardPanelTarget = 0;
		_keyboardPanelTargetPid = 0;
		_kbTriggerWaiting = false;
		_isWaitingForThreshold = false;
		_isGestureActive = false;
		_activeActivation = null;
		_activeTrigger = null;
		if (_currentWheelFocusSession != null)
		{
			_currentWheelFocusSession.Cancel();
			_currentWheelFocusSession = null;
		}
		InvalidatePendingExecutionSession();
		lock (_uiUpdateSync)
		{
			_submenuLock.Reset();
			_suppressPrimaryOnRelease = false;
			_interactionSession?.Cancel(reason);
			_interactionSession?.End(reason);
			_interactionSession = null;
			ResetDeepNavigation(clearRoots: true);
			_gestureVersion++;
			_highlightUpdateScheduled = false;
			_pendingGestureVersion = _gestureVersion;
		}
		HideRadialUI();
	}

	private (int Sector, int SubSector, WheelProfile? Profile, RadialWindow? Window, bool IsEscaped, long PresentationVersion, PluginInteractionSession? Interaction, bool IsSubmenuLocked, WheelLayer? Layer, DeepRelease Deep, ModifierKeys TriggerModifiers) EndActiveGesture(Point? releasePoint = null)
	{
		lock (_uiUpdateSync)
		{
			var deep = CaptureDeepRelease(releasePoint ?? _lastMovePoint);
			EndPinnedTracking();
			long presentationVersion = _gestureVersion;
			bool isSubmenuLocked = _submenuLock.IsLocked || _suppressPrimaryOnRelease;
			_submenuLock.Reset();
			_suppressPrimaryOnRelease = false;
			WheelProfile? endingProfile = _portalDepth > 1 ? _activeProfile : _activeActivation?.Profile ?? _activeProfile;
			ModifierKeys triggerModifiers = _activeActivation?.Signature.Modifiers ?? (_activeTrigger != null ? ProfileTriggerRouter.GetModifiers(_activeTrigger) : ModifierKeys.None);
			var result = (_selectedSectorIndex, _selectedSubSectorIndex, endingProfile, _radialWindow, _lastEscapedState, presentationVersion, _interactionSession, isSubmenuLocked, CaptureReleaseLayer(endingProfile), deep, triggerModifiers);
			RequestPortalStop();
			_activeActivation = null;
			_activeTrigger = null;
			_interactionSession = null;
			_isGestureActive = false;
			_isWaitingForThreshold = false;
			ResetDeepNavigation(clearRoots: true);
			_gestureVersion++;
			_highlightUpdateScheduled = false;
			_pendingGestureVersion = _gestureVersion;
			return result;
		}
	}

	internal static WheelLayer? CaptureReleaseLayer(WheelProfile? profile)
	{
		return profile?.Layers != null && profile.ActiveLayerIndex >= 0 && profile.ActiveLayerIndex < profile.Layers.Count
			? profile.Layers[profile.ActiveLayerIndex] : null;
	}

	internal static bool TryResolveReleasedAction(WheelProfile? profile, WheelLayer? layer,
		int sector, int subSector, bool isEscaped, bool isSubmenuLocked, out ActionItem? action)
	{
		action = null;
		// Resolve by reference: layer reordering is safe; deletion cancels queued execution.
		int layerIndex = layer == null ? -1 : profile?.Layers?.IndexOf(layer) ?? -1;
		if (profile == null || layerIndex < 0) return false;
		if (!isEscaped)
		{
			if (sector >= 0 && !(isSubmenuLocked && subSector < 0))
				action = profile.GetEffectiveAction(sector, subSector, layerIndex: layerIndex);
			else if (sector == -1)
				action = profile.GetEffectiveCenterAction(layerIndex: layerIndex);
		}
		return true;
	}

	private bool IsCurrentGesture(long version)
	{
		lock (_uiUpdateSync)
		{
			return version == _gestureVersion;
		}
	}

	private long GetCurrentGestureVersion()
	{
		lock (_uiUpdateSync)
		{
			return _gestureVersion;
		}
	}

	/// <summary>
	/// 是否有一次<b>真实手势</b>正在进行。只读查询，供粘滞轮盘会话做「同屏一轮盘」互斥
	/// （<see cref="WinPieGestures.Plugins.StickyWheelSession.Show"/> 拒绝在手势进行中插盘）。
	/// 与类内其它读取点同样不加锁：这个值只用于拒绝一个刚开始的呼出，读到旧值的后果是多放行
	/// 或少放行一次 <c>ShowWheel</c>，没有一致性要求；加 <c>_uiUpdateSync</c> 反而把锁暴露给插件调用线程。
	/// </summary>
	internal bool IsGestureActive => _isGestureActive;

	#region 诊断与测试切缝 (Diagnostics & Test Seams)
	internal void TestSetGestureActive(bool active, long version = 0)
	{
		lock (_uiUpdateSync)
		{
			_isGestureActive = active;
			_gestureVersion = version;
			_pendingGestureVersion = version;
			_selectedSectorIndex = -1;
			_selectedSubSectorIndex = -1;
			_lastEscapedState = false;
			_lastShowSubTier = false;
			_submenuLock.Reset();
			_suppressPrimaryOnRelease = false;
			_highlightUpdateScheduled = false;
		}
	}

	internal void TestQueueHighlightUpdate(int sectorIndex, int subSectorIndex, bool isEscaped, bool showSubTier, long gestureVersion)
	{
		QueueHighlightUpdate(sectorIndex, subSectorIndex, isEscaped, showSubTier, gestureVersion);
	}

	internal void TestEndActiveGesture()
	{
		var ending = EndActiveGesture();
		ending.Interaction?.End("Closed");
	}

	internal void TestProcessMove(Point currentPoint)
	{
		ProcessMove(currentPoint);
	}

	internal (int Sector, int SubSector, bool Escaped, bool ShowSubTier) TestGetHoverState()
	{
		lock (_uiUpdateSync)
		{
			return (_selectedSectorIndex, _selectedSubSectorIndex, _lastEscapedState, _lastShowSubTier);
		}
	}

	internal void TestSetStartPoint(Point p)
	{
		_startPoint = p;
	}

	internal SubmenuLockTracker TestSubmenuLock => _submenuLock;

	internal void TestPrepareSubmenuGeometry() => _submenuLock.PrepareGeometry(ConfigManager.CurrentConfig, _activeProfile!);
	internal void TestBeginGestureTracking() => BeginGestureTracking();

	internal Action<ActionItem>? TestActionEnqueued { get; set; }
	internal Action<ActionItem, ActionExecutionContext?>? TestActionEnqueuedWithContext { get; set; }

	internal WheelFocusSession? TestCurrentWheelFocusSession
	{
		get => _currentWheelFocusSession;
		set => _currentWheelFocusSession = value;
	}

	internal WheelFocusSession? TestPendingExecutionSession
	{
		get => _pendingExecutionSession;
		set => _pendingExecutionSession = value;
	}

	internal WheelProfile? TestActiveProfile
	{
		get => _activeProfile;
		set => _activeProfile = value;
	}

	internal bool TestCheckIsIsolated(out string processName, TriggerConfig? activeTrigger = null, TargetWindowInfo? target = null)
	{
		return CheckIsIsolated(out processName, activeTrigger, target);
	}

	internal bool TestCompleteMouseTriggerRelease(Point releasePosition, string triggerButton)
	{
		return CompleteMouseTriggerRelease(releasePosition, triggerButton);
	}

	internal void TestHookOnTriggerButtonDown(MouseEventArgs e)
	{
		Hook_OnTriggerButtonDown(null, e);
	}

	internal void TestHookOnRawMouseButton(RawMouseEventArgs e)
	{
		Hook_OnRawMouseButton(null, e);
	}

	internal void TestCancelGestureTracking(string reason = "Interrupted")
	{
		CancelGestureTracking(reason);
	}

    // 验证器通过同一语义会话接缝观察状态，不引入任何音效或动作实现。
    internal PluginInteractionSession TestBeginInteractionSession(Func<InteractionEvent, int> publish)
    {
        lock (_uiUpdateSync)
        {
            _interactionSession?.End("Superseded");
            return _interactionSession = new(InteractionSource.NormalGesture, "Test", publish);
        }
    }

	internal bool TestShowRadialUI(Point center, WheelProfile profile, long gestureVersion, WheelFocusSession? focusSession = null)
	{
		return ShowRadialUI(center, profile, gestureVersion, focusSession);
	}

	internal void TestTriggerKeyboardLongPress()
	{
		_kbTriggerWaiting = true;
		_isWaitingForThreshold = true;
		_isGestureActive = false;
		int gen;
		lock (_longPressLock)
		{
			gen = _longPressGeneration;
		}
		LongPressTimerCallback(gen);
	}
	#endregion

	private void EnqueueGestureAction(ActionItem targetAction, ActionExecutionContext? context, Point? triggerPoint, ModifierKeys triggerModifiers = ModifierKeys.None)
	{
		if (targetAction.IsWheelPortal) return;
		// A queued panel must never rebind to whichever application happens to be foreground later.
		if (targetAction.Type == "ActionPanel" && (context == null || context.TargetHwnd == 0 || context.TargetProcessId == 0)) return;
		if (TestActionEnqueuedWithContext != null)
		{
			TestActionEnqueuedWithContext(targetAction, context);
			return;
		}
		if (TestActionEnqueued != null)
		{
			TestActionEnqueued(targetAction);
			return;
		}
		if (targetAction.LaunchOnCursorMonitor && LaunchMonitorPlacement.IsSupportedAction(targetAction))
			ActionExecutor.EnqueueActionAtPoint(targetAction, triggerPoint, context, triggerModifiers);
		else
			ActionExecutor.EnqueueAction(targetAction, context, triggerModifiers);
	}

	private void QueueHighlightUpdate(int sectorIndex, int subSectorIndex, bool isEscaped, bool showSubTier, long gestureVersion)
	{
		bool shouldSchedule;
		lock (_uiUpdateSync)
		{
			if (!_isGestureActive || gestureVersion != _gestureVersion)
			{
				return;
			}
			if (sectorIndex == _selectedSectorIndex &&
				subSectorIndex == _selectedSubSectorIndex &&
				isEscaped == _lastEscapedState &&
				showSubTier == _lastShowSubTier)
			{
				return;
			}


			_selectedSectorIndex = sectorIndex;
			_selectedSubSectorIndex = subSectorIndex;
			_lastEscapedState = isEscaped;
			_lastShowSubTier = showSubTier;
			_pendingSectorIndex = sectorIndex;
			_pendingSubSectorIndex = subSectorIndex;
			_pendingEscape = isEscaped;
			_pendingShowSubTier = showSubTier;
			_pendingGestureVersion = gestureVersion;
			shouldSchedule = !_highlightUpdateScheduled;
			_highlightUpdateScheduled = true;

			_interactionSession?.Update(sectorIndex, subSectorIndex, showSubTier, isEscaped, preservePrimaryTarget: _pinState.Enabled);


		}

		if (!shouldSchedule)
		{
			return;
		}

		try
		{
			Application.Current?.Dispatcher?.BeginInvoke((Action)ApplyPendingHighlight, DispatcherPriority.Render);
		}
		catch
		{
			lock (_uiUpdateSync)
			{
				if (_pendingGestureVersion == gestureVersion)
				{
					_highlightUpdateScheduled = false;
				}
			}
		}
	}

	private void ApplyPendingHighlight()
	{
		int targetSector;
		int targetSubSector;
		bool targetEscape;
		bool targetShowSubTier;
		long targetGestureVersion;
		RadialWindow? radialWindow;

		lock (_uiUpdateSync)
		{
			if (!_highlightUpdateScheduled)
			{
				return;
			}
			targetSector = _pendingSectorIndex;
			targetSubSector = _pendingSubSectorIndex;
			targetEscape = _pendingEscape;
			targetShowSubTier = _pendingShowSubTier;
			targetGestureVersion = _pendingGestureVersion;
			if (!_isGestureActive || targetGestureVersion != _gestureVersion)
			{
				_highlightUpdateScheduled = false;
				return;
			}
			radialWindow = _radialWindow;
			// Keep the pending state until the activation callback creates the
			// window. That callback calls this method again after Show().
			if (radialWindow == null)
			{
				return;
			}
			_highlightUpdateScheduled = false;
		}

		if (!IsCurrentGesture(targetGestureVersion) || !ReferenceEquals(_radialWindow, radialWindow))
		{
			return;
		}
		if (_switchingFixedLayer || _deepPage != null || _fixedSession is { ControlsOuter: true, ShowingExtendedPrimary: false }) return;
		radialWindow.SetOuterEscapeState(targetEscape);
		radialWindow.HighlightSector(targetSector, targetSubSector, targetShowSubTier,
			preserveSubTier: _pinState.Presented && targetSector < 0);
		if (_fixedSession != null) PublishSecondaryVisuals(radialWindow);
        else if (!_pinState.Enabled && targetShowSubTier && !targetEscape && targetSubSector >= 0)
			TryEnterSecondLevelBranch(radialWindow, targetSector, targetSubSector, _lastMovePoint, targetGestureVersion);
	}

	// 判断指定扇区是否为系统音量加/减动作（用于外甩豁免：音量扇区在任意拖距都可调音）
	private bool IsVolumeSector(int sectorIndex)
	{
		if (_activeProfile == null || sectorIndex < 0)
		{
			return false;
		}
		ActionItem? action = InputRoot(sectorIndex);
		if (action == null)
		{
			return false;
		}
		// 若该动作配置了二级级联子动作，首要用途为展开二级轮盘，绝不被误判为音量调音扇区
		if (action.InlineSubActions != null && action.InlineSubActions.Count > 0)
		{
			return false;
		}
		bool isSystem = string.Equals(action.Type, "System", StringComparison.OrdinalIgnoreCase);
		return isSystem && (string.Equals(action.Parameter, "volumeup", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(action.Parameter, "volumedown", StringComparison.OrdinalIgnoreCase));
	}
	// 音量"拖距调音"：当前扇区为音量加/减且拖距越过子轮盘触发距离时接管为距离映射调音。
	// 以进入时的系统音量为基准，拖出距离增量映射音量（加音量向外=升，减音量向外=降），
	// 实时写系统音量；外甩取消或缩回触发距离内恢复基准音量。
	// 返回 true 表示本帧已接管音量调节（调用方应屏蔽二级子轮盘）。
	private bool ProcessVolumeAdjust(double dist, int sectorIndex, bool isEscaped, double subWheelTriggerDistance)
	{
		// Sector lock: once adjusting, keep the sector that started the adjust so angle drift
		// into a neighbouring non-volume sector cannot cancel a long drag. The cancel rule
		// below (escape or return inside the hysteresis radius) is the only way out.
		int refSector = (_volumeAdjustActive && _volumeLockedSector >= 0) ? _volumeLockedSector : sectorIndex;
		if (refSector < 0)
		{
			if (_volumeAdjustActive)
			{
				_volumeAdjustActive = false;
				_volumeLockedSector = -1;
				_volumeFlickPrevDist = -1.0;
				QueueVolumePreview(-1, GetCurrentGestureVersion());
			}
		return false;
		}
		ActionItem? action = (_activeProfile != null && refSector >= 0)
			? InputRoot(refSector)
			: null;
		// 若该动作配置了二级级联子动作，首要用途为展开二级轮盘，绝不接管为音量拖拽调音
		if (action != null && action.InlineSubActions != null && action.InlineSubActions.Count > 0)
		{
			if (_volumeAdjustActive)
			{
				_volumeAdjustActive = false;
				_volumeLockedSector = -1;
				_volumeFlickPrevDist = -1.0;
				QueueVolumePreview(-1, GetCurrentGestureVersion());
			}
			return false;
		}
		bool isSystem = action != null && string.Equals(action.Type, "System", StringComparison.OrdinalIgnoreCase);
		bool isUp = isSystem && string.Equals(action.Parameter, "volumeup", StringComparison.OrdinalIgnoreCase);
		bool isDown = isSystem && string.Equals(action.Parameter, "volumedown", StringComparison.OrdinalIgnoreCase);
		if (!isUp && !isDown)
		{
			if (_volumeAdjustActive)
			{
				_volumeAdjustActive = false;
				_volumeFlickPrevDist = -1.0;
				QueueVolumePreview(-1, GetCurrentGestureVersion());
			}
			return false;
		}
		int direction = isUp ? 1 : -1;
		// 距离判定阈值来自设置界面（外观 → 音量拖距调音），带默认值兜底以防配置损坏：
		// cancelRatio = 缩回取消迟滞系数；flickFar = 甩出取消距离下限；flickJump = 单帧跳变阈值。
		double cancelRatio = (ConfigManager.CurrentConfig.VolumeCancelHysteresisRatio > 0.0
			&& ConfigManager.CurrentConfig.VolumeCancelHysteresisRatio < 1.0)
			? ConfigManager.CurrentConfig.VolumeCancelHysteresisRatio
			: 0.6;
		double flickFar = (ConfigManager.CurrentConfig.VolumeFlickFarDistance > 0.0)
			? ConfigManager.CurrentConfig.VolumeFlickFarDistance
			: 360.0;
		double flickJump = (ConfigManager.CurrentConfig.VolumeFlickCancelDistance > 0.0)
			? ConfigManager.CurrentConfig.VolumeFlickCancelDistance
			: 120.0;
		// Cancel rule: outer-swipe escape, or return inside the trigger radius. Once adjusting,
		// a tighter 60% hysteresis radius applies so small returns or edge jitter never snap volume back.
		bool insideCancelRadius = _volumeAdjustActive
			? dist < subWheelTriggerDistance * cancelRatio
			: dist < subWheelTriggerDistance;
		// Intentional flick-out: while adjusting, a single-frame distance jump beyond
		// the configured jump threshold while already past the configured far distance
		// counts as flicking away to cancel. Steady drags never trip it, preserving the
		// check8 immunity to angle drift that used to kill long drags.
		bool volumeFlickOut = false;
		if (_volumeAdjustActive && _volumeFlickPrevDist >= 0.0)
		{
			volumeFlickOut = dist > flickFar
			    && dist - _volumeFlickPrevDist > flickJump;
			_volumeFlickPrevDist = dist;
		}
		// A flick-out / over-travel cancel latched this gesture. Re-arm it only once
		// the pointer clearly returns (back inside 2x the trigger radius): the user can
		// then keep adjusting on the way back out. While the pointer stays far out the
		// latch holds, so the volume cannot snap back and re-drag around the cancel point.
		if (!_volumeAdjustActive && _volumeFlickCancelled && dist < subWheelTriggerDistance * 2.0)
		{
			_volumeFlickCancelled = false;
			_volumeMaxedOutDist = -1.0;
		}
		if (isEscaped || insideCancelRadius || volumeFlickOut)
		{
			// 外甩取消或缩回触发距离内：恢复基准音量并退出调音模式（本手势仍视为已接管，松手不再执行单步动作）
			if (_volumeAdjustActive)
			{
				_volumeAdjustActive = false;
				_volumeGestureTookOver = true;
				if (volumeFlickOut)
				{
					_volumeFlickCancelled = true;
				}
				_volumeFlickPrevDist = -1.0;
				_volumeLockedSector = -1;
				_volumeMaxedOutDist = -1.0;
				if (_volumeBaseline >= 0f)
				{
					SystemVolume.SetVolume(_volumeBaseline);
				}
				QueueVolumePreview(-1, GetCurrentGestureVersion());
			}
			return false;
		}
		if (!_volumeAdjustActive && !_volumeFlickCancelled)
		{
			// 首次越过触发距离：记录基准音量与基准拖距，进入调音模式
			if (!SystemVolume.TryGetVolume(out _volumeBaseline))
			{
				return false;
			}
			// 基线拖距固定为触发距离：从越过触发距离那一刻起算拖距，首帧不额外吃掉拖距
			_volumeBaselineDist = dist; // first enter (dist~trigger) matches the old fixed baseline; a mid-return re-enter starts from travel=0
			_volumeGestureTookOver = true;
			_volumeAdjustActive = true;
			_volumeLastPercent = -1f;
			_volumeLastOsdTick = 0L;
			_volumeLockedSector = sectorIndex;
			_volumeFlickPrevDist = dist;
			_volumeMaxedOutDist = -1.0;
			// Wake the native volume flyout so the system OSD shows while this gesture adjusts
			SystemVolume.ShowOsd(_volumeBaseline, isUp);
		}
		// A cancelled or latched gesture must not fall through into the incremental map:
		// active is already false here, so bail out instead of dragging on stale baseline.
		if (!_volumeAdjustActive)
		{
			return false;
		}
		// 增量映射：满程 200px 拖距映射 ±100%（约 2px/1%），灵敏度为原 285px 的约 1.4 倍；
		// 按整数百分比写盘，避免高频 COM 调用
		double travel = Math.Max(0.0, dist - _volumeBaselineDist);
		double fullTravel = 200.0;
		double delta = Math.Clamp(travel / fullTravel, 0.0, 1.0);
		int baselinePercent = (int)Math.Round(_volumeBaseline * 100.0, MidpointRounding.AwayFromZero);
		int targetPercent = Math.Clamp(baselinePercent + (int)Math.Round(delta * 100.0, MidpointRounding.AwayFromZero) * direction, 0, 100);
		// Volume pinned at 0%/100% while still dragging outward: meter the over-travel
		// and cancel the whole gesture (restore baseline) once it passes the threshold.
		bool pinnedAtEdge = (targetPercent <= 0 && direction < 0) || (targetPercent >= 100 && direction > 0);
		if (pinnedAtEdge)
		{
			if (_volumeMaxedOutDist < 0.0)
			{
				_volumeMaxedOutDist = travel;
			}
			else if (travel - _volumeMaxedOutDist > 150.0)
			{
				_volumeAdjustActive = false;
				_volumeFlickCancelled = true;
				_volumeFlickPrevDist = -1.0;
				_volumeLockedSector = -1;
				_volumeMaxedOutDist = -1.0;
				if (_volumeBaseline >= 0f)
				{
					SystemVolume.SetVolume(_volumeBaseline);
				}
				QueueVolumePreview(-1, GetCurrentGestureVersion());
				return false;
			}
		}
		else
		{
			_volumeMaxedOutDist = -1.0;
		}
		if (targetPercent != _volumeLastPercent)
		{
			_volumeLastPercent = targetPercent;
			SystemVolume.SetVolume(targetPercent / 100f);
			// Throttled OSD refresh: at most one key inject per 180ms keeps the flyout from strobing
			long nowTick = Environment.TickCount64;
			if (nowTick - _volumeLastOsdTick >= 180L)
			{
				_volumeLastOsdTick = nowTick;
				SystemVolume.ShowOsd(targetPercent / 100f, isUp);
			}
			QueueVolumePreview(targetPercent, GetCurrentGestureVersion());
		}
		return true;
	}

	// 音量预览节流：与高亮更新同锁、同 Render 优先级，覆盖式单挂起（模式见 QueueHighlightUpdate）
	private void QueueVolumePreview(int percent, long gestureVersion)
	{
		bool shouldSchedule;
		lock (_uiUpdateSync)
		{
			if (!_isGestureActive || gestureVersion != _gestureVersion)
			{
				return;
			}
			if (percent == _pendingVolumePercent)
			{
				return;
			}
			_pendingVolumePercent = percent;
			_pendingVolumePreviewVersion = gestureVersion;
			shouldSchedule = !_volumePreviewScheduled;
			_volumePreviewScheduled = true;
		}

		if (!shouldSchedule)
		{
			return;
		}

		try
		{
			Application.Current.Dispatcher.BeginInvoke((Action)ApplyVolumePreview, DispatcherPriority.Render);
		}
		catch
		{
			lock (_uiUpdateSync)
			{
				if (_pendingVolumePreviewVersion == gestureVersion)
				{
					_volumePreviewScheduled = false;
				}
			}
		}
	}

	private void ApplyVolumePreview()
	{
		int percent;
		long previewVersion;
		RadialWindow? radialWindow;
		lock (_uiUpdateSync)
		{
			if (!_volumePreviewScheduled)
			{
				return;
			}
			percent = _pendingVolumePercent;
			previewVersion = _pendingVolumePreviewVersion;
			if (!_isGestureActive || previewVersion != _gestureVersion)
			{
				_volumePreviewScheduled = false;
				return;
			}
			radialWindow = _radialWindow;
			if (radialWindow == null)
			{
				return;
			}
			_volumePreviewScheduled = false;
		}

		if (!IsCurrentGesture(previewVersion) || !ReferenceEquals(_radialWindow, radialWindow))
		{
			return;
		}
		radialWindow.SetVolumePreview(percent, percent >= 0);
	}

	public static TriggerConfig? GetOverrideTriggerForProcess(string cleanProcess)
	{
		return TriggerSceneRules.GetOverrideTrigger(ConfigManager.CurrentConfig, cleanProcess);
	}

	public static TriggerConfig GetEffectiveTriggerForProcess(string cleanProcess)
	{
		var overrideTrigger = GetOverrideTriggerForProcess(cleanProcess);
		if (overrideTrigger != null)
		{
			return overrideTrigger;
		}
		return ConfigManager.CurrentConfig?.Trigger ?? new TriggerConfig();
	}

	private bool CheckIsIsolated(out string processName, TriggerConfig? activeTrigger = null, TargetWindowInfo? target = null)
	{
		nint targetHwnd;
		string rootProcessName;
		if (target != null && target.Hwnd != IntPtr.Zero)
		{
			processName = target.MatchingProcessName;
			rootProcessName = target.ProcessName;
			targetHwnd = target.Hwnd;
		}
		else
		{
			rootProcessName = ActiveWindowHelper.GetActiveWindowInfo(out targetHwnd);
			processName = ConfigManager.CurrentConfig.EnableComponentIdentification
				? WindowIdentification.ResolveForeground(targetHwnd).ProcessName : rootProcessName;
		}
		AppConfig config = ConfigManager.CurrentConfig;
		string cleanProcess = (processName ?? string.Empty).Trim().ToLowerInvariant();
		TriggerSceneOutcome? processOutcome = TriggerSceneRules.EvaluateProcess(config, cleanProcess, activeTrigger,
			out TriggerConfig? modifierTrigger, out bool isWhitelisted);
		bool isModifierSuppressed = TriggerSceneRules.IsModifierSuppressed(config, modifierTrigger, KeyboardHook.GetCurrentModifiers());
		bool isFullScreenSuppressed = TriggerSceneRules.ShouldCheckFullScreen(config, isWhitelisted) &&
			FullScreenHelper.IsActiveWindowFullScreen(targetHwnd, rootProcessName);
		return processOutcome != null || isModifierSuppressed || isFullScreenSuppressed;
	}

	private bool IsModifierKey(uint vkCode)
	{
		if (vkCode != 17 && vkCode != 162 && vkCode != 163 && vkCode != 18 && vkCode != 164 && vkCode != 165 && vkCode != 16 && vkCode != 160 && vkCode != 161 && vkCode != 91)
		{
			return vkCode == 92;
		}
		return true;
	}

	private void Hook_OnTriggerButtonDown(object? sender, MouseEventArgs e)
	{
		if (ProfileTriggerRouter.IsRecording) return;
		TargetWindowInfo target = e.TargetWindow ?? WheelFocusSwitcher.ResolveTarget(e.Position);
		string targetProc = target.MatchingProcessName;
		ProfileTriggerActivation? activation = e.TriggerActivation;
		if (activation == null)
		{
			// Compatibility path for direct/test callers. Normal hook traffic always
			// carries the already-resolved activation from the routing snapshot.
			activation = ProfileTriggerRouter.CreateLegacyActivation(
				targetProc,
				GetEffectiveTriggerForProcess(targetProc));
		}
		TriggerConfig triggerConfig = activation.Trigger;
		if (triggerConfig.TriggerType != "Mouse")
		{
			_currentWheelFocusSession = null;
			return;
		}
		if (CheckIsIsolated(out string _, triggerConfig, target) || IsPointOnTaskbar(e.Position)) return;
		if (TryCancelPendingMouseReleaseAsBounce(activation, target))
		{
			e.TriggerActivation = _activeActivation;
			_mouseTriggerDown = true;
			if (_isWaitingForThreshold && ConfigManager.CurrentConfig.LongPressTrigger)
			{
				StartLongPressTimer();
			}
			e.Handled = true;
			return;
		}
		if (_isGestureActive || _isWaitingForThreshold || _kbTriggerWaiting) return;

		ModifierKeys currentModifiers = KeyboardHook.GetCurrentModifiers();
		bool hasCtrl = (!triggerConfig.RequireCtrl || (((int)currentModifiers & 2) != 0));
		bool hasShift = (!triggerConfig.RequireShift || (((int)currentModifiers & 4) != 0));
		bool hasAlt = (!triggerConfig.RequireAlt || (((int)currentModifiers & 1) != 0));
		bool hasWin = (!triggerConfig.RequireWin || (((int)currentModifiers & 8) != 0));

		if (!hasCtrl || !hasShift || !hasAlt || !hasWin)
		{
			// 修饰键不足：拒绝接管，保持原生点击穿透，清理旧会话，不注入按键
			_currentWheelFocusSession = null;
			e.Handled = false;
			return;
		}



		// 仅在鼠标触发被正式接管后建立有效会话，并使旧待执行会话失效
		InvalidatePendingExecutionSession();
		var focusSession = new WheelFocusSession(target, e.Position);
		_currentWheelFocusSession = focusSession;

		string triggerBtn = triggerConfig.MouseButton ?? ConfigManager.CurrentConfig.TriggerButton ?? "RightButton";
		_activePhysicalMouseButton = e.PhysicalMouseButton ?? triggerBtn;
		_startPoint = e.Position;
		_lastMovePoint = _startPoint;
		var (scaleX, scaleY) = RadialWindow.GetMonitorDpiScale(_startPoint);
		_currentDpiScaleX = scaleX;
		_currentDpiScaleY = scaleY;
		BeginGestureTracking();
		_activeActivation = activation;
		_activeTrigger = triggerConfig;
		_activeProfile = activation.Profile;
		_isWaitingForThreshold = true;
		_isGestureActive = false;
		_mouseTriggerDown = true;
		// 可选：长按不动超过阈值即呼出轮盘（与拖动呼出共存）
		// 核心保障：当触发键为鼠标左键时，自动保证长按呼出定时器启动，使得长按稳定唤醒轮盘，单机保持原生点击
		bool isLeftButtonTrigger = string.Equals(triggerBtn, "LeftButton", StringComparison.OrdinalIgnoreCase);
		if (ConfigManager.CurrentConfig.LongPressTrigger || isLeftButtonTrigger)
		{
			StartLongPressTimer();
		}
		e.Handled = true;
	}

	// ==================== 鼠标手势 ====================

	/// <summary>
	/// 任意鼠标按键原始事件：手势触发键由此接管（与"轮盘触发键"可以不同）。
	/// 按下 → 开始画轨迹；抬起 → 识别执行（轻点透传原生点击）。
	/// </summary>
	private void Hook_OnRawMouseButton(object? sender, RawMouseEventArgs e)
	{
		if (e.IsButtonDown && e.MouseButton == "RightButton" && !_mouseReleasePending && QueuePortalBack(PortalBackInput.RightButton))
		{
			_pinState.OwnMouseUp(e.MouseButton);
			e.Handled = true;
			return;
		}
		if (HandlePinnedMouse(e)) return;
		if (e.IsButtonDown && (ProfileTriggerRouter.IsRecording || _isGestureActive || _isWaitingForThreshold)) return;
		bool gesturesEnabled = ConfigManager.CurrentConfig.GestureEnabled && !IsLongPressOnlyTriggerEnabled;
		// 已接管的手势仍需接收抬起以收尾，但禁用期间不得开始新手势或执行映射动作。
		if (!gesturesEnabled && !_gestureMode)
		{
			return;
		}
		string gestureButton = ConfigManager.CurrentConfig.GestureTriggerButton ?? "MiddleButton";
		TargetWindowInfo? matchingTarget = e.TargetWindow;
		if (ConfigManager.CurrentConfig.EnableComponentIdentification && matchingTarget == null)
			matchingTarget = WheelFocusSwitcher.ResolveTarget(e.Position);
		string targetProc = matchingTarget?.MatchingProcessName ?? ActiveWindowHelper.GetMatchingActiveWindowProcessName();
		// 冲突守卫：若手势按键与目标窗口的任一有效轮盘触发键重叠，
		// 优先保证轮盘入口，手势让位，杜绝同一物理按键被双重拦截。
		var rawMods = KeyboardHook.GetCurrentModifiers();
		if (ProfileTriggerRouter.HasMouseTrigger(targetProc, gestureButton, rawMods) ||
			(MouseChordTracker.IsChordParticipant(gestureButton) &&
			 ProfileTriggerRouter.HasMouseTrigger(targetProc, TriggerConfig.LeftRightChordMouseButton, rawMods)))
		{
			return;
		}
		if (!string.Equals(e.MouseButton, gestureButton, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		if (e.IsButtonDown)
		{
			if (!gesturesEnabled)
			{
				return;
			}
			// SendInput 重放回来的按下：放行（不重新开始手势）
			if (_gestureReplayPending)
			{
				_gestureReplayPending = false;
				return;
			}
			if (CheckIsIsolated(out _, target: ConfigManager.CurrentConfig.EnableComponentIdentification ? matchingTarget : null) || IsPointOnTaskbar(e.Position))
			{
				_gestureMode = false;
				e.Handled = false;
				return;
			}
			BeginGesture(e.Position);
			e.Handled = true; // 拦截原生按下
			return;
		}
		if (!_gestureMode)
		{
			return;
		}
		bool hadPath = _gestureTracking;
		EndGesture(e.Position);
		string pattern = GetPreviewPattern();
		if (hadPath)
		{
			if (gesturesEnabled && pattern.Length > 0)
			{
				ActionItem? ga = FindGestureAction(pattern);
				if (ga != null)
				{
					ActionItem action = ga;
					Point triggerPoint = e.Position;
					((DispatcherObject)Application.Current).Dispatcher.BeginInvoke((Delegate)(Action)delegate
					{
						if (action.LaunchOnCursorMonitor && LaunchMonitorPlacement.IsSupportedAction(action))
							ActionExecutor.EnqueueActionAtPoint(action, triggerPoint);
						else
							ActionExecutor.Execute(action);
					}, (DispatcherPriority)5, Array.Empty<object>());
				}
			}
			// 已画但未映射/未成图样：吞掉不执行
		}
		else
		{
			// 轻点：SendInput 回放原生点击（回放事件放行，见 _gestureReplayPending）
			_gestureReplayPending = true;
			ThreadPool.QueueUserWorkItem(_ => _mouseHook.ReplayTriggerClick(gestureButton));
		}
		e.Handled = true; // 拦截原生抬起
	}

	/// <summary>方向码 → 图样字符（8 方向，方位码与图样选项一致：U/D/L/R/UL/UR/DL/DR，屏幕坐标 y 向下）。</summary>
	private static string GestureDirCode(int dir)
	{
		return dir switch
		{
			0 => "R",  // 右
			1 => "DR", // 右下
			2 => "D",  // 下
			3 => "DL", // 左下
			4 => "L",  // 左
			5 => "UL", // 左上
			6 => "U",  // 上
			_ => "UR"  // 右上
		};
	}

	private static int GestureQuantizeDir(double dx, double dy)
	{
		double deg = Math.Atan2(dy, dx) * (180.0 / Math.PI);
		if (deg < 0.0)
		{
			deg += 360.0;
		}
		return (int)Math.Round(deg / 45.0) % 8;
	}

	private void AddGestureRun(int dir, double len, bool trimToMaxCount)
	{
		_gestureRuns.Add((dir, len));
		_gestureRunsVersion++;
		if (trimToMaxCount && _gestureRuns.Count > 12)
		{
			_gestureRuns.RemoveAt(0);
		}
	}

	private void InvalidateGesturePatternCaches()
	{
		_patternCacheRunsVersion = -1;
		_patternCachePendingDir = -2;
		_patternCachePendingIncluded = false;
		_patternCacheSegmentMin = double.NaN;
		_cachedPattern = string.Empty;
		_cachedHintPattern = string.Empty;
		_cachedHintConfigurationRevision = -1L;
		_cachedHint = string.Empty;
	}

	private void BeginGesture(Point pressPoint)
	{
		_gestureMode = true;
		_gestureWaiting = true;
		_gestureTracking = false;
		_gesturePressPoint = pressPoint;
		_gestureLastSample = pressPoint;
		_gestureRuns.Clear();
		_gestureRunsVersion++;
		InvalidateGesturePatternCaches();
		_gesturePendingDir = -1;
		_gesturePendingLen = 0.0;
		var (tScaleX, tScaleY) = RadialWindow.GetMonitorDpiScale(pressPoint);
		_trailScaleX = tScaleX;
		_trailScaleY = tScaleY;
		_trailLastX = pressPoint.X;
		_trailLastY = pressPoint.Y;
		// 按下即清空并隐藏浮层：杜绝上一次手势轨迹在触发瞬间闪现
		DispatchUi(delegate
		{
			if (_trail != null)
			{
				_trail.ClearTrail();
				_trail.Hide();
			}
		});
		// 轨迹在越过阈值后才显示（见 ShowGestureTrail）
	}

	private void ShowGestureTrail()
	{
		Point p0 = _gesturePressPoint;
		double sx = _trailScaleX, sy = _trailScaleY;
		DispatchUi(delegate
		{
			if (_trail == null)
			{
				_trail = new GestureTrailOverlay();
			}
			// 顺序关键：先清空 → 画新起点 → 最后才 Show。
			// Show 会同步触发一次 WM_PAINT（嵌套消息泵），若此时画布还是旧内容就会闪现一次，故必须先清先画后显示。
			_trail.ClearTrail();
			_trail.PositionAt(p0.X, p0.Y, sx, sy);
			_trail.BeginAt(p0.X, p0.Y, sx, sy);
			_trail.Show();
		});
	}

	/// <summary>
	/// 移动采样（延迟分段缓冲）：每步把位移并入当前方向行程；
	/// 方向切换时把上一行程存入缓冲列表。短段/曲线抖动的过滤在构建图样时统一做，
	/// 因此"画的线可以弯曲"，微拐弯不会产生方向段。
	/// </summary>
	private void FeedGesturePoint(Point current)
	{
		double dx = current.X - _gestureLastSample.X;
		double dy = current.Y - _gestureLastSample.Y;
		double dist = Math.Sqrt(dx * dx + dy * dy);
		if (dist < 2.0)
		{
			return; // 微抖动忽略
		}
		int dir = GestureQuantizeDir(dx, dy);
		if (dir == _gesturePendingDir)
		{
			_gesturePendingLen += dist;
		}
		else
		{
			if (_gesturePendingLen > 0.0)
			{
				AddGestureRun(_gesturePendingDir, _gesturePendingLen, trimToMaxCount: true);
			}
			_gesturePendingDir = dir;
			_gesturePendingLen = dist;
		}
		_gestureLastSample = current;
		// 轨迹：距离够才加一次，避免污染 Hook 消息调度的消息队列；同时更新"松手将执行"提示
		if (Math.Abs(current.X - _trailLastX) + Math.Abs(current.Y - _trailLastY) >= 4.0)
		{
			_trailLastX = current.X;
			_trailLastY = current.Y;
			double tx = current.X, ty = current.Y;
			string hint = BuildGestureHint(GetPreviewPattern());
			string placement = ConfigManager.CurrentConfig.GestureHintPlacement ?? "Auto";
			if (placement == "Auto")
			{
				int curDir = GestureQuantizeDir(current.X - _gesturePressPoint.X, current.Y - _gesturePressPoint.Y);
				placement = GestureDirCode((curDir + 4) % 8); // 提示放在运动反方向，避免被手遮挡
			}
			string hintPlacement = placement;
			DispatchUi(delegate
			{
				_trail?.AddPoint(tx, ty, _trailScaleX, _trailScaleY);
				_trail?.UpdateHint(hint, tx, ty, _trailScaleX, _trailScaleY, hintPlacement);
			});
		}
	}

	/// <summary>
	/// 构建最终图样：过滤掉长度低于灵敏度的短段（屏蔽过短的线段/曲线抖动），
	/// 相邻同向合并，最多 3 段；只有完整匹配映射才触发。
	/// </summary>
	private string GetPreviewPattern()
	{
		double segMin = ConfigManager.CurrentConfig.GestureSegmentSensitivity > 6.0 ? ConfigManager.CurrentConfig.GestureSegmentSensitivity : 12.0;
		bool pendingIncluded = _gesturePendingDir >= 0 && _gesturePendingLen >= segMin;
		if (_patternCacheRunsVersion == _gestureRunsVersion
			&& _patternCachePendingDir == _gesturePendingDir
			&& _patternCachePendingIncluded == pendingIncluded
			&& _patternCacheSegmentMin.Equals(segMin))
		{
			return _cachedPattern;
		}
		List<(int dir, double len)> runs = new List<(int, double)>(_gestureRuns);
		if (pendingIncluded)
		{
			runs.Add((_gesturePendingDir, _gesturePendingLen));
		}
		List<int> dirs = new List<int>();
		foreach (var (dir, len) in runs)
		{
			if (len < segMin)
			{
				continue; // 短段屏蔽
			}
			if (dirs.Count > 0 && dirs[dirs.Count - 1] == dir)
			{
				continue; // 相邻同向合并
			}
			dirs.Add(dir);
			if (dirs.Count >= 3)
			{
				break;
			}
		}
		_cachedPattern = dirs.Count == 0 ? string.Empty : string.Join("-", dirs.Select(GestureDirCode));
		_patternCacheRunsVersion = _gestureRunsVersion;
		_patternCachePendingDir = _gesturePendingDir;
		_patternCachePendingIncluded = pendingIncluded;
		_patternCacheSegmentMin = segMin;
		return _cachedPattern;
	}

	/// <summary>图样 → 箭头文本（如 "D-R" → "↓→"）。</summary>
	private static string GesturePatternGlyph(string pattern)
	{
		return pattern
			.Replace("UL", "↖")
			.Replace("UR", "↗")
			.Replace("DL", "↙")
			.Replace("DR", "↘")
			.Replace("U", "↑")
			.Replace("D", "↓")
			.Replace("L", "←")
			.Replace("R", "→");
	}

	/// <summary>提示文本：图样箭头 + 映射动作名/参数；未映射只显示图样。</summary>
	private string BuildGestureHint(string pattern)
	{
		long configurationRevision = ConfigManager.ConfigurationRevision;
		if (string.Equals(pattern, _cachedHintPattern, StringComparison.Ordinal)
			&& _cachedHintConfigurationRevision == configurationRevision)
		{
			return _cachedHint;
		}
		string glyph = GesturePatternGlyph(pattern);
		ActionItem? a = FindGestureAction(pattern);
		string hint;
		if (a == null)
		{
			hint = glyph;
		}
		else
		{
			string label = (!string.IsNullOrEmpty(a.Name) && !ActionNameDefaults.IsAutoFilled(a.Name)) ? a.Name : (a.Parameter ?? "");
			if (string.IsNullOrEmpty(label))
			{
				label = a.Type ?? "";
			}
			hint = string.IsNullOrEmpty(label) ? glyph : $"{glyph}  {label}";
		}
		_cachedHintPattern = pattern;
		_cachedHintConfigurationRevision = configurationRevision;
		_cachedHint = hint;
		return _cachedHint;
	}

	private void EndGesture(Point current)
	{
		// 收尾：把最后一段并入缓冲（过滤与合并交给 GetPreviewPattern）
		{
			double dx = current.X - _gestureLastSample.X;
			double dy = current.Y - _gestureLastSample.Y;
			double dist = Math.Sqrt(dx * dx + dy * dy);
			if (dist >= 2.0)
			{
				int dir = GestureQuantizeDir(dx, dy);
				if (dir == _gesturePendingDir)
				{
					_gesturePendingLen += dist;
				}
				else
				{
					if (_gesturePendingLen > 0.0)
					{
						AddGestureRun(_gesturePendingDir, _gesturePendingLen, trimToMaxCount: false);
					}
					_gesturePendingDir = dir;
					_gesturePendingLen = dist;
				}
			}
			if (_gesturePendingLen > 0.0)
			{
				AddGestureRun(_gesturePendingDir, _gesturePendingLen, trimToMaxCount: false);
			}
		}
		_gesturePendingDir = -1;
		_gesturePendingLen = 0.0;
		_gestureMode = false;
		_gestureWaiting = false;
		_gestureTracking = false;
		_trailLastX = double.NaN;
		_trailLastY = double.NaN;
		DispatchUi(delegate
		{
			if (_trail != null)
			{
				_trail.ClearTrail();
				_trail.Hide();
			}
		});
	}

	private void DispatchUi(Action action)
	{
		try
		{
			((DispatcherObject)Application.Current).Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
		}
		catch
		{
		}
	}

	/// <summary>查找手势图样映射的动作。</summary>
	private ActionItem? FindGestureAction(string pattern)
	{
		if (ConfigManager.CurrentConfig.GestureMappings != null)
		{
			foreach (GestureMapping m in ConfigManager.CurrentConfig.GestureMappings)
			{
				if (string.Equals(m.Pattern, pattern, StringComparison.OrdinalIgnoreCase))
				{
					return m.Action;
				}
			}
		}
		return null;
	}

	/// <summary>鼠标/键盘长按；零阈值立即认领会话，窗口仍异步呈现。</summary>
	private void StartLongPressTimer()
	{
		CancelLongPressTimer();
		double delay = ConfigManager.CurrentConfig.EffectiveLongPressDelayMs;
		int generation;
		lock (_longPressLock)
		{
			generation = ++_longPressGeneration;
			if (delay > 0)
			{
				Action callback = () => LongPressTimerCallback(generation);
				_longPressTimer = LongPressTimerFactoryOverride?.Invoke(callback, TimeSpan.FromMilliseconds(delay))
					?? new System.Threading.Timer(_ => callback(), null, TimeSpan.FromMilliseconds(delay), System.Threading.Timeout.InfiniteTimeSpan);
				return;
			}
		}
		// Claim before the physical Up can arrive; do not turn a zero-delay tap
		// into a deferred native click just because the thread pool is busy.
		LongPressTimerCallback(generation);
	}

	private void CancelLongPressTimer()
	{
		lock (_longPressLock)
		{
			_longPressGeneration++;
			if (_longPressTimer != null)
			{
				_longPressTimer.Dispose();
				_longPressTimer = null;
			}
		}
	}

	/// <summary>长按达阈值：鼠标默认在按下处呼出，键盘及仅长按模式在当前光标处呼出。线程池回调 → 主线程 UI。</summary>
	private void LongPressTimerCallback(int generation)
	{
		long gestureVersion = Interlocked.Read(ref _gestureVersion);
		ProfileTriggerActivation? activation = _activeActivation;
		WheelFocusSession? focusSession;
		WheelProfile profile;
		bool layerAvailable;
		try
		{
			lock (_longPressLock)
			{
				if (generation != _longPressGeneration || _disposed || _mouseHook.IsPaused)
				{
					return;
				}
				_longPressTimer?.Dispose();
				_longPressTimer = null;
				bool isMouseWaiting = _mouseTriggerDown && _isWaitingForThreshold;
				bool isKbWaiting = _kbTriggerWaiting && _isWaitingForThreshold;
				if ((!isMouseWaiting && !isKbWaiting) || _isGestureActive || StickyWheelSession.IsActive) return;
				_longPressGeneration++;
				activation = _activeActivation;
				focusSession = isKbWaiting ? null : _currentWheelFocusSession;
				gestureVersion = Interlocked.Read(ref _gestureVersion);
				profile = activation?.Profile ?? ConfigManager.GetProfileForProcess(
					focusSession?.TargetInfo.MatchingProcessName ?? _keyboardMatchingTarget?.MatchingProcessName ??
					ActiveWindowHelper.GetMatchingActiveWindowProcessName());
				// Release may run before the UI queue. Resolve the captured layer before
				// exposing an active gesture so it can never execute the previous layer.
				layerAvailable = activation?.TrySelectInitialLayer() ?? true;
				if (layerAvailable)
				{
					if (isKbWaiting || IsLongPressOnlyTriggerEnabled)
					{
						Point timedPointer;
						if (LongPressPointerOverride is { } pointer) timedPointer = pointer();
						else
						{
							GetCursorPos(out var point);
							timedPointer = new Point(point.x, point.y);
						}
						// Publish the timed center before any Move/Up can observe active.
						(_currentDpiScaleX, _currentDpiScaleY) = RadialWindow.GetMonitorDpiScale(timedPointer);
						_startPoint = timedPointer;
						_lastMovePoint = timedPointer;
					}
					_isWaitingForThreshold = false;
					_isGestureActive = true;
					_activeProfile = profile;
					if (isKbWaiting)
					{
						_kbTriggerWaiting = false;
						_currentWheelFocusSession = null;
					}
				}
			}
			if (!layerAvailable)
			{
				CancelLongPressActivation(gestureVersion, activation, "LayerRemoved");
				return;
			}
			((DispatcherObject)Application.Current).Dispatcher.BeginInvoke((Delegate)(Action)delegate
			{
				try
				{
					if (_disposed || _mouseHook.IsPaused || !_isGestureActive || !IsCurrentGesture(gestureVersion) ||
						(activation != null && !ReferenceEquals(activation, _activeActivation)))
					{
						return;
					}
					if (activation != null && !activation.IsLayerAvailable)
					{
						CancelLongPressActivation(gestureVersion, activation, "LayerRemoved");
						return;
					}
					StartInteractionSession(profile);
					Point startPoint = _startPoint;
					if (LongPressPresentationOverride?.Invoke(startPoint, profile, gestureVersion, focusSession)
						?? ShowRadialUI(startPoint, profile, gestureVersion, focusSession))
					{
						RefreshHoverAfterUiChange(_lastMovePoint, gestureVersion);
						ApplyPendingHighlight();
						ApplyVolumePreview();
					}
				}
				catch (Exception ex)
				{
					AppLogger.LogError("ShowRadialUI failed in LongPressTimerCallback", ex);
					CancelLongPressActivation(gestureVersion, activation, "PresentationFailed");
				}
			}, DispatcherPriority.Normal, Array.Empty<object>());
		}
		catch
		{
			CancelLongPressActivation(gestureVersion, activation, "PresentationDispatchFailed");
		}
	}

	private void CancelLongPressActivation(long version, ProfileTriggerActivation? activation, string reason)
	{
		lock (_uiUpdateSync)
		{
			if (_gestureVersion == version && ReferenceEquals(activation, _activeActivation))
				CancelGestureTracking(reason);
		}
	}

	private void Hook_OnTriggerButtonUp(object? sender, MouseEventArgs e)
	{
		if (_pinState.Enabled) _pinState.ReleaseTrigger();
		if (_pinState.Enabled && _isGestureActive)
		{
			_pinState.ReleaseTrigger();
			_mouseTriggerDown = false;
			CancelLongPressTimer();
			e.Handled = true;
			return;
		}
		ProfileTriggerActivation? activation = e.TriggerActivation ?? _activeActivation;
		if (activation == null && _activeTrigger != null)
		{
			activation = ProfileTriggerRouter.CreateLegacyActivation(
				_activeProfile?.ProcessName,
				_activeTrigger,
				_activeProfile);
		}
		if (activation == null)
		{
			return;
		}
		TriggerConfig triggerConfig = activation.Trigger;
		if (triggerConfig.TriggerType != "Mouse")
		{
			return;
		}
		// 手势键抬起已由 Raw 事件处理，这里直接吞掉
		if (_gestureMode)
		{
			e.Handled = true;
			return;
		}

		string triggerButton = triggerConfig.MouseButton ?? ConfigManager.CurrentConfig.TriggerButton ?? "RightButton";
		bool ownsTriggerState = _mouseTriggerDown || _isGestureActive || _isWaitingForThreshold;
		bool shouldDebounce = ownsTriggerState &&
			ConfigManager.CurrentConfig.EnableMouseReleaseDebounce &&
			string.Equals(triggerButton, "RightButton", StringComparison.OrdinalIgnoreCase);

		if (shouldDebounce)
		{
			_mouseTriggerDown = false;
			CancelLongPressTimer();
			int debounceMs = Math.Clamp(ConfigManager.CurrentConfig.MouseReleaseDebounceMs, 1, 100);
			ScheduleMouseReleaseDebounce(e.Position, triggerButton, debounceMs, activation);
			e.Handled = true;
			return;
		}

		e.Handled = CompleteMouseTriggerRelease(e.Position, triggerButton, activation);
	}

	private bool CompleteMouseTriggerRelease(
		Point releasePosition,
		string triggerButton,
		ProfileTriggerActivation? activation = null,
		bool portalRelease = false, long? sampledPortalFrame = null)
	{
		if (!portalRelease && QueuePortalRelease(releasePosition, triggerButton, activation, sampledPortalFrame)) return true;
		if (sampledPortalFrame.HasValue && sampledPortalFrame != Interlocked.Read(ref _portalVisualEpoch))
		{
			CancelGestureTracking("PortalLayerSwitchDuringRelease");
			return true;
		}
		if (activation != null)
		{
			if (!ReferenceEquals(activation, _activeActivation))
			{
				// A delayed release/debounce must never close a newer activation.
				return false;
			}
			if (!activation.IsLayerAvailable)
			{
				_mouseTriggerDown = false; // This physical Up is already being consumed here.
				CancelGestureTracking("LayerRemoved");
				return true;
			}
		}
		bool wasTriggerDown = _mouseTriggerDown;
		_mouseTriggerDown = false;
		_activePhysicalMouseButton = null;
		CancelLongPressTimer();

		var focusSession = _currentWheelFocusSession;
		_currentWheelFocusSession = null;

		if (!wasTriggerDown && !_isGestureActive && !_isWaitingForThreshold)
		{
			// StarPie 未接管对应按下时，绝不可吞掉孤立的物理抬起事件。
			return false;
		}

		_pendingExecutionSession = focusSession;

		if (_isWaitingForThreshold)
		{
			CancelGestureTracking();
			_isWaitingForThreshold = false;
			if (!string.IsNullOrEmpty(triggerButton) && !TriggerConfig.IsLeftRightChord(triggerButton))
				ThreadPool.QueueUserWorkItem(_ => _mouseHook.ReplayTriggerClick(triggerButton));
			return true;
		}

		if (!_isGestureActive)
		{
			// 等待状态已结束但手势未激活时补发原生点击，避免丢键。
			if (!string.IsNullOrEmpty(triggerButton) && !TriggerConfig.IsLeftRightChord(triggerButton))
				ThreadPool.QueueUserWorkItem(_ => _mouseHook.ReplayTriggerClick(triggerButton));
			return true;
		}
		bool volumeTookOver = _volumeGestureTookOver;
		float volumeBaseline = _volumeBaseline;
		long? portalRevision = _portalAcceptInput ? _portalStack?.Revision : null;
		nint panelTarget = _keyboardPanelTarget;
		uint panelTargetPid = _keyboardPanelTargetPid;
		var finalState = EndActiveGesture(releasePosition);
		long executionVersion = GetCurrentGestureVersion();
			var endedInteractionSession = finalState.Interaction;
		int finalSector = finalState.Sector;
		int finalSubSector = finalState.SubSector;
		WheelProfile? finalProfile = finalState.Profile;
		RadialWindow? endedWindow = finalState.Window;
		bool isEscaped = finalState.IsEscaped;
		long endedPresentationVersion = finalState.PresentationVersion;
		bool isSubmenuLocked = finalState.IsSubmenuLocked;
		// 手势结束：同步复位音量接管状态，杜绝 took/active/baseline 残留污染下一手势。
		_volumeAdjustActive = false;
		_volumeGestureTookOver = false;
		_volumeBaseline = -1f;
		_volumeBaselineDist = 0.0;
		_volumeLastPercent = -1f;
		_volumeLastOsdTick = 0L;
		_volumeLockedSector = -1;
		_volumeFlickPrevDist = -1.0;
		_volumeFlickCancelled = false;
		_volumeMaxedOutDist = -1.0;
		((DispatcherObject)Application.Current).Dispatcher.BeginInvoke((Delegate)(Action)delegate
		{
			using var interactionCompletion = endedInteractionSession;
			ActionItem? targetAction = null;
			try
			{
				if (_disposed)
				{
					endedInteractionSession?.End("Disposed");
					return;
				}

				if (focusSession != null && (focusSession.IsCancelled || !ReferenceEquals(focusSession, _pendingExecutionSession)))
				{
					endedInteractionSession?.Cancel("Superseded");
					AppLogger.LogWarn($"Gesture release execution skipped: focus session for 0x{focusSession.TargetInfo.Hwnd:X} ({focusSession.TargetInfo.ProcessName}) was cancelled or superseded.");
					return;
				}

				if (volumeTookOver)
				{
					if (isEscaped && volumeBaseline >= 0f)
					{
						SystemVolume.SetVolume(volumeBaseline);
					}
					if (endedWindow?.PresentationVersion == endedPresentationVersion)
					{
						endedWindow.SetVolumePreview(-1, isActive: false);
					}
				}
				CloseGestureWindow(endedWindow, endedPresentationVersion);
				if (portalRevision.HasValue && portalRevision != ConfigManager.ConfigurationRevision)
				{
					endedInteractionSession?.Cancel("PortalSourceChanged");
					return;
				}
				if (volumeTookOver)
				{
					endedInteractionSession?.End("VolumeAdjusted");
					return;
				}
				if (!ResolveGestureRelease(finalState.Deep, finalProfile, finalState.Layer, finalSector, finalSubSector,
					isEscaped, isSubmenuLocked, out targetAction))
				{
					endedInteractionSession?.Cancel("LayerRemoved");
					return;
				}
				if (targetAction?.IsWheelPortal == true) targetAction = null;
				if (targetAction == null)
				{
					ActionItem? cancelAction = ConfigManager.CurrentConfig?.CancelAction;
					if (isEscaped &&
						ConfigManager.CurrentConfig?.EnableCancelAction == true &&
						cancelAction != null && !string.IsNullOrEmpty(cancelAction.Type))
					{
						targetAction = cancelAction;
					}
				}

				// 焦点安全校验：若本次鼠标手势指向后台目标窗口，必须确认焦点已稳妥对齐到目标，
				// 杜绝因快速松手、UI排队竞态或激活失败而把目标动作误发给前台旧窗口
				if (targetAction != null && focusSession != null && focusSession.TargetInfo.IsEligibleBackgroundTarget)
				{
					if (focusSession.IsCancelled)
					{
						AppLogger.LogWarn($"Gesture action skipped: focus session for 0x{focusSession.TargetInfo.Hwnd:X} ({focusSession.TargetInfo.ProcessName}) was cancelled.");
						targetAction = null;
					}
					else
					{
						if (focusSession.FocusState == WheelFocusState.NotAttempted)
						{
							WheelFocusSwitcher.SwitchFocus(focusSession);
						}

						bool focusAligned = (focusSession.FocusState == WheelFocusState.Focused || focusSession.FocusState == WheelFocusState.AlreadyForeground)
							&& WheelFocusSwitcher.IsTargetValid(focusSession.TargetInfo)
							&& (WheelFocusSwitcher.GetForegroundWindowSafe() == focusSession.TargetInfo.Hwnd);

						if (!focusAligned)
						{
							AppLogger.LogWarn($"Gesture action skipped: target window 0x{focusSession.TargetInfo.Hwnd:X} ({focusSession.TargetInfo.ProcessName}) focus could not be established; aborted to prevent dispatching to previous foreground.");
							targetAction = null;
						}
					}
				}

				if (targetAction != null)
				{
					endedInteractionSession?.Confirm(targetAction, ReleaseInteractionTarget(finalState.Deep, finalSector, finalSubSector, isEscaped), isEscaped ? "Escaped" : "NoAction");

					// 构建目标执行上下文，将目标保护延伸至 ActionExecutor 队列消费入口
					ActionExecutionContext? execContext = null;
					if (focusSession?.TargetInfo != null && focusSession.TargetInfo.Hwnd != IntPtr.Zero)
					{
						execContext = focusSession.TargetInfo.CreateExecutionContext(
							() =>
							{
								if (_disposed) return false;
								if (_mouseHook != null && _mouseHook.IsPaused) return false;
								if (focusSession.IsCancelled) return false;
								return true;
							},
							() =>
							{
								Interlocked.CompareExchange(ref _pendingExecutionSession, null, focusSession);
							}
						);
					}
					else if (targetAction.Type == "ActionPanel" && panelTarget != 0 && panelTargetPid != 0)
					{
						execContext = new ActionExecutionContext(panelTarget, panelTargetPid, "",
							() => !_disposed && (_mouseHook == null || !_mouseHook.IsPaused) && IsCurrentGesture(executionVersion));
					}

					EnqueueGestureAction(targetAction, execContext, releasePosition, finalState.TriggerModifiers);
				}
				else
				{
					endedInteractionSession?.Cancel(isEscaped ? "Escaped" : "NoAction");
					Interlocked.CompareExchange(ref _pendingExecutionSession, null, focusSession);
				}
			}
			finally
			{
				if (targetAction == null)
				{
					Interlocked.CompareExchange(ref _pendingExecutionSession, null, focusSession);
				}
			}
		}, DispatcherPriority.Normal, Array.Empty<object>());
		return true;
	}

	private void ScheduleMouseReleaseDebounce(
		Point releasePosition,
		string triggerButton,
		int debounceMs,
		ProfileTriggerActivation? activation = null)
	{
		lock (_mouseReleaseDebounceLock)
		{
			if (_mouseReleasePending)
			{
				return;
			}
			lock (_uiUpdateSync)
                if (_isGestureActive && (_fixedSession != null || UsesFixedRings(_activeProfile)))
                {
                    var selection = CaptureDeepRelease(releasePosition);
                    _debouncedFixedRelease = new(selection, _fixedSession, _selectedSectorIndex, _selectedSubSectorIndex, _lastEscapedState);
                }
            _mouseReleasePending = true;
			_pendingPortalReleaseFrame = _portalAcceptInput ? Interlocked.Read(ref _portalVisualEpoch) : null;
            _pendingMouseReleasePosition = releasePosition;
			_pendingMouseReleaseButton = triggerButton;
			_pendingMouseReleaseActivation = activation;
			int generation = ++_mouseReleaseDebounceGeneration;
			_mouseReleaseDebounceTimer?.Dispose();
			_mouseReleaseDebounceTimer = new System.Threading.Timer(
				_ => CompletePendingMouseRelease(generation),
				null,
				TimeSpan.FromMilliseconds(debounceMs),
				System.Threading.Timeout.InfiniteTimeSpan);
		}
	}

	private void CompletePendingMouseRelease(int generation)
	{
		System.Threading.Timer? completedTimer = null;
		lock (_mouseReleaseDebounceLock)
		{
			if (!_mouseReleasePending || generation != _mouseReleaseDebounceGeneration)
			{
				return;
			}
			_mouseReleasePending = false;
			completedTimer = _mouseReleaseDebounceTimer;
			_mouseReleaseDebounceTimer = null;
			ProfileTriggerActivation? activation = _pendingMouseReleaseActivation;
			_pendingMouseReleaseActivation = null;
			CompleteMouseTriggerRelease(_pendingMouseReleasePosition, _pendingMouseReleaseButton, activation,
				sampledPortalFrame: _pendingPortalReleaseFrame);
		}
		completedTimer?.Dispose();
	}

	private bool TryCancelPendingMouseReleaseAsBounce(ProfileTriggerActivation? activation = null, TargetWindowInfo? target = null)
	{
		System.Threading.Timer? timerToCancel;
		lock (_mouseReleaseDebounceLock)
		{
			if (!_mouseReleasePending)
			{
				return false;
			}
			if (target != null &&
				(!ProfileTriggerActivation.IsSameTarget(_currentWheelFocusSession?.TargetInfo, target) ||
				 _currentWheelFocusSession!.IsCancelled || !WheelFocusSwitcher.IsTargetValid(_currentWheelFocusSession.TargetInfo))) return false;
			if (activation != null && _pendingMouseReleaseActivation != null &&
				!activation.IsSameRoute(_pendingMouseReleaseActivation))
			{
				// Do not let a different trigger consume the pending release as a bounce.
				return false;
			}
			_mouseReleasePending = false;
			_mouseReleaseDebounceGeneration++;
			_pendingMouseReleaseActivation = null;
			timerToCancel = _mouseReleaseDebounceTimer;
			_mouseReleaseDebounceTimer = null;
		}
		timerToCancel?.Dispose();
        lock (_uiUpdateSync)
        {
            if (_debouncedFixedRelease != null && _fixedSession != null)
                QueueFixedRender(_fixedSession);
            _debouncedFixedRelease = null;
        }
        return true;
	}

	private void CancelMouseReleaseDebounce()
	{
		System.Threading.Timer? timerToCancel;
		lock (_mouseReleaseDebounceLock)
		{
			_mouseReleasePending = false;
			_mouseReleaseDebounceGeneration++;
			_pendingMouseReleaseActivation = null;
			timerToCancel = _mouseReleaseDebounceTimer;
			_mouseReleaseDebounceTimer = null;
		}
		timerToCancel?.Dispose();
	}

	private void Hook_OnMouseWheel(object? sender, MouseWheelHookEventArgs e)
	{
		if (_portalDepth > 1) return;
		if (_isGestureActive && _radialWindow != null && _activeProfile != null)
		{
			_activeProfile.EnsureLayers();
			if (_activeProfile.Layers.Count > 1)
			{
				string trigger = ConfigManager.CurrentConfig?.LayerSwitchTrigger ?? "Wheel";
				if (string.Equals(trigger, "Wheel", StringComparison.OrdinalIgnoreCase))
				{
					int count = _activeProfile.Layers.Count;
					int curIdx = _activeProfile.ActiveLayerIndex;
					int nextIdx;
					if (e.Delta > 0)
					{
						nextIdx = (curIdx - 1 + count) % count;
					}
					else
					{
						nextIdx = (curIdx + 1) % count;
					}
					long request = BeginFixedLayerSwitch(_activeProfile, nextIdx);
					_submenuLock.Reset();
					_pinExpandedParent = -1;
					_suppressPrimaryOnRelease = false;
					QueueHighlightUpdate(-2, -1, false, false, GetCurrentGestureVersion());

					// 这个判空不能删：_radialWindow 由 _uiUpdateSync 保护，且会在 hook 线程的异常路径里
					// 被置回 null；而本段读它只持有 _mouseReleaseDebounceLock —— 两把锁不互斥，
					// 字段确实可能在两次读之间变成 null。CA1508 报「rw != null 恒真」是跨线程字段的误报。
					RadialWindow? rw = _radialWindow;
					if (rw != null)
					{
						long version = GetCurrentGestureVersion();
						DispatchUi(() => SwitchRadialLayerOnUi(rw, nextIdx, version, request));
					}
					e.Handled = true;
					return;
				}
			}
		}
	}

	private void KeyboardHook_OnKeyDown(object? sender, GlobalKeyEventArgs e)
	{
		if (_pinState.OwnsKeyUp(e.VkCode)) { e.Handled = true; return; }
		if ((e.VkCode is 8 or 27) && QueuePortalBack(e.VkCode == 27 ? PortalBackInput.Escape : PortalBackInput.Backspace))
		{
			_pinState.OwnKeyUp(e.VkCode);
			e.Handled = true;
			return;
		}
		if (HandlePinnedKeyDown(e)) return;
		if (_isGestureActive)
		{
			// ESC 按键即刻取消手势轮盘并吞键，防止干扰前台应用
			if (e.VkCode == 27)
			{
				CancelGestureTracking(reason: "Cancelled");
				e.Handled = true;
				return;
			}
		}

		if (_portalDepth < 2 && _isGestureActive && _radialWindow != null && _activeProfile != null)
		{
			_activeProfile.EnsureLayers();
			if (_activeProfile.Layers.Count > 1)
			{
				string trigger = ConfigManager.CurrentConfig?.LayerSwitchTrigger ?? "Wheel";
				bool isLayerSwitchKey = false;
				if (string.Equals(trigger, "Tab", StringComparison.OrdinalIgnoreCase) && e.VkCode == 9)
				{
					isLayerSwitchKey = true;
				}
				else if (string.Equals(trigger, "CustomKey", StringComparison.OrdinalIgnoreCase) && e.VkCode == (ConfigManager.CurrentConfig?.LayerSwitchVkCode ?? 9))
				{
					isLayerSwitchKey = true;
				}

				if (isLayerSwitchKey)
				{
					int count = _activeProfile.Layers.Count;
					int curIdx = _activeProfile.ActiveLayerIndex;
					int nextIdx = (curIdx + 1) % count;
					long request = BeginFixedLayerSwitch(_activeProfile, nextIdx);
					_submenuLock.Reset();
					_pinExpandedParent = -1;
					_suppressPrimaryOnRelease = false;
					QueueHighlightUpdate(-2, -1, false, false, GetCurrentGestureVersion());

					// 这个判空不能删：_radialWindow 由 _uiUpdateSync 保护，且会在 hook 线程的异常路径里
					// 被置回 null；而本段读它只持有 _mouseReleaseDebounceLock —— 两把锁不互斥，
					// 字段确实可能在两次读之间变成 null。CA1508 报「rw != null 恒真」是跨线程字段的误报。
					RadialWindow? rw = _radialWindow;
					if (rw != null)
					{
						long version = GetCurrentGestureVersion();
						DispatchUi(() => SwitchRadialLayerOnUi(rw, nextIdx, version, request));
					}
					e.Handled = true;
					return;
				}
			}
		}
		if (ProfileTriggerRouter.IsRecording) return;
		if (_isGestureActive || _isWaitingForThreshold || _kbTriggerWaiting)
		{
			if (_isGestureActive && _activeTrigger?.TriggerType == "Keyboard" &&
				(_activeActivation?.IsDedicated == true ? e.VkCode == _activeTrigger.VkCode :
				 ProfileTriggerRouter.MatchesLegacy(_activeTrigger, ProfileTriggerSignature.ForKeyboard(e.VkCode, e.Modifiers)))) e.Handled = true;
			return;
		}
		TargetWindowInfo? keyboardTarget = (ConfigManager.CurrentConfig.EnableComponentIdentification || ConfigManager.CurrentConfig.PinWheelAfterTrigger)
			? WheelFocusSwitcher.CreateForegroundTargetSnapshot() : null;
		if ((ConfigManager.CurrentConfig.EnableComponentIdentification || ConfigManager.CurrentConfig.PinWheelAfterTrigger) && keyboardTarget == null) return;
		string activeProc = keyboardTarget?.MatchingProcessName ?? ActiveWindowHelper.GetMatchingActiveWindowProcessName();
		if (ProfileTriggerRouter.TryResolveKeyboard(activeProc, e.VkCode, e.Modifiers,
			out ProfileTriggerActivation? activation) != ProfileTriggerResolution.Match || activation == null) return;
		TriggerConfig triggerConfig = activation.Trigger;
		if (CheckIsIsolated(out string _, triggerConfig, keyboardTarget)) return;
		nint panelTarget = keyboardTarget?.Hwnd ?? WheelFocusSwitcher.GetForegroundWindowSafe();
		uint panelTargetPid = keyboardTarget?.ProcessId ?? ActiveWindowHelper.GetWindowRealProcessId(panelTarget);
		if (_currentWheelFocusSession != null)
		{
			_currentWheelFocusSession.Cancel();
			_currentWheelFocusSession = null;
		}
		InvalidatePendingExecutionSession();
		GetCursorPos(out var lpPoint);
		_startPoint = new Point(lpPoint.x, lpPoint.y);
		_lastMovePoint = _startPoint;
		var (dpiX, dpiY) = RadialWindow.GetMonitorDpiScale(_startPoint);
		_currentDpiScaleX = dpiX;
		_currentDpiScaleY = dpiY;
		BeginGestureTracking();
		_activeActivation = activation;
		_activeTrigger = triggerConfig;
		_activeProfile = activation.Profile;
		_keyboardMatchingTarget = keyboardTarget;
		_keyboardPanelTarget = panelTarget;
		_keyboardPanelTargetPid = panelTargetPid;
		_isWaitingForThreshold = true;
		_isGestureActive = false;
		_kbTriggerWaiting = true;
		_kbTriggerDownTick = Environment.TickCount64;
		if (ConfigManager.CurrentConfig.LongPressTrigger) StartLongPressTimer();
		// Down/Up remain native until activation, preserving ordinary quick taps.
	}

	private void KeyboardHook_OnKeyUp(object? sender, GlobalKeyEventArgs e)
	{
		if (_pinState.ConsumeKeyUp(e.VkCode)) { e.Handled = true; return; }
		if (_pinState.Enabled && _activeTrigger?.TriggerType == "Keyboard" && e.VkCode == _activeTrigger.VkCode)
			_pinState.ReleaseTrigger();
		if (_pinState.Enabled && _isGestureActive && _activeTrigger?.TriggerType == "Keyboard" &&
			ProfileTriggerRouter.IsKeyboardRelease(_activeTrigger, e.VkCode))
		{
			CancelLongPressTimer();
			e.Handled = false; // The original physical keyboard Down was deliberately passed through.
			return;
		}
		TriggerConfig? triggerConfig = _activeActivation?.Trigger ?? _activeTrigger;
		if (triggerConfig == null || !ProfileTriggerRouter.IsKeyboardRelease(triggerConfig, e.VkCode)) return;
		if (_portalAcceptInput)
		{
			_portalKeyReleased = true;
			Point release = KeyboardReleasePointerOverride is { } readPortalPointer ? readPortalPointer() ?? _lastMovePoint :
				GetCursorPos(out var portalCursor) ? new Point(portalCursor.x, portalCursor.y) : _lastMovePoint;
			if (QueuePortalRelease(release, "", _activeActivation))
			{
				// The matching keyboard down was deliberately passed to Windows.
				e.Handled = false;
				return;
			}
		}
		if (_activeActivation?.IsLayerAvailable == false)
		{
			CancelGestureTracking("LayerRemoved");
			return;
		}

		TargetWindowInfo? keyboardTarget = _keyboardMatchingTarget;
		nint panelTarget = _keyboardPanelTarget;
		uint panelTargetPid = _keyboardPanelTargetPid;
		_keyboardMatchingTarget = null;
		CancelLongPressTimer();
		if (_isWaitingForThreshold)
		{
			// 穿透模式：轻点（未达长按或拖动阈值）时 Down/Up 均已原生放行，
			// 直接取消跟踪即可，无需吞键补发。
			_kbTriggerWaiting = false;
			_isWaitingForThreshold = false;
			_isGestureActive = false;
			_activeActivation = null;
			_activeTrigger = null;
		}
		else
		{
			if (!_isGestureActive)
			{
				// 穿透模式：无手势进行，Down 从未被吞，KeyUp 原生放行。
				_kbTriggerWaiting = false;
				return;
			}
			bool volumeTookOver = _volumeGestureTookOver;
			float volumeBaseline = _volumeBaseline;
			Point? triggerPoint = KeyboardReleasePointerOverride is { } readPosition ? readPosition() :
				GetCursorPos(out var cursor) ? new Point(cursor.x, cursor.y) : null;
			var finalState = EndActiveGesture(triggerPoint);
			var endedInteractionSession = finalState.Interaction;
			int finalSector = finalState.Sector;
			int finalSubSector = finalState.SubSector;
			WheelProfile? finalProfile = finalState.Profile;
			RadialWindow? endedWindow = finalState.Window;
			bool isEscaped = finalState.IsEscaped;
			long endedPresentationVersion = finalState.PresentationVersion;
			long executionVersion = GetCurrentGestureVersion();
			bool isSubmenuLocked = finalState.IsSubmenuLocked;
			_volumeAdjustActive = false;
			_volumeGestureTookOver = false;
			_volumeBaseline = -1f;
			_volumeBaselineDist = 0.0;
			_volumeLastPercent = -1f;
			_volumeLastOsdTick = 0L;
			_volumeLockedSector = -1;
			_volumeFlickPrevDist = -1.0;
			_volumeFlickCancelled = false;
			_volumeMaxedOutDist = -1.0;
			((DispatcherObject)Application.Current).Dispatcher.BeginInvoke((Delegate)(Action)delegate
			{
				using var interactionCompletion = endedInteractionSession;
				if (volumeTookOver)
				{
					// 本手势已接管音量调节：外甩取消则恢复基准音量，正常松手保持最终音量；
					// 隐藏音量预览并跳过全部动作执行（不再注入单键音量键）
					if (isEscaped && volumeBaseline >= 0f)
					{
						SystemVolume.SetVolume(volumeBaseline);
					}
					if (endedWindow?.PresentationVersion == endedPresentationVersion)
					{
						endedWindow.SetVolumePreview(-1, isActive: false);
					}
				}
				CloseGestureWindow(endedWindow, endedPresentationVersion);
				if (volumeTookOver)
				{
					endedInteractionSession?.End("VolumeAdjusted");
					return;
				}
				ActionItem? targetAction = null;
				if (!ResolveGestureRelease(finalState.Deep, finalProfile, finalState.Layer, finalSector, finalSubSector,
					isEscaped, isSubmenuLocked, out targetAction))
				{
					endedInteractionSession?.Cancel("LayerRemoved");
					return;
				}
				if (targetAction == null)
				{
					// 仅"外甩取消"（释放时处于外甩状态且未选中任何动作）时执行自定义取消动作；
					// 回到中心取消按钮松手仍为默认静默关闭。
					ActionItem? cancelAction = ConfigManager.CurrentConfig?.CancelAction;
					if (isEscaped &&
						ConfigManager.CurrentConfig?.EnableCancelAction == true &&
						cancelAction != null && !string.IsNullOrEmpty(cancelAction.Type))
					{
						targetAction = cancelAction;
					}
				}
				if (targetAction != null)
				{
					endedInteractionSession?.Confirm(targetAction, ReleaseInteractionTarget(finalState.Deep, finalSector, finalSubSector, isEscaped), isEscaped ? "Escaped" : "NoAction");
					ActionExecutionContext? context = keyboardTarget?.CreateExecutionContext(
						() => !_disposed && !_mouseHook.IsPaused && IsCurrentGesture(executionVersion));
					if (targetAction.Type == "ActionPanel" && context == null && panelTarget != 0 && panelTargetPid != 0)
						context = new ActionExecutionContext(panelTarget, panelTargetPid, "",
							() => !_disposed && !_mouseHook.IsPaused && IsCurrentGesture(executionVersion));
					EnqueueGestureAction(targetAction, context, triggerPoint, finalState.TriggerModifiers);
				}
				else
				{
					endedInteractionSession?.Cancel(isEscaped ? "Escaped" : "NoAction");
				}
			}, DispatcherPriority.Normal, Array.Empty<object>());
			// 穿透模式：激活前的 Down 已原生放行，KeyUp 放行与其配对，
			// 避免前台应用按键状态卡死。
			e.Handled = false;
		}
	}

	private void Hook_OnMouseMove(object? sender, MouseEventArgs e)
	{
		// 鼠标手势：采集轨迹
		if (_gestureMode)
		{
			if (IsLongPressOnlyTriggerEnabled)
			{
				return;
			}
			if (_gestureWaiting)
			{
				double gScaleX = (_currentDpiScaleX > 0.0) ? _currentDpiScaleX : 1.0;
				double gScaleY = (_currentDpiScaleY > 0.0) ? _currentDpiScaleY : 1.0;
				double gdx = (e.Position.X - _gesturePressPoint.X) / gScaleX;
				double gdy = (e.Position.Y - _gesturePressPoint.Y) / gScaleY;
				double gDist = Math.Sqrt(gdx * gdx + gdy * gdy);
				if (gDist >= ConfigManager.CurrentConfig.DragThreshold)
				{
					_gestureWaiting = false;
					_gestureTracking = true;
					_gestureLastSample = e.Position;
					ShowGestureTrail();
				}
			}
			else if (_gestureTracking)
			{
				FeedGesturePoint(e.Position);
			}
			return;
		}
		if (_isWaitingForThreshold)
		{
			if (IsMovementTriggerSuppressed)
			{
				// 只限制呼出阶段，保留长按计时；轮盘激活后的滑动选择仍走原有路径。
				return;
			}
			Point position = e.Position;
			double scaleX = (_currentDpiScaleX > 0.0) ? _currentDpiScaleX : 1.0;
			double scaleY = (_currentDpiScaleY > 0.0) ? _currentDpiScaleY : 1.0;
			double num = (position.X - _startPoint.X) / scaleX;
			position = e.Position;
			double num2 = (position.Y - _startPoint.Y) / scaleY;
			double num3 = num * num + num2 * num2;
			double dragThreshold = ConfigManager.CurrentConfig.DragThreshold;
			if (num3 >= dragThreshold * dragThreshold)
			{
				if (_kbTriggerWaiting && Environment.TickCount64 - _kbTriggerDownTick < KeyboardTriggerMinHoldMs)
				{
					// 穿透模式持握门槛：触发键按下未满 200ms 不唤出轮盘，
					// 快速敲击/甩动按普通按键处理；位移持续累积，满门槛后自然激活。
					return;
				}
				// 粘滞轮盘占位期间不起真手势（同屏一轮盘，与长按路径同一道闸）。
				// 按下不吞位移状态：遮罩收着的这一下最终按普通点击收尾。
				if (WinPieGestures.Plugins.StickyWheelSession.IsActive)
				{
					return;
				}
				bool wasKb;
				lock (_longPressLock)
				{
					// Movement and the timer compete for one activation. Recheck after
					// acquiring the same gate used by the timed claim.
					if (!_isWaitingForThreshold || _isGestureActive) return;
					wasKb = _kbTriggerWaiting;
					_kbTriggerWaiting = false;
					_isWaitingForThreshold = false;
					_isGestureActive = true;
					CancelLongPressTimer();
				}
				if (wasKb && _currentWheelFocusSession != null)
				{
					_currentWheelFocusSession.Cancel();
					_currentWheelFocusSession = null;
				}
				string activeWindowProcessName = (!wasKb && _currentWheelFocusSession?.TargetInfo != null && !string.IsNullOrEmpty(_currentWheelFocusSession.TargetInfo.MatchingProcessName))
					? _currentWheelFocusSession.TargetInfo.MatchingProcessName
					: _keyboardMatchingTarget?.MatchingProcessName ?? ActiveWindowHelper.GetMatchingActiveWindowProcessName();
				ProfileTriggerActivation? activation = _activeActivation;
				if (activation != null && !activation.TrySelectInitialLayer())
				{
					CancelGestureTracking("LayerRemoved");
					return;
				}
				_activeProfile = activation?.Profile ?? ConfigManager.GetProfileForProcess(activeWindowProcessName);
				StartInteractionSession(_activeProfile);
				Point center = _startPoint;
				WheelProfile profile = _activeProfile;
				Point initialPos = e.Position;
				long gestureVersion = GetCurrentGestureVersion();
				var focusSession = wasKb ? null : _currentWheelFocusSession;
				// Publish the threshold-crossing position before the UI callback is
				// queued. Later move events replace it with the newest state.
				ProcessMove(initialPos);
				((DispatcherObject)Application.Current).Dispatcher.BeginInvoke((Delegate)(Action)delegate
				{
					try
					{
						if (!_isGestureActive || !IsCurrentGesture(gestureVersion) ||
							(activation != null && !ReferenceEquals(activation, _activeActivation)))
						{
							return;
						}
						if (ShowRadialUI(center, profile, gestureVersion, focusSession))
						{
							ApplyPendingHighlight();
						ApplyVolumePreview();
						}
					}
					catch (Exception ex)
					{
						AppLogger.LogError("ShowRadialUI failed in Hook_OnMouseMove", ex);
						_isWaitingForThreshold = true;
						_isGestureActive = false;
						_kbTriggerWaiting = false;
					}
				}, DispatcherPriority.Normal, Array.Empty<object>());
			}
		}
		else if (_isGestureActive)
		{
			ProcessMove(e.Position);
		}
	}

	private void ProcessMove(Point currentPoint)
	{
		if (currentPoint != _lastMovePoint) RelinquishPinnedArrowSelection();
		if (!QueuePortalMove(currentPoint)) ProcessMoveCore(currentPoint);
	}

	private void ProcessMoveCore(Point currentPoint)
	{
		if (ProcessFixedMove(currentPoint)) return;
		if (_pinState.Enabled)
		{
			QueuePinnedHover(currentPoint);
			return;
		}
		if (ProcessDeepMove(currentPoint)) return;
		_suppressPrimaryOnRelease = false;
		_lastMovePoint = currentPoint;
		double moveScaleX = (_currentDpiScaleX > 0.0) ? _currentDpiScaleX : 1.0;
		double moveScaleY = (_currentDpiScaleY > 0.0) ? _currentDpiScaleY : 1.0;
		double num = (currentPoint.X - _startPoint.X) / moveScaleX;
		double num2 = (currentPoint.Y - _startPoint.Y) / moveScaleY;
		double num3 = Math.Sqrt(num * num + num2 * num2);
		int num4 = -1;
		int num5 = -1;
		bool flag = false;
		double num6 = (ConfigManager.CurrentConfig.CoreDeadzoneRadius > 0.0)
			? ConfigManager.CurrentConfig.CoreDeadzoneRadius
			: Math.Min(ConfigManager.CurrentConfig.CoreRadius, ConfigManager.CurrentConfig.DragThreshold * 0.6);
		if (num6 <= 0.0)
		{
			num6 = 15.0;
		}
		bool flag2 = false;
		bool? fixedPopupExpansion = _fixedSession?.Persistent;
		double num7 = ((ConfigManager.CurrentConfig.SubWheelTriggerDistance > 20.0) ? ConfigManager.CurrentConfig.SubWheelTriggerDistance : 95.0);
		if (num3 < num6 && _fixedSession is not { IsHoneycomb: true })
		{
			_submenuLock.Reset();
		}
		else
		{
			double wheelRadius = ConfigManager.CurrentConfig.WheelRadius;
			bool enableMultiTier = ConfigManager.CurrentConfig.EnableMultiTier;
			double num8 = ((ConfigManager.CurrentConfig.SubWheelOuterRadius > 0.0) ? ConfigManager.CurrentConfig.SubWheelOuterRadius : (wheelRadius * 1.55));
			double num9 = (enableMultiTier ? (num8 + 20.0) : wheelRadius);
			// 角度与初判扇区提前到外甩判定之前：外甩短路需要知道当前指向扇区；
			// 音量加/减扇区豁免外甩短路，保证"拖距调音"在任意拖距都可调（外甩不再吞掉音量手势）。
			double num11 = Math.Atan2(num2, num) * (180.0 / Math.PI);
			if (num11 < 0.0)
			{
				num11 += 360.0;
			}
			int num12 = _activeProfile?.SectorCount ?? 8;
			if (num12 <= 0)
			{
				num12 = 8;
			}
			double num13 = 360.0 / (double)num12;
			num4 = (int)Math.Floor((num11 + num13 / 2.0) / num13) % num12;
			bool isFan = ConfigManager.CurrentConfig.SubmenuStyle == "Fan";
			bool lockEnabled = ConfigManager.CurrentConfig.LockParentSectorOnSubmenu;
			if (lockEnabled && _fixedSession is not { IsHoneycomb: true })
			{
				// 先保持/解除父锁，外甩和音量门禁也必须使用这个实际父扇区。
				num4 = _submenuLock.ResolveParentSector(true, enableMultiTier, isFan, num3, num4,
					wheelRadius, ConfigManager.CurrentConfig);
			}
			else if (!lockEnabled)
			{
				_submenuLock.Reset();
			}
			bool isVolumeSector = IsVolumeSector(num4) || _volumeAdjustActive;
			if (ConfigManager.CurrentConfig.EnableOuterEscapeCancel && !isVolumeSector && _fixedSession is not { IsHoneycomb: true })
			{
				double num10 = ((ConfigManager.CurrentConfig.OuterEscapeDistance > 0.0) ? ConfigManager.CurrentConfig.OuterEscapeDistance : (num9 * 1.5));
				if (num3 > num10)
				{
					flag = true;
					num4 = -1;
					num5 = -1;
					_submenuLock.Reset();
				}
			}
			if (!flag && _fixedSession is { IsHoneycomb: true } fanSession)
			{
				var hit = fanSession.HitHoneycombInner(currentPoint, _submenuLock);
				if (hit.Level == 2 && FixedRingMenu.TryDecodeSecondaryKey(hit.Index, out int owner, out int child))
				{
					num4 = owner;
					num5 = child;
					flag2 = true;
				}
				else
                {
                    num4 = hit.Level == 1 ? hit.Index : hit.Index == -1 ? -1 : -2;
                    if (!fanSession.Persistent && fanSession.ExtendedPrimary >= 0 && num4 != -1 &&
                        (num4 == -2 || num4 == fanSession.ExtendedPrimary))
                    {
                        num4 = fanSession.ExtendedPrimary;
                        flag2 = true;
                    }
                }
			}
			else if (!flag)
			{
				if (lockEnabled)
				{
					// 子盘已展开但尚未进入花瓣时，仍允许直接划入该父项的可见侧翼。
					if (!_submenuLock.IsLocked && isFan && enableMultiTier && _lastShowSubTier && _selectedSectorIndex >= 0)
					{
						ActionItem? previousParent = InputRoot(_selectedSectorIndex);
						double angleDiff = Math.Abs(NormalizeAngleDeg(num11 - _selectedSectorIndex * num13));
						int previousHit = _submenuLock.HitTestFan(ConfigManager.CurrentConfig, num, num2,
							_selectedSectorIndex, num12, previousParent?.InlineSubActions?.Count ?? 0, _selectedSubSectorIndex);
						if (num3 >= SubmenuLockTracker.GetSubmenuExitDistance(ConfigManager.CurrentConfig, true, wheelRadius)
							&& (previousHit >= 0 || angleDiff <= num13 * 0.90))
						{
							num4 = _selectedSectorIndex;
						}
					}
				}
				else
				{
					// 蜂窝扇二级轮盘防抖与扇区保持锁定 (Hysteresis & Parent Sector Lock - 遗留保持)
					if (enableMultiTier && isFan && _lastShowSubTier && _selectedSectorIndex >= 0 && _selectedSectorIndex < (_activeProfile?.Actions.Count ?? 0))
					{
						double parentCenterAngle = (double)_selectedSectorIndex * num13;
						double angleDiff = Math.Abs(NormalizeAngleDeg(num11 - parentCenterAngle));
						double exitDist = Math.Max(25.0, num7 - 22.0);

						// 在蜂窝扇已激活状态下，若光标距离未明显缩回内圈且处于展开扇面内（±num13 * 0.90），
						// 锁定当前主扇区，彻底杜绝划向两侧子扇区时因极角越界而切回一级轮盘或跳变扇区
						if (num3 >= exitDist && angleDiff <= num13 * 0.90)
						{
							num4 = _selectedSectorIndex;
						}
					}
				}

				if (enableMultiTier && _activeProfile != null && num4 >= 0 && num4 < _activeProfile.Actions.Count)
				{
					ActionItem? actionItem = InputRoot(num4);
					if (actionItem != null && actionItem.InlineSubActions != null && actionItem.InlineSubActions.Count > 0)
					{
						if (isFan)
						{
							double fanTriggerDist = ((_lastShowSubTier && _selectedSectorIndex == num4) || (lockEnabled && _submenuLock.IsLocked))
								? Math.Max(25.0, num7 - 22.0)
								: num7;
							if (lockEnabled && _submenuLock.IsLocked)
							{
								fanTriggerDist = SubmenuLockTracker.GetSubmenuExitDistance(ConfigManager.CurrentConfig, true, wheelRadius);
							}

							if (num3 >= fanTriggerDist || _fixedSession?.ExtendedPrimary == num4)
							{
								flag2 = true;
								num5 = lockEnabled
									? _submenuLock.HitTestFan(ConfigManager.CurrentConfig, num, num2, num4, num12,
										actionItem.InlineSubActions.Count, _selectedSubSectorIndex)
									: HitTestFanSubs(currentPoint, _startPoint, num4, actionItem.InlineSubActions.Count);
							}
						}
						else
						{
							bool expandOnPopup = fixedPopupExpansion ?? ConfigManager.CurrentConfig.ExpandsSubRingsOnPopup;
							if (num3 >= num7 || _fixedSession?.ExtendedPrimary == num4 || expandOnPopup || (lockEnabled && _submenuLock.IsLocked))
							{
								flag2 = true;
							}
							double num14 = ((ConfigManager.CurrentConfig.SubWheelInnerGap >= 0.0) ? ConfigManager.CurrentConfig.SubWheelInnerGap : 4.0);
							double num15 = wheelRadius + num14 + 2.0;
							if (num3 >= num15 && (!lockEnabled || (flag2 && num3 <= num8)))
							{
								int count = actionItem.InlineSubActions.Count;
								double num16 = (double)num4 * num13 - num13 / 2.0;
								double num17;
								for (num17 = num11 - num16; num17 < 0.0; num17 += 360.0)
								{
								}
								while (num17 >= 360.0)
								{
									num17 -= 360.0;
								}
								if (num17 <= num13)
								{
									num5 = Math.Clamp((int)(num17 / (num13 / (double)count)), 0, count - 1);
								}
								else
								{
									num5 = -1;
								}
							}
						}

						// Deep branches are navigation targets. An angular projection through a gap
						// or beyond a petal must never replace the current page.
						if (!lockEnabled && num5 >= 0 && !UsesFixedRings(_activeProfile) && CaptureReleaseLayer(_activeProfile)?.EffectiveMaxMenuDepth > 2 &&
							num5 < actionItem.InlineSubActions.Count && actionItem.InlineSubActions[num5]?.InlineSubActions is { Count: > 0 })
						{
							if (isFan)
								num5 = _submenuLock.HitTestFan(ConfigManager.CurrentConfig, num, num2, num4, num12,
									actionItem.InlineSubActions.Count, _selectedSubSectorIndex);
							else if (!_submenuLock.ContainsWheelSub(ConfigManager.CurrentConfig, num, num2, num4, num12, actionItem.InlineSubActions.Count, num5))
								num5 = -1;
						}

						// 安全守卫：在启用锁定时，若子项命中了未配置或禁用的槽位，清除命中，防止松手误触发
						if (lockEnabled && num5 >= 0)
						{
							ActionItem? effectiveSub = num5 < actionItem.InlineSubActions.Count ? actionItem.InlineSubActions[num5] : null;
							if (!IsInputChildConfigured(num4, num5, effectiveSub) || (!isFan &&
								!_submenuLock.ContainsWheelSub(ConfigManager.CurrentConfig, num, num2, num4, num12, actionItem.InlineSubActions.Count, num5)))
							{
								num5 = -1;
							}
							else if (!_submenuLock.IsLocked && num3 >= SubmenuLockTracker.GetSubmenuEntryDistance(
								ConfigManager.CurrentConfig, isFan, wheelRadius, fixedPopupExpansion))
							{
								_submenuLock.Lock(num4);
							}
						}
					}
				}
			}
		}
		if (_pinState.Enabled && _pinExpandedParent >= 0)
		{
			if (_pinExpandedParent == num4) flag2 = true;
			else _pinExpandedParent = -1;
		}
		// 音量"拖距调音"：音量加/减扇区越过子轮盘触发距离即接管为距离映射调音，屏蔽二级子轮盘
		if (_portalDepth < 2 && !_pinState.Enabled && ProcessVolumeAdjust(num3, num4, flag, num7))
		{
			_submenuLock.Reset();
			flag2 = false;
			num5 = -1;
		}
		if (ConfigManager.CurrentConfig.LockParentSectorOnSubmenu && flag2)
		{
			bool isFan = ConfigManager.CurrentConfig.SubmenuStyle == "Fan";
			_suppressPrimaryOnRelease = _submenuLock.IsLocked || num3 >= SubmenuLockTracker.GetSubmenuEntryDistance(
				ConfigManager.CurrentConfig, isFan, ConfigManager.CurrentConfig.WheelRadius, fixedPopupExpansion);
		}
		TrackReturnHover(currentPoint, num4, num5);
		QueueHighlightUpdate(num4, num5, flag, flag2, GetCurrentGestureVersion());
	}

	internal bool SelectActivationLayer(WheelProfile profile)
	{
		if (_activeActivation != null && ReferenceEquals(_activeActivation.Profile, profile))
		{
			return _activeActivation.TrySelectInitialLayer();
		}
		profile.ActiveLayerIndex = 0;
		profile.SyncRootPropertiesFromActiveLayer();
		return true;
	}

	private bool ShowRadialUI(Point center, WheelProfile profile, long gestureVersion, WheelFocusSession? focusSession = null)
	{
		// 阻断与时序守卫：在产生任何状态修改、窗口激活、轮盘展示等副作用前，必须确认会话有效
		if (_disposed || _mouseHook.IsPaused)
		{
			return false;
		}

		lock (_uiUpdateSync)
		{
			if (!_isGestureActive || gestureVersion != _gestureVersion)
			{
				return false;
			}

			if (focusSession != null)
			{
				if (focusSession.IsCancelled || !ReferenceEquals(focusSession, _currentWheelFocusSession))
				{
					return false;
				}
			}
		}

		profile.EnsureLayers();
		if (!SelectActivationLayer(profile)) return false;
		_activeProfile = profile;
		PrepareInputRoots(profile);
		if (ConfigManager.CurrentConfig.LockParentSectorOnSubmenu || CaptureReleaseLayer(profile)?.EffectiveMaxMenuDepth > 2)
		{
			_submenuLock.PrepareGeometry(ConfigManager.CurrentConfig, profile);
		}

		if (focusSession != null && !focusSession.IsCancelled && focusSession.TargetInfo.IsEligibleBackgroundTarget)
		{
			WheelFocusSwitcher.SwitchFocus(focusSession);
		}

		if (ProfileRequiresTaskbarPrefetch(profile))
		{
			try
			{
				WindowTaskbarHelper.Prefetch();
			}
			catch
			{
			}
		}

		RadialWindow? existingWindow;
		lock (_uiUpdateSync)
		{
			if (_disposed || !_isGestureActive || gestureVersion != _gestureVersion || (focusSession != null && focusSession.IsCancelled))
			{
				return false;
			}
			existingWindow = _radialWindow;
		}

		RadialWindow? createdWindow = existingWindow == null ? new RadialWindow(center, profile) : null;
		RadialWindow window;
		PluginInteractionSession interaction;
		lock (_uiUpdateSync)
		{
			if (_disposed || !_isGestureActive || gestureVersion != _gestureVersion || (focusSession != null && focusSession.IsCancelled))
			{
				createdWindow?.CloseFast();
				return false;
			}
			if (_radialWindow == null && createdWindow != null)
			{
				_radialWindow = createdWindow;
				createdWindow = null;
			}
			window = _radialWindow!;
			interaction = _interactionSession ??= new PluginInteractionSession(InteractionSource.NormalGesture, profile.ProcessName);
			interaction.Update(_selectedSectorIndex, _selectedSubSectorIndex, _lastShowSubTier, _lastEscapedState, preservePrimaryTarget: _pinState.Enabled);
		}
		createdWindow?.CloseFast();

		try
		{
			bool pinned = _pinState.Enabled;
			if (pinned) interaction.Update(-2, -1, false, false, preservePrimaryTarget: true);
			long revision = ConfigManager.ConfigurationRevision;
			window.ConfigurePinnedArrowSelection(pinned && _keyboardHook != null
				? slots => PublishPinnedArrows(window, gestureVersion, revision, slots) : null);
			window.EnableFixedGestureLayout();
			window.Present(center, profile, revision, gestureVersion, () =>
			{
				// Hit testing needs the revealed geometry; publish no initial angular hover first.
                lock (_uiUpdateSync)
                    if (_fixedSession is { } session && session.Version == gestureVersion)
                    {
                        window.UpdateFixedRings(session.Visibility, session.Hover);
                        session.Present();
                    }
				if (pinned) ApplyPinnedHoverAtPresentation(gestureVersion, ignoreWindowScale: true);
                else if (_fixedSession != null) ProcessMove(_lastMovePoint);
				PreparePortalRoot(window, profile, gestureVersion);
                interaction.Presented();
			}, pinned, pinned ? () => RefreshHoverAfterUiChange(_lastMovePoint, gestureVersion) : null);
			PrepareFixedSession(window, profile, gestureVersion);
			if (_pinState.Enabled)
			{
				BeginPinnedPresentation(gestureVersion);
			}
			lock (_uiUpdateSync)
			{
				if (_disposed || !_isGestureActive || gestureVersion != _gestureVersion || (focusSession != null && focusSession.IsCancelled) || !ReferenceEquals(_radialWindow, window))
				{
					window.Dismiss(gestureVersion);
					interaction.End("SupersededBeforePresentation");
					return false;
				}
			}

			Point actualCenter = window.ActualPhysicalCenter;
			if (Math.Abs(actualCenter.X - _startPoint.X) > 1.0 || Math.Abs(actualCenter.Y - _startPoint.Y) > 1.0)
			{
				_startPoint = actualCenter;
				var (newDpiX, newDpiY) = RadialWindow.GetMonitorDpiScale(_startPoint);
				if (newDpiX > 0.0 && newDpiY > 0.0)
				{
					_currentDpiScaleX = newDpiX;
					_currentDpiScaleY = newDpiY;
				}
				if (!_pinState.Enabled)
				{
					SetCursorPos((int)Math.Round(actualCenter.X), (int)Math.Round(actualCenter.Y));
					ProcessMove(actualCenter);
				}
			}
			else if (!_pinState.Enabled && (UsesFixedRings(profile) || ConfigManager.CurrentConfig.LockParentSectorOnSubmenu || CaptureReleaseLayer(profile)?.EffectiveMaxMenuDepth > 2))
			{
				// 首帧可能先于冻结几何准备到达；展示后按最新坐标补算一次。
				ProcessMove(_lastMovePoint);
			}
			return true;
		}
		catch
		{
			interaction.End("PresentationFailed");
			lock (_uiUpdateSync)
			{
				if (ReferenceEquals(_radialWindow, window))
				{
					_radialWindow = null;
				}
			}
			try
			{
				window.CloseFast();
			}
			catch
			{
			}
			throw;
		}
	}

	private void HideRadialUI()
	{
		RadialWindow? window;
		long presentationVersion;
		lock (_uiUpdateSync)
		{
			window = _radialWindow;
			presentationVersion = window?.PresentationVersion ?? -1;
		}
		if (window == null)
		{
			return;
		}
		try
		{
			window.Dismiss(presentationVersion);
		}
		catch
		{
		}
	}

	private void CloseGestureWindow(RadialWindow? gestureWindow, long presentationVersion)
	{
		if (gestureWindow == null)
		{
			return;
		}
		try
		{
			gestureWindow.Dismiss(presentationVersion);
		}
		catch
		{
		}
	}

	private int HitTestFanSubs(Point currentPoint, Point centerPoint, int parentIndex, int subCount)
	{
		if (parentIndex < 0 || subCount <= 0) return -1;

		double hitScaleX = (_currentDpiScaleX > 0.0) ? _currentDpiScaleX : 1.0;
		double hitScaleY = (_currentDpiScaleY > 0.0) ? _currentDpiScaleY : 1.0;
		double dx = (currentPoint.X - centerPoint.X) / hitScaleX;
		double dy = (currentPoint.Y - centerPoint.Y) / hitScaleY;
		double dist = Math.Sqrt(dx * dx + dy * dy);
		
		double outer = ConfigManager.CurrentConfig.WheelRadius;
		double inner = ConfigManager.CurrentConfig.InnerRadius;
		
		if (dist < inner + (outer - inner) * 0.40)
		{
			return -1;
		}

		int n = _activeProfile?.SectorCount ?? 8;
		double sectorSize = 360.0 / n;
		double midRad = parentIndex * sectorSize * (Math.PI / 180.0);
		
		int activeCount = Math.Min(RadialWindow.FanSubmenuSlotCount, subCount);
		if (activeCount == 1)
		{
			return 0;
		}

		double mouseAngle = Math.Atan2(dy, dx);
		
		int bestSub = 0;
		double bestAngleDiff = double.MaxValue;
		
		double ux = Math.Cos(midRad), uy = Math.Sin(midRad);
		double vx = -Math.Sin(midRad), vy = Math.Cos(midRad);
		double R = (inner + outer) / 2.0;

		for (int j = 0; j < activeCount; j++)
		{
			int slot = RadialWindow.GetFanSlotIndex(j, activeCount);
			var (du, dv) = RadialWindow.GetFanSubOffsetForShape(LegacyRingGeometry.SecondaryShape(ConfigManager.CurrentConfig), slot);
			
			double px = ux * (du * R) + vx * (dv * R);
			double py = uy * (du * R) + vy * (dv * R);
			
			double itemAngle = Math.Atan2(py, px);
			double diff = Math.Abs(NormalizeAngleRad(mouseAngle - itemAngle));

			// 防抖与当前子扇区粘滞保持：若当前项正是上一帧选中的子扇区，给予微量阻尼偏置，杜绝边缘处高频抖动跳变
			if (_selectedSubSectorIndex == j)
			{
				diff -= 0.08; // 约 4.5 度的防抖偏置
			}

			if (diff < bestAngleDiff)
			{
				bestAngleDiff = diff;
				bestSub = j;
			}
		}
		
		return bestSub;
	}

	private static double NormalizeAngleRad(double angle)
	{
		while (angle > Math.PI) angle -= 2.0 * Math.PI;
		while (angle < -Math.PI) angle += 2.0 * Math.PI;
		return angle;
	}

	private static double NormalizeAngleDeg(double angle)
	{
		while (angle > 180.0) angle -= 360.0;
		while (angle < -180.0) angle += 360.0;
		return angle;
	}


	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;

		if (_currentWheelFocusSession != null)
		{
			_currentWheelFocusSession.Cancel();
			_currentWheelFocusSession = null;
		}
		InvalidatePendingExecutionSession();

		CancelMouseReleaseDebounce();
		CancelLongPressTimer();
		RequestPortalStop();
		if (Application.Current?.Dispatcher.CheckAccess() == true) StopPortalRendering();
		else if (_portalRendering) DispatchUi(StopPortalRendering);
		_mouseHook.OnTriggerButtonDown -= Hook_OnTriggerButtonDown;
		_mouseHook.OnTriggerButtonUp -= Hook_OnTriggerButtonUp;
		_mouseHook.OnMouseMove -= Hook_OnMouseMove;
		_mouseHook.OnRawMouseButtonEvent -= Hook_OnRawMouseButton;
		_mouseHook.OnMouseWheel -= Hook_OnMouseWheel;
		_mouseHook.PinnedReleaseDrain -= _pinState.ConsumeMouseUp;
		ConfigManager.ConfigurationChanged -= PinnedConfigurationChanged;
		EndPinnedTracking();
		if (_keyboardHook != null)
		{
			_keyboardHook.OnKeyDown -= KeyboardHook_OnKeyDown;
			_keyboardHook.OnKeyUp -= KeyboardHook_OnKeyUp;
			_keyboardHook.PinnedReleaseDrain -= DrainPinnedKey;
			_keyboardHook.PinnedArrowPressed -= QueuePinnedArrow;
		}

		RadialWindow? window;
		lock (_uiUpdateSync)
		{
			window = _radialWindow;
            _radialWindow = null;
            ResetDeepNavigation(clearRoots: true);
            _submenuLock.Reset();
			_suppressPrimaryOnRelease = false;
			_isGestureActive = false;
			_highlightUpdateScheduled = false;
		}
		if (window != null)
		{
			try
			{
				if (window.Dispatcher.CheckAccess())
				{
					window.CloseFast();
				}
				else
				{
					window.Dispatcher.Invoke(window.CloseFast);
				}
			}
			catch
			{
			}
		}
	}

	private static bool ProfileRequiresTaskbarPrefetch(WheelProfile? profile)
	{
		if (profile == null) return false;
		if (ActionRequiresTaskbar(profile.CenterAction)) return true;
		if (profile.Actions != null)
		{
			for (int i = 0; i < profile.Actions.Count; i++)
			{
				if (ActionRequiresTaskbar(profile.Actions[i])) return true;
			}
		}
		if (profile.Layers != null)
		{
			for (int l = 0; l < profile.Layers.Count; l++)
			{
				var layer = profile.Layers[l];
				if (layer == null) continue;
				if (ActionRequiresTaskbar(layer.CenterAction)) return true;
				if (layer.Actions != null)
				{
					for (int i = 0; i < layer.Actions.Count; i++)
					{
						if (ActionRequiresTaskbar(layer.Actions[i])) return true;
					}
				}
			}
		}
		if (ConfigManager.CurrentConfig?.EnableGlobalInheritance == true && !string.Equals(profile.ProcessName, "Global", StringComparison.OrdinalIgnoreCase))
		{
			var globalProf = ConfigManager.GetGlobalProfile();
			if (globalProf != null && ProfileRequiresTaskbarPrefetch(globalProf)) return true;
		}
		return false;
	}

	private static bool ActionRequiresTaskbar(ActionItem? action)
	{
		if (action == null) return false;
		string type = action.Type ?? "";
		if (type.Equals("SwitchWindow", StringComparison.OrdinalIgnoreCase) ||
		    type.Equals("Taskbar", StringComparison.OrdinalIgnoreCase) ||
		    type.Equals("Tile", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		string param = action.Parameter ?? "";
		if (param.StartsWith("Taskbar", StringComparison.OrdinalIgnoreCase) ||
		    param.StartsWith("SwitchWindow", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		if (action.InlineSubActions != null)
		{
			for (int i = 0; i < action.InlineSubActions.Count; i++)
			{
				if (ActionRequiresTaskbar(action.InlineSubActions[i])) return true;
			}
		}
		return false;
	}
}
