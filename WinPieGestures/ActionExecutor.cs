using System.Threading.Channels;
using System.Windows;
using System.Windows.Input;

namespace WinPieGestures;

/// <summary>
/// 动作执行的目标上下文：携带会话目标 HWND、PID 与有效性校验回调。
/// 在后台执行线程真正消费动作前重新核验，防止因快速切换窗口把动作错发给前台旧窗口或无关程序。
/// </summary>
public sealed class ActionExecutionContext
{
	public nint TargetHwnd { get; }
	public uint TargetProcessId { get; }
	public string TargetProcessName { get; }
	public Func<bool>? IsValidCallback { get; }
	public Action? OnConsumed { get; }
	internal StarPie.Plugin.ActionContext? PluginTargetContext { get; }
	internal CancellationToken SessionCancellation { get; }
	private int _consumptionDeferred;
	internal bool IsConsumptionDeferred => Volatile.Read(ref _consumptionDeferred) != 0;
	internal void DeferConsumption() => Interlocked.Exchange(ref _consumptionDeferred, 1);

	public ActionExecutionContext(
		nint targetHwnd,
		uint targetProcessId,
		string? targetProcessName,
		Func<bool>? isValidCallback = null,
		Action? onConsumed = null)
		: this(targetHwnd, targetProcessId, targetProcessName, isValidCallback, onConsumed, null, default)
	{
	}

	internal ActionExecutionContext(nint targetHwnd, uint targetProcessId, string? targetProcessName,
		Func<bool>? isValidCallback, Action? onConsumed, StarPie.Plugin.ActionContext? pluginTargetContext,
		CancellationToken sessionCancellation)
	{
		TargetHwnd = targetHwnd;
		TargetProcessId = targetProcessId;
		TargetProcessName = string.IsNullOrWhiteSpace(targetProcessName) ? string.Empty : targetProcessName.Trim().ToLowerInvariant();
		IsValidCallback = isValidCallback;
		OnConsumed = onConsumed;
		PluginTargetContext = pluginTargetContext;
		SessionCancellation = sessionCancellation;
	}

	internal bool IsCurrent() => !SessionCancellation.IsCancellationRequested &&
		(IsValidCallback == null || IsValidCallback()) && (TargetHwnd == 0 ||
		(WheelFocusSwitcher.IsWindow(TargetHwnd) && WheelFocusSwitcher.IsWindowVisible(TargetHwnd) &&
		 WheelFocusSwitcher.GetForegroundWindowSafe() == TargetHwnd &&
		 (TargetProcessId == 0 || ActiveWindowHelper.GetWindowRealProcessId(TargetHwnd) == TargetProcessId)));
}

internal readonly struct ActionEnvelope
{
	public ActionItem Action { get; }
	public ActionExecutionContext? Context { get; }

	public string? LaunchMonitor { get; }
	public ModifierKeys TriggerModifiers { get; }

	internal static ActionEnvelope Snapshot(ActionItem action, ActionExecutionContext? context, Point? point,
		Func<Point?, string?>? lookupMonitor = null, ModifierKeys triggerModifiers = ModifierKeys.None)
	{
		var snapshot = action.Clone();
		return new ActionEnvelope(snapshot, context, LaunchMonitorPlacement.Capture(snapshot, point, lookupMonitor), triggerModifiers);
	}

	public ActionEnvelope(ActionItem action, ActionExecutionContext? context = null, string? launchMonitor = null)
		: this(action, context, launchMonitor, ModifierKeys.None)
	{
	}

	public ActionEnvelope(ActionItem action, ActionExecutionContext? context, string? launchMonitor, ModifierKeys triggerModifiers)
	{
		Action = action;
		Context = context;
		LaunchMonitor = launchMonitor;
		TriggerModifiers = triggerModifiers;
	}
}

public static class ActionExecutor
{
	#region 测试切缝 (Test Seams)
	internal static Action<ActionItem, ActionExecutionContext?>? ActionExecutionOverride { get; set; }
	// 前期测试工程通过反射设置此钩子；输入本身及其串行化锁由 InputActions 持有。
	internal static Action? ReleaseStuckModifiersOverride
	{
		get => InputActions.ReleaseStuckModifiersOverride;
		set => InputActions.ReleaseStuckModifiersOverride = value;
	}

	internal static void ResetTestSeams()
	{
		ActionExecutionOverride = null;
		NativeActionDispatcher.ExecutionOverride = null;
		ActionContextVariables.CaptureOverride = null;
		InputActions.ResetTestSeams();
	}
	#endregion

