using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;

namespace WinPieGestures;

internal static class SystemActions
{
	private static readonly HashSet<string> s_supportedAliases = new(StringComparer.OrdinalIgnoreCase)
	{
		"windowswitcher", "taskswitcher", "alttabsticky",
		"alttab", "switchwindow",
		"closewindow", "minimize", "maximize", "snapleft", "snapright",
		"taskview", "prevdesktop", "nextdesktop", "showdesktop", "fullscreen", "screenshot",
		"taskmanager", "explorer",
		"opensettings", "openstarpie", "starpie", "starpie控制台", "控制台",
		"settings",
		"controlpanel", "控制面板",
		"calculator", "rundialog", "windowssearch", "clipboardhistory",
		"lockworkstation", "锁定屏幕", "锁屏", "lock",
		"volumeup", "volumedown", "volumemute", "playpause", "nexttrack", "prevtrack", "stopmedia",
		"newtab", "closetab", "reopentab", "refresh", "hardrefresh", "zoomin", "zoomout", "zoomreset",
		"sleep", "睡眠", "休眠", "suspend",
		"restart", "重启", "reboot",
		"shutdown", "关机", "poweroff"
	};

	internal static bool IsSupportedPreset(string? presetName)
	{
		if (string.IsNullOrWhiteSpace(presetName))
		{
			return false;
		}
		string normalized = presetName.Trim().ToLowerInvariant();
		if (s_supportedAliases.Contains(normalized))
		{
			return true;
		}
		foreach (SystemPresetItem item in SlotViewModel.SystemPresetList)
		{
			if (string.Equals(item.Key, normalized, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	[DllImport("user32.dll")]
	internal static extern bool LockWorkStation();

	/// <summary>
	/// 执行系统功能预设。
	/// <para>
	/// <b>入参是稳定 ID 还是中文名？两者都收。</b>先 <c>ToLowerInvariant()</c> 再比对，
	/// 所以主力分支是一串英文小写 ID（<c>windowswitcher</c> / <c>alttab</c> / …），
	/// 它们与 <c>SlotViewModel.SystemPresetList</c> 的 <c>Key</c> 一一对应。
	/// </para>
	/// <para>
	/// <b>那几处中文 case 是历史数据兼容，不要把它们改掉、也不要以为它们该接 i18n</b>：
	/// 老版本往 <c>Action.Parameter</c> 里存的是中文显示名（「锁屏」「控制台」「文件秒搜」…），
	/// 用户升级后这些配置还在。中文 case 匹配的是<b>已存在配置文件里的历史字符串</b>，
	/// 属于数据而不是界面文案 —— 界面语言怎么切都不影响老配置里的那几个字。
	/// 拿「中文参与判断」的扫描结果挨个清理时，这几处要按可接受项排除。
	/// </para>
	/// </summary>
	internal static bool ExecuteSystem(string presetName, ModifierKeys triggerModifiers = ModifierKeys.None)
	{
		if (string.IsNullOrEmpty(presetName))
		{
			return false;
		}
		string text = presetName.Trim().ToLowerInvariant();

		switch (text)
		{
		case "windowswitcher":
		case "taskswitcher":
		case "alttabsticky":
			InputActions.ExecuteHotkey("Ctrl+Alt+Tab", false, triggerModifiers);
			return true;
		case "alttab":
		case "switchwindow":
			InputActions.ExecuteHotkey("Alt+Tab", false, triggerModifiers);
			return true;
		case "closewindow":
			InputActions.ExecuteHotkey("Alt+F4", false, triggerModifiers);
			return true;
		case "minimize":
			InputActions.ExecuteHotkey("Win+Down", false, triggerModifiers);
			return true;
		case "maximize":
			InputActions.ExecuteHotkey("Win+Up", false, triggerModifiers);
			return true;
		case "snapleft":
			InputActions.ExecuteHotkey("Win+Left", false, triggerModifiers);
			return true;
		case "snapright":
			InputActions.ExecuteHotkey("Win+Right", false, triggerModifiers);
			return true;
		case "taskview":
			InputActions.ExecuteHotkey("Win+Tab", false, triggerModifiers);
			return true;
		case "prevdesktop":
			InputActions.ExecuteHotkey("Win+Ctrl+Left", false, triggerModifiers);
			return true;
		case "nextdesktop":
			InputActions.ExecuteHotkey("Win+Ctrl+Right", false, triggerModifiers);
			return true;
		case "showdesktop":
			InputActions.ExecuteHotkey("Win+D", false, triggerModifiers);
			return true;
		case "fullscreen":
			InputActions.ExecuteHotkey("F11", false, triggerModifiers);
			return true;
		case "screenshot":
			InputActions.ExecuteHotkey("Win+Shift+S", false, triggerModifiers);
			return true;
		case "taskmanager":
		{
			LaunchWindowToggleResult tmResult = LaunchWindowToggle.TryToggle("taskmgr");
			if (tmResult == LaunchWindowToggleResult.NoWindow)
			{
				try
				{
					Process.Start(new ProcessStartInfo
					{
						FileName = "taskmgr.exe",
						UseShellExecute = true
					});
				}
				catch
				{
					InputActions.ExecuteHotkey("Ctrl+Shift+Esc", false, triggerModifiers);
				}
			}
			return true;
		}
		case "explorer":
			try
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = "explorer.exe",
					UseShellExecute = true
				});
			}
			catch
			{
				InputActions.ExecuteHotkey("Win+E", false, triggerModifiers);
			}
			return true;
		case "opensettings":
		case "openstarpie":
		case "starpie":
		case "starpie控制台":
		case "控制台":
			Application.Current?.Dispatcher?.BeginInvoke((Action)delegate
			{
				App.ShowSettingsWindow();
			});
			return true;
		case "settings":
		{
			LaunchWindowToggleResult setResult = LaunchWindowToggle.TryToggle("SystemSettings");
			if (setResult == LaunchWindowToggleResult.NoWindow)
			{
				try
				{
					Process.Start(new ProcessStartInfo
					{
						FileName = "ms-settings:",
						UseShellExecute = true
					});
				}
				catch
				{
					InputActions.ExecuteHotkey("Win+I", false, triggerModifiers);
				}
			}
			return true;
		}
		case "controlpanel":
		case "控制面板":
			try
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = "control.exe",
					UseShellExecute = true
				});
				return true;
			}
			catch (Exception ex)
			{
				AppLogger.LogWarn($"Failed to launch Control Panel (control.exe): {ex.Message}");
				return false;
			}
		case "calculator":
			AppLogger.LogInfo("Launching System Calculator");
			try
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = "calc.exe",
					UseShellExecute = true
				});
			}
			catch (Exception ex1)
			{
				AppLogger.LogWarn($"Direct calc.exe launch failed: {ex1.Message}. Attempting ms-calculator: URI...");
				try
				{
					Process.Start(new ProcessStartInfo
					{
						FileName = "ms-calculator:",
						UseShellExecute = true
					});
				}
				catch (Exception ex2)
				{
					AppLogger.LogError("Failed to launch calculator via ms-calculator: URI as well", ex2);
					InputActions.ExecuteHotkey("Win+R", false, triggerModifiers);
				}
			}
			return true;
		case "rundialog":
			InputActions.ExecuteHotkey("Win+R", false, triggerModifiers);
			return true;
		case "windowssearch":
			InputActions.ExecuteHotkey("Win+S", false, triggerModifiers);
			return true;
		case "clipboardhistory":
			InputActions.ExecuteHotkey("Win+V", false, triggerModifiers);
			return true;
		case "lockworkstation":
		case "锁定屏幕":
		case "锁屏":
		case "lock":
			LockWorkStation();
			return true;
		case "volumeup":
			InputActions.SimulateSingleKey(175, triggerModifiers);
			return true;
		case "volumedown":
			InputActions.SimulateSingleKey(174, triggerModifiers);
			return true;
		case "volumemute":
			InputActions.SimulateSingleKey(173, triggerModifiers);
			return true;
		case "playpause":
			InputActions.SimulateSingleKey(179, triggerModifiers);
			return true;
		case "nexttrack":
			InputActions.SimulateSingleKey(176, triggerModifiers);
			return true;
		case "prevtrack":
			InputActions.SimulateSingleKey(177, triggerModifiers);
			return true;
		case "stopmedia":
			InputActions.SimulateSingleKey(178, triggerModifiers);
			return true;
		case "newtab":
			InputActions.ExecuteHotkey("Ctrl+T", false, triggerModifiers);
			return true;
		case "closetab":
			InputActions.ExecuteHotkey("Ctrl+W", false, triggerModifiers);
			return true;
		case "reopentab":
			InputActions.ExecuteHotkey("Ctrl+Shift+T", false, triggerModifiers);
			return true;
		case "refresh":
			InputActions.ExecuteHotkey("F5", false, triggerModifiers);
			return true;
		case "hardrefresh":
			InputActions.ExecuteHotkey("Ctrl+F5", false, triggerModifiers);
			return true;
		case "zoomin":
			InputActions.ExecuteHotkey("Ctrl+Plus", false, triggerModifiers);
			return true;
		case "zoomout":
			InputActions.ExecuteHotkey("Ctrl+Minus", false, triggerModifiers);
			return true;
		case "zoomreset":
			InputActions.ExecuteHotkey("Ctrl+0", false, triggerModifiers);
			return true;
		case "sleep":
		case "睡眠":
		case "休眠":
		case "suspend":
			try
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = "rundll32.exe",
					Arguments = "powrprof.dll,SetSuspendState 0,1,0",
					UseShellExecute = true
				});
			}
			catch { }
			return true;
		case "restart":
		case "重启":
		case "reboot":
			try
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = "shutdown.exe",
					Arguments = "/r /t 0",
					UseShellExecute = true
				});
			}
			catch { }
			return true;
		case "shutdown":
		case "关机":
		case "poweroff":
			try
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = "shutdown.exe",
					Arguments = "/s /t 0",
					UseShellExecute = true
				});
			}
			catch { }
			return true;
		default:
			return false;
		}
	}
}