	private static readonly Channel<ActionEnvelope> s_actionChannel = Channel.CreateUnbounded<ActionEnvelope>(new UnboundedChannelOptions
	{
		SingleReader = true,
		SingleWriter = false
	});

	static ActionExecutor()
	{
		Thread worker = new Thread(ProcessActionQueue)
		{
			Name = "StarPie.ActionExecutor",
			IsBackground = true,
			Priority = ThreadPriority.AboveNormal
		};
		worker.Start();
	}

	public static void EnqueueAction(ActionItem action, ActionExecutionContext? context = null)
		=> EnqueueAction(action, context, ModifierKeys.None);

	internal static void EnqueueAction(ActionItem action, ActionExecutionContext? context, ModifierKeys triggerModifiers)
	{
		if (action != null)
			s_actionChannel.Writer.TryWrite(ActionEnvelope.Snapshot(action, context, null, null, triggerModifiers));
	}

	internal static void EnqueueActionAtPoint(ActionItem action, Point? physicalPoint, ActionExecutionContext? context = null)
		=> EnqueueActionAtPoint(action, physicalPoint, context, ModifierKeys.None);

	internal static void EnqueueActionAtPoint(ActionItem action, Point? physicalPoint, ActionExecutionContext? context, ModifierKeys triggerModifiers)
	{
		if (action == null) return;
		// A failed capture at release time must not bind to a later cursor position.
		var envelope = physicalPoint.HasValue ? ActionEnvelope.Snapshot(action, context, physicalPoint, null, triggerModifiers)
			: new ActionEnvelope(action.Clone(), context, null, triggerModifiers);
		s_actionChannel.Writer.TryWrite(envelope);
	}

	/// <summary>
	/// 设置页「测试」按钮的统一入口：把动作交给后台执行线程，而不是在 UI 线程上就地跑。
	/// <para>
	/// 两个理由缺一不可。① <see cref="Execute"/> 是同步的，而插件动作那条路上 <c>PluginInvoker</c>
	/// 用 <c>task.Wait(超时)</c> 等结果 —— 在 UI 线程上调它就等于让 UI 线程去等一个「要等 UI 线程
	/// 空出来才能完成」的任务。任何 <c>await Dispatcher.InvokeAsync(…)</c> 的插件（也就是要画窗口
	/// 的那一类）点「测试」必然耗满超时，用户看到「执行超时（3s）」，而同一个动作从轮盘上触发完全
	/// 正常。那是最容易被误判成「插件写坏了」的一种假故障。
	/// ② 走 <see cref="EnqueueAction"/> 之后，测试与真实手势跑的是同一条线程，日志里的线程名也因此
	/// 一致 —— 「测试通过」这才对得上「轮盘上也会通过」。
	/// </para>
	/// <para>
	/// 投出去的是 <see cref="ActionItem.Clone"/> 出来的快照而不是界面上那个活的实例：入队意味着执行
	/// 发生在稍后的另一条线程上，而那一刻用户可能已经在继续改这个动作了。
	/// </para>
	/// </summary>
	public static void ExecuteForTesting(ActionItem? action)
	{
		if (action == null)
		{
			return;
		}
		// EnqueueAction 内部已执行快照 Clone，此处避免重复克隆
		EnqueueAction(action);
	}

	private static void ProcessActionQueue()
	{
		var reader = s_actionChannel.Reader;
		while (true)
		{
			try
			{
				if (reader.WaitToReadAsync().AsTask().Result)
				{
					while (reader.TryRead(out ActionEnvelope envelope))
					{
						ProcessActionEnvelope(envelope);
					}
				}
			}
			catch
			{
			}
		}
	}

	internal static bool ProcessActionEnvelope(ActionEnvelope envelope)
	{
		ActionItem? action = envelope.Action;
		if (action == null)
		{
			return false;
		}

		if (envelope.Context != null)
		{
			ActionExecutionContext ctx = envelope.Context;
			bool targetValid = true;
			if (ctx.IsValidCallback != null && !ctx.IsValidCallback())
			{
				targetValid = false;
			}
			if (targetValid && ctx.TargetHwnd != IntPtr.Zero)
			{
				if (!WheelFocusSwitcher.IsWindow(ctx.TargetHwnd) || !WheelFocusSwitcher.IsWindowVisible(ctx.TargetHwnd))
				{
					targetValid = false;
				}
				else
				{
					nint fgHwnd = WheelFocusSwitcher.GetForegroundWindowSafe();
					if (fgHwnd != ctx.TargetHwnd)
					{
						targetValid = false;
					}
					else
					{
						uint currentPid = ActiveWindowHelper.GetWindowRealProcessId(ctx.TargetHwnd);
						if (ctx.TargetProcessId != 0 && currentPid != ctx.TargetProcessId)
						{
							targetValid = false;
						}
					}
				}
			}

			if (!targetValid)
			{
				AppLogger.LogWarn($"Action '{action.Name}' ({action.Type}) cancelled before execution: target window 0x{ctx.TargetHwnd:X} ({ctx.TargetProcessName}) is no longer foreground or PID changed.");
				ctx.OnConsumed?.Invoke();
				return false;
			}
		}

		try
		{
			if (ActionExecutionOverride != null)
			{
				ActionExecutionOverride(action, envelope.Context);
			}
			else
			{
				ExecuteCore(action, envelope.Context, envelope.LaunchMonitor, envelope.TriggerModifiers);
			}
			return true;
		}
		catch (Exception ex)
		{
			if (envelope.Context?.PluginTargetContext != null)
				AppLogger.LogError($"Input panel action execution failed ({ex.GetType().Name}).");
			else AppLogger.LogError($"Action execution threw: {action.Name}", ex);
			return false;
		}
		finally
		{
			if (envelope.Context?.IsConsumptionDeferred != true)
				envelope.Context?.OnConsumed?.Invoke();
		}
	}

	public static void Execute(ActionItem action)
	{
		ExecuteCore(action, null, LaunchMonitorPlacement.Capture(action, null), ModifierKeys.None);
	}

	private static void ExecuteCore(ActionItem action, ActionExecutionContext? context, string? monitor, ModifierKeys triggerModifiers)
	{
		if (action == null || action.IsWheelPortal)
		{
			return;
		}
		try
		{
			// 面板是会话控制请求，需要在 Dispatcher 实际显示时再次复核目标。
			if (action.Type == "ActionPanel")
			{
				ActionPanelManager.RequestShow(action.Parameter, context?.TargetHwnd, context?.TargetProcessId ?? 0,
					context == null ? null : context.IsCurrent);
				return;
			}
			bool privateInput = context?.PluginTargetContext != null;
			if (privateInput && !context!.IsCurrent()) return;
			AppLogger.LogInfo($"Executing action: Type='{action.Type}'");
			if (Plugins.LegacyQuickSearchBinding.Matches(action))
			{
				Plugins.LegacyQuickSearchBinding.Execute(context);
				return;
			}
			if (action.Type?.Trim() == "None") return;
			if (action.Type == StarPie.Plugin.PluginApi.ActionTypeName)
			{
				ExecutePluginActionItem(action, privateInput ? context : null);
				return;
			}

			var result = NativeActionDispatcher.Dispatch(action, monitor, privateInput, triggerModifiers, context?.TargetHwnd ?? 0);
			if (result == NativeActionResult.Completed) return;
			if (privateInput) throw new InvalidOperationException(result.ToString());
			ActionNotifications.Show(I18n.T("NativeActionFailed"), I18n.T(result == NativeActionResult.InvalidParameters
				? "NativeActionInvalid" : "NativeActionNotStarted"));
		}
		catch (Exception ex)
		{
			if (context?.PluginTargetContext != null)
			{
				// Exception text can echo typed values too; never retain it for panel input.
				AppLogger.LogError($"Input panel action failed ({ex.GetType().Name}).");
				throw;
			}
			AppLogger.LogError($"Action failed ({action.Type})", ex);
			ActionNotifications.Show(I18n.T("NativeActionFailed"), I18n.T("NativeActionNotStarted"));
		}
	}

	private static void ExecutePluginActionItem(ActionItem action, ActionExecutionContext? target = null)
	{
		Plugins.PluginExecuteOutcome outcome = Plugins.PluginHost.ExecutePluginAction(action, target);

		if (!outcome.Handled)
		{
			AppLogger.LogWarn($"Plugin action not handled: Name='{action.Name}', Ref='{action.PluginActionRef}'");
			return;
		}

		if (outcome.QueuedToBackground)
		{
			AppLogger.LogInfo($"Plugin action queued to background: {action.PluginActionRef}, Name='{action.Name}'");
			return;
		}

		if (outcome.Success)
		{
			AppLogger.LogInfo($"Plugin action succeeded: {action.PluginActionRef}");
			return;
		}

		AppLogger.LogWarn($"Plugin action failed: {action.PluginActionRef}, Reason='{outcome.Message}'");
		Plugins.PluginHost.NotifyActionFailure(action, outcome);
	}
}
