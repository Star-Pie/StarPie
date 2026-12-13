using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace WinPieGestures;

public static class ConfigManager
{
	private static readonly string AppDataFolder;

	private static readonly string ConfigPath;

	public static AppConfig CurrentConfig { get; internal set; }

	private static long _configurationRevision;

	/// <summary>
	/// 轮盘可见配置的单调修订号。设置页发生内存态修改时立即递增，保存/导入/重新加载时也递增，
	/// 供长期复用的 RadialWindow 判断是否需要重建视觉树。
	/// </summary>
	public static long ConfigurationRevision => Interlocked.Read(ref _configurationRevision);

	public static event Action? ConfigurationChanged;

	public static void MarkConfigurationChanged()
	{
		Interlocked.Increment(ref _configurationRevision);
		ProfileTriggerRouter.Publish(CurrentConfig);
		var listeners = ConfigurationChanged;
		if (listeners != null)
		{
			foreach (Action listener in listeners.GetInvocationList())
			{
				try { listener(); }
				catch { /* A subscriber must not prevent configuration publication. */ }
			}
		}
	}

	public static void SetGlobalPrimarySectorFontSize(WheelProfile? profile, double fontSize)
	{
		CurrentConfig.SectorFontSize = fontSize;
		if (profile?.Actions == null)
		{
			return;
		}
		// 全局字号操作让当前方案的主扇区重新继承；子动作和其他方案的独立定制仍保留。
		foreach (ActionItem? action in profile.Actions)
		{
			if (action != null)
			{
				action.CustomFontSize = null;
			}
		}
	}

	// 本次启动是否因配置文件损坏而回落到了默认配置。
	// 为 true 时必须禁止任何自动写盘，否则会把默认配置覆盖掉用户尚可恢复的损坏文件。
	public static bool IsFallbackConfig { get; private set; }

	private static string GetAppDataFolder()
	{
		string text = ApplicationDataPaths.Root;
		if (ApplicationDataPaths.IsPortable) return text;
		string text2 = Path.Combine(ApplicationDataPaths.LocalAppData, "WinPieGestures");
		if (!Directory.Exists(text) && Directory.Exists(text2))
		{
			try
			{
				Directory.CreateDirectory(text);
				string text3 = Path.Combine(text2, "config.json");
				string text4 = Path.Combine(text, "config.json");
				if (File.Exists(text3) && !File.Exists(text4))
				{
					File.Copy(text3, text4);
				}
			}
			catch
			{
			}
		}
		return text;
	}

	// 保留无法解析的配置文件现场，使用户有机会手工恢复，而不是被默认配置静默覆盖。
	private static void BackupCorruptConfig()
	{
		try
		{
			if (!File.Exists(ConfigPath))
			{
				return;
			}
			string destFileName = ConfigPath + ".corrupt." + DateTime.Now.ToString("yyyyMMddHHmmss");
			File.Copy(ConfigPath, destFileName, overwrite: true);
			AppLogger.LogInfo("Backed up unreadable config to '" + destFileName + "'");
		}
		catch (Exception ex)
		{
			AppLogger.LogError("Failed to back up unreadable config", ex);
		}
	}

	static ConfigManager()
	{
		AppDataFolder = GetAppDataFolder();
		ConfigPath = Path.Combine(AppDataFolder, "config.json");
		LoadConfig();
	}

	public static void LoadConfig()
	{
		try
		{
			if (!Directory.Exists(AppDataFolder))
			{
				Directory.CreateDirectory(AppDataFolder);
			}
			if (File.Exists(ConfigPath))
			{
				string json = File.ReadAllText(ConfigPath);
				bool hasLegacyBase64 = json.Contains("\"EmbeddedCustomIcons\"", StringComparison.OrdinalIgnoreCase) ||
				                       json.Contains("data:image/", StringComparison.OrdinalIgnoreCase);
				JsonSerializerOptions options = new JsonSerializerOptions
				{
					PropertyNameCaseInsensitive = true,
					AllowTrailingCommas = true,
					ReadCommentHandling = JsonCommentHandling.Skip
				};
				AppConfig? deserialized = JsonSerializer.Deserialize<AppConfig>(json, options);
				if (deserialized == null)
				{
					throw new JsonException("Deserialized configuration was null.");
				}
				IsFallbackConfig = false;
				CurrentConfig = deserialized;
				EnsureConfigHealth(CurrentConfig);
				AppLogger.LogInfo($"Loaded configuration from '{ConfigPath}'");
				if (hasLegacyBase64)
				{
					SaveConfig();
					AppLogger.LogInfo("Automatically purged legacy Base64 embedded data from config file.");
				}
			}
			else
			{
				IsFallbackConfig = false;
				CurrentConfig = CreateDefaultConfig();
				EnsureConfigHealth(CurrentConfig);
				SaveConfig(allowOverwriteFallback: true);
				AppLogger.LogInfo($"Created and saved default configuration at '{ConfigPath}'");
			}
			I18n.SetLanguage(CurrentConfig.Language);
			IconHelper.PinIconsForConfig(CurrentConfig);
			MarkConfigurationChanged();
			EnsureConfigsFolder();
			// 启动性能优化：自启同步完全移出启动关键路径，后台延迟 4 秒执行，消除开机时的阻塞
			if (!DisableAutoStartSync && !IsTestInstanceMode())
			{
				_ = System.Threading.Tasks.Task.Run(async () =>
				{
					try
					{
						await System.Threading.Tasks.Task.Delay(4000).ConfigureAwait(false);
						EnsureAutoStartRegistryUpToDate();
					}
					catch
					{
					}
				});
			}
		}
		catch (Exception ex)
		{
			AppLogger.LogError("Failed to load config from '" + ConfigPath + "', falling back to default configuration", ex);
			BackupCorruptConfig();
			IsFallbackConfig = true;
			CurrentConfig = CreateDefaultConfig();
			CurrentConfig.Plugins.PreloadOnStartup = false;
			EnsureConfigHealth(CurrentConfig);
			I18n.SetLanguage(CurrentConfig.Language);
			IconHelper.PinIconsForConfig(CurrentConfig);
			MarkConfigurationChanged();
		}
	}

	public static void EnsureConfigHealth(AppConfig currentConfig)
	{
		if (currentConfig == null) return;
		if (string.IsNullOrWhiteSpace(currentConfig.ActiveConfigProfileName))
		{
			currentConfig.ActiveConfigProfileName = "默认配置";
		}
		currentConfig.ProfileQuickSwitchDisplayMode = ProfilePresentation.NormalizeQuickSwitchDisplayMode(currentConfig.ProfileQuickSwitchDisplayMode);
		if (currentConfig.BlacklistedProcesses == null)
		{
			currentConfig.BlacklistedProcesses = new List<string> { "mstsc.exe", "paint.exe" };
		}
		if (currentConfig.BlacklistTriggerOverrides == null)
		{
			currentConfig.BlacklistTriggerOverrides = new Dictionary<string, TriggerConfig>(StringComparer.OrdinalIgnoreCase);
		}
		if (currentConfig.QuickSearchWidth < 480)
		{
			currentConfig.QuickSearchWidth = 740.0;
		}
		if (currentConfig.QuickSearchHeight < 320)
		{
			currentConfig.QuickSearchHeight = 530.0;
		}
		if (currentConfig.WhitelistedProcesses == null)
		{
			currentConfig.WhitelistedProcesses = new List<string>();
		}
		if (string.IsNullOrEmpty(currentConfig.IsolationMode))
		{
			currentConfig.IsolationMode = "Blacklist";
		}
		if (currentConfig.MouseReleaseDebounceMs <= 0)
		{
			currentConfig.MouseReleaseDebounceMs = 12;
		}
		currentConfig.MouseReleaseDebounceMs = Math.Clamp(currentConfig.MouseReleaseDebounceMs, 1, 100);
		currentConfig.Profiles ??= new List<WheelProfile>();
		if (currentConfig.Profiles.Count == 0)
		{
			currentConfig.Profiles.Add(new WheelProfile
			{
				ProcessName = "Global",
				SectorCount = 8,
				Actions = new List<ActionItem>()
			});
		}

		// 确保 Global 方案位于首位
		int globalIndex = currentConfig.Profiles.FindIndex((WheelProfile p) => string.Equals(p.ProcessName, "Global", StringComparison.OrdinalIgnoreCase));
		if (globalIndex < 0)
		{
			currentConfig.Profiles.Insert(0, new WheelProfile
			{
				ProcessName = "Global",
				SectorCount = 8,
				Actions = new List<ActionItem>()
			});
		}
		else if (globalIndex > 0)
		{
			var gp = currentConfig.Profiles[globalIndex];
			currentConfig.Profiles.RemoveAt(globalIndex);
			currentConfig.Profiles.Insert(0, gp);
		}

		foreach (WheelProfile profile in currentConfig.Profiles)
		{
			if (profile == null) continue;
			profile.EnsureLayers();
			if (profile.Actions != null)
			{
				foreach (ActionItem action in profile.Actions)
				{
					if (action != null && action.SubActions == null)
					{
						action.SubActions = new List<ActionItem>();
					}
				}
			}
			if (profile.Layers != null)
			{
				foreach (WheelLayer layer in profile.Layers)
				{
					if (layer.Actions != null)
					{
						foreach (ActionItem action in layer.Actions)
						{
							if (action != null && action.SubActions == null)
							{
								action.SubActions = new List<ActionItem>();
							}
						}
					}
				}
			}
			profile.SyncRootPropertiesFromActiveLayer();
		}

		// 自动自愈此前版本中因初始事件误改写的槽位动作（保留有效程序路径，但动作被误写为 Tile / 2L）
		foreach (WheelProfile profile in currentConfig.Profiles)
		{
			if (profile?.Actions == null) continue;
			foreach (ActionItem action in profile.Actions)
			{
				if (action == null) continue;

				// 这里的 Contains("平铺") 匹配的是<b>配置里已经存着的历史名字</b>，不是 UI 文案：
				// 老版本的平铺动作会把名字写成「平铺: 左半屏」这种形态（前缀由当时的代码硬编码生成），
				// 而这个迁移要做的是「认出那些名字、把它换成启动程序」。名字是数据，切语言不影响它。
				// 顺带说明：新配置里同一位置的前缀仍由 SettingsWindow 硬编码拼接，
				// 所以这条判断在本次 i18n 收口之后依然成立；等那处前缀也接了词条，
				// 这条迁移判断要跟着一起改（否则迁移会静默漏掉新配置）。
				if (action.Type == "Tile" && action.Parameter == "2L" &&
					!string.IsNullOrWhiteSpace(action.InheritAppIconPath) &&
					(action.InheritAppIconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
					 action.InheritAppIconPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
					 action.InheritAppIconPath.Contains("\\") || action.InheritAppIconPath.Contains("/")) &&
					(action.Name != null && action.Name.Contains("平铺")))
				{
					action.Type = "Launch";
					action.Parameter = action.InheritAppIconPath;
					try
					{
						string baseName = Path.GetFileNameWithoutExtension(action.InheritAppIconPath);
						if (!string.IsNullOrWhiteSpace(baseName))
						{
							action.Name = baseName;
						}
					}
					catch { }
				}
			}
			profile.SyncActiveLayerFromRootProperties();
		}

		// 先完成旧版 Tile → Launch 自愈，避免绕过 Launch 的历史禁用偏好。
		LegacyActionMigration.Upgrade(currentConfig);
		CleanLegacyActionBase64(currentConfig);
		EnsureTriggerHealth(currentConfig);
	}



	private static void CleanLegacyActionBase64(AppConfig? config)
	{
		if (config?.Profiles == null) return;
		foreach (var profile in config.Profiles)
		{
			if (profile == null) continue;
			CleanActionsBase64(profile.Actions);
			if (profile.Layers != null)
			{
				foreach (var layer in profile.Layers)
				{
					if (layer == null) continue;
					CleanActionsBase64(layer.Actions);
					if (layer.FixedRings != null) CleanActionsBase64(layer.FixedRings.StoredActions());
				}
			}
		}
	}

	private static void CleanActionsBase64(IEnumerable<ActionItem>? actions)
	{
		if (actions == null) return;
		foreach (var a in actions)
		{
			if (a == null) continue;
			if (!string.IsNullOrEmpty(a.CustomIconSvg) && (a.CustomIconSvg.StartsWith("data:image", StringComparison.OrdinalIgnoreCase) || a.CustomIconSvg.Length > 80000))
			{
				a.CustomIconSvg = string.Empty;
			}
			if (!string.IsNullOrEmpty(a.InheritAppIconPath) && a.InheritAppIconPath.StartsWith("data:image", StringComparison.OrdinalIgnoreCase))
			{
				a.InheritAppIconPath = string.Empty;
			}
			if (a.SubActions != null)
			{
				CleanActionsBase64(a.SubActions);
			}
		}
	}

	private static void WriteTextAtomically(string targetPath, string contents, string? backupPath = null)
	{
		ApplicationDataPaths.CheckPortableFile(targetPath);
		ApplicationDataPaths.CheckPortableFile(targetPath + ".tmp");
		if (backupPath != null) ApplicationDataPaths.CheckPortableFile(backupPath);
		string? directory = Path.GetDirectoryName(targetPath);
		if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
		{
			Directory.CreateDirectory(directory);
		}
		string tempPath = targetPath + ".tmp";
		File.WriteAllText(tempPath, contents);
		if (File.Exists(targetPath) && !string.IsNullOrEmpty(backupPath))
		{
			try
			{
				File.Replace(tempPath, targetPath, backupPath, ignoreMetadataErrors: true);
				return;
			}
			catch
			{
			}
		}
		File.Move(tempPath, targetPath, overwrite: true);
	}

	// 返回是否保存成功，调用方据此决定提示文案，避免无条件宣称“已保存”。
	public static bool SaveConfig() => SaveConfig(allowOverwriteFallback: false);

	internal static bool CommitProfileImport(AppConfig config, IReadOnlyList<WheelProfile> profiles)
	{
		if (!ReferenceEquals(CurrentConfig, config) || profiles.Count == 0) return false;
		config.Profiles.AddRange(profiles);
		bool committed = false;
		try
		{
			committed = SaveConfig();
			return committed;
		}
		finally
		{
			if (!committed)
			{
				foreach (var profile in profiles) config.Profiles.Remove(profile);
				MarkConfigurationChanged();
			}
		}
	}

	public static bool SaveConfig(bool allowOverwriteFallback)
	{
		// 配置即使因磁盘故障或降级保护跳过写盘，当前进程中的内存态也已经改变；
		// 先失效轮盘渲染缓存并同步内存图标锁定，确保下一次呼出展示最新状态。
		MarkConfigurationChanged();
		if (CurrentConfig != null)
		{
			if (CurrentConfig.Profiles != null)
			{
				foreach (var p in CurrentConfig.Profiles)
				{
					p?.SyncRootPropertiesFromActiveLayer();
				}
			}
			IconHelper.PinIconsForConfig(CurrentConfig);
		}

		if (IsFallbackConfig && !allowOverwriteFallback)
		{
			AppLogger.LogInfo("Skipped automatic SaveConfig because configuration is currently in fallback mode after a load error.");
			return false;
		}

		try
		{
			if (!Directory.Exists(AppDataFolder))
			{
				Directory.CreateDirectory(AppDataFolder);
			}
			JsonSerializerOptions options = new JsonSerializerOptions
			{
				WriteIndented = true
			};
			string contents = JsonSerializer.Serialize(CurrentConfig, options);
			// 原子写：先落临时文件再替换。直接 WriteAllText 一旦中途被中断（退出/崩溃/断电）
			// 会留下截断的 config.json，下次启动即被判为损坏并回落默认配置。
			WriteTextAtomically(ConfigPath, contents, ConfigPath + ".bak");
			IsFallbackConfig = false;

			// 同步保存至方案子目录对应的配置文件
			try
			{
				string? activeProfile = CurrentConfig?.ActiveConfigProfileName;
				if (!string.IsNullOrWhiteSpace(activeProfile) && !HasInvalidPathOrTraversal(activeProfile))
				{
					if (!Directory.Exists(ConfigsFolder))
					{
						Directory.CreateDirectory(ConfigsFolder);
					}
					string profilePath;
					if (TryResolveSavedConfigFile(activeProfile, out string existingPath, out _))
					{
						profilePath = existingPath;
					}
					else
					{
						string clean = CleanFileName(activeProfile);
						profilePath = !string.IsNullOrWhiteSpace(clean) && clean != "." && clean != ".."
							? Path.Combine(ConfigsFolder, $"{clean}.json")
							: string.Empty;
					}
					if (!string.IsNullOrEmpty(profilePath) && IsDirectChildJsonInConfigsFolder(profilePath))
					{
						WriteTextAtomically(profilePath, contents);
					}
				}
			}
			catch (Exception exSync)
			{
				AppLogger.LogError("Failed to mirror save profile config", exSync);
			}

			return true;
		}
		catch (Exception ex)
		{
			AppLogger.LogError("Failed to save config to file", ex);
			return false;
		}
	}

	public static WheelProfile GetProfileForProcess(string processName)
	{
		if (string.IsNullOrEmpty(processName))
		{
			return GetGlobalProfile();
		}
		string cleanProc = processName.Trim().ToLowerInvariant();
		string cleanBase = cleanProc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
			? cleanProc.Substring(0, cleanProc.Length - 4)
			: cleanProc;

		if (CurrentConfig?.Profiles != null)
		{
			// 1. 优先在所有非 Global 的专属方案中匹配绑定的程序情景
			foreach (WheelProfile profile in CurrentConfig.Profiles)
			{
				if (profile == null ||
					string.Equals(profile.ProcessName, "Global", StringComparison.OrdinalIgnoreCase) ||
					profile.ActivationTrigger != null)
				{
					continue;
				}

				if (IsProfileBoundToProcess(profile, cleanProc, cleanBase))
				{
					return profile;
				}
			}
		}

		// 2. 无专属方案匹配时兜底回落至 Global
		return GetGlobalProfile();
	}

	/// <summary>
	/// 判断指定配置方案是否绑定了给定的进程名。
	/// 若配置显式设置了 BoundProcesses，则严格以 BoundProcesses 为准；
	/// 若 BoundProcesses 为空（旧配置兼容），则回退匹配 ProcessName 与 DisplayName。
	/// </summary>
	public static bool IsProfileBoundToProcess(WheelProfile? profile, string? processName)
	{
		if (profile == null || string.IsNullOrWhiteSpace(processName))
		{
			return false;
		}

		if (string.Equals(profile.ProcessName, "Global", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		string cleanProc = processName.Trim().ToLowerInvariant();
		string cleanBase = cleanProc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
			? cleanProc.Substring(0, cleanProc.Length - 4)
			: cleanProc;

		return IsProfileBoundToProcess(profile, cleanProc, cleanBase);
	}

	internal static bool IsProfileBoundToProcess(WheelProfile profile, string cleanProc, string cleanBase)
	{
		if (profile == null || !profile.UseApplicationContext ||
			string.Equals(profile.ProcessName, "Global", StringComparison.OrdinalIgnoreCase)) return false;
		return ProfileProcessBindings.GetNames(profile).Contains(cleanBase);
	}

	public static WheelProfile GetGlobalProfile()
	{
		WheelProfile wheelProfile = CurrentConfig.Profiles.Find((WheelProfile p) => p.ProcessName.Equals("Global", StringComparison.OrdinalIgnoreCase));
		if (wheelProfile == null)
		{
			wheelProfile = new WheelProfile
			{
				ProcessName = "Global",
				SectorCount = 8,
				Actions = new List<ActionItem>()
			};
			CurrentConfig.Profiles.Insert(0, wheelProfile);
		}
		return wheelProfile;
	}

	public static AppConfig CreateDefaultConfig()
	{
		AppConfig obj = new AppConfig
		{
			NativeActionsMigrated = true,
			DragThreshold = 25.0,
			Plugins = new PluginsPreference { PreloadOnStartup = true }
		};
		LanguageCode language = I18n.ResolveLanguage(obj.Language);
		string Label(string key) => I18n.GetBuiltInString(key, language);
		WheelProfile item = new WheelProfile
		{
			ProcessName = "Global",
			SectorCount = 8,
			Actions = new List<ActionItem>
			{
				new ActionItem
				{
					Type = "Hotkey",
					Name = "复制",
					Parameter = "Ctrl+C",
					IconKey = "Copy",
					SubActions = new List<ActionItem>
					{
						new ActionItem { Type = "Hotkey", Name = "粘贴", Parameter = "Ctrl+V", IconKey = "Paste" },
						new ActionItem { Type = "Hotkey", Name = "剪切", Parameter = "Ctrl+X", IconKey = "Cut" },
						new ActionItem { Type = "Hotkey", Name = "全选", Parameter = "Ctrl+A", IconKey = "Folder" }
					}
				},
				new ActionItem
				{
					Type = "System",
					Name = "屏幕截图",
					Parameter = "Screenshot",
					IconKey = "Screenshot",
					SubActions = new List<ActionItem>
					{
						new ActionItem { Type = "Hotkey", Name = Label("DefaultWheelCopyWindowScreenshot"), Parameter = "Alt+PrintScreen", IconKey = "Copy" },
						new ActionItem { Type = "Hotkey", Name = Label("DefaultWheelSaveScreenshot"), Parameter = "Win+PrintScreen", IconKey = "Save" },
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_ClipboardHistory"), Parameter = "Win+V", IconKey = "ClipboardHistory" }
					}
				},
				new ActionItem
				{
					Type = "System",
					Name = "显示桌面",
					Parameter = "ShowDesktop",
					IconKey = "ShowDesktop",
					SubActions = new List<ActionItem>
					{
						new ActionItem { Type = "System", Name = "锁定电脑", Parameter = "Lock", IconKey = "Lock" },
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_Explorer"), Parameter = "Win+E", IconKey = "Explorer" },
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_Settings"), Parameter = "Win+I", IconKey = "Settings" }
					}
				},
				new ActionItem
				{
					Type = "System",
					Name = "多任务视图",
					Parameter = "TaskView",
					IconKey = "Camera",
					SubActions = new List<ActionItem>
					{
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_PrevDesktop"), Parameter = "Win+Ctrl+Left", IconKey = "PrevDesktop" },
						new ActionItem { Type = "Hotkey", Name = Label("DefaultWheelNewDesktop"), Parameter = "Win+Ctrl+D", IconKey = "NewTab" },
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_NextDesktop"), Parameter = "Win+Ctrl+Right", IconKey = "NextDesktop" }
					}
				},
				new ActionItem
				{
					Type = "Hotkey",
					Name = "常用工具",
					Parameter = "Ctrl+V",
					IconKey = "Paste",
					SubActions = new List<ActionItem>
					{
						new ActionItem { Type = "System", Name = "任务管理器", Parameter = "TaskManager", IconKey = "Terminal" },
						new ActionItem { Type = "System", Name = "计算器", Parameter = "Calculator", IconKey = "Code" },
						new ActionItem { Type = "Launch", Name = "记事本", Parameter = "notepad.exe", IconKey = "Code" }
					}
				},
				new ActionItem
				{
					Type = "System",
					Name = "音量减",
					Parameter = "VolumeDown",
					IconKey = "VolumeDown",
					SubActions = new List<ActionItem>
					{
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_VolumeMute"), Parameter = "VolumeMute", IconKey = "VolumeMute" },
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_PrevTrack"), Parameter = "PrevTrack", IconKey = "PrevTrack" },
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_PlayPause"), Parameter = "MediaPlayPause", IconKey = "PlayPause" }
					}
				},
				new ActionItem
				{
					Type = "WebUrl",
					Name = "浏览器",
					Parameter = "https://www.google.com",
					IconKey = "Browser",
					SubActions = new List<ActionItem>
					{
						new ActionItem { Type = "Launch", Name = "Google Chrome", Parameter = "chrome.exe", IconKey = "Chrome" },
						new ActionItem { Type = "Launch", Name = "Microsoft Edge", Parameter = "msedge.exe", IconKey = "Edge" },
						new ActionItem { Type = "Hotkey", Name = "新建标签页", Parameter = "Ctrl+T", IconKey = "NewTab" }
					}
				},
				new ActionItem
				{
					Type = "System",
					Name = "音量增",
					Parameter = "VolumeUp",
					IconKey = "VolumeUp",
					SubActions = new List<ActionItem>
					{
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_PlayPause"), Parameter = "MediaPlayPause", IconKey = "PlayPause" },
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_NextTrack"), Parameter = "NextTrack", IconKey = "NextTrack" },
						new ActionItem { Type = "Hotkey", Name = Label("SysPresetName_VolumeMute"), Parameter = "VolumeMute", IconKey = "VolumeMute" }
					}
				}
			}
		};
		item.EnsureLayers();
		obj.Profiles.Add(item);
		return obj;
	}

	public static bool ExportConfig(string targetFilePath)
	{
		try
		{
			if (CurrentConfig != null)
			{
				if (CurrentConfig.Profiles != null)
				{
					foreach (var p in CurrentConfig.Profiles)
					{
						p?.SyncRootPropertiesFromActiveLayer();
					}
				}
			}
			JsonSerializerOptions options = new JsonSerializerOptions
			{
				WriteIndented = true
			};
			string contents = JsonSerializer.Serialize(CurrentConfig, options);
			File.WriteAllText(targetFilePath, contents);
			return true;
		}
		catch (Exception ex)
		{
			AppLogger.LogError("Failed to export config to '" + targetFilePath + "'", ex);
			return false;
		}
	}

	public static bool ImportConfig(string sourceFilePath)
	{
		try
		{
			if (!File.Exists(sourceFilePath))
			{
				return false;
			}
			JsonSerializerOptions options = new JsonSerializerOptions
			{
				PropertyNameCaseInsensitive = true,
				AllowTrailingCommas = true,
				ReadCommentHandling = JsonCommentHandling.Skip
			};
			AppConfig? appConfig = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(sourceFilePath), options);
			if (appConfig != null)
			{
				EnsureConfigHealth(appConfig);
				AppConfig? previousConfig = CurrentConfig;
				CurrentConfig = appConfig;
				if (!SaveConfig(allowOverwriteFallback: true))
				{
					CurrentConfig = previousConfig!;
					MarkConfigurationChanged();
					return false;
				}
				I18n.SetLanguage(CurrentConfig.Language);
				return true;
			}
		}
		catch (Exception ex)
		{
			AppLogger.LogError("Failed to import config from '" + sourceFilePath + "'", ex);
		}
		return false;
	}

	public static string ConfigsFolder => Path.Combine(AppDataFolder, "Configs");

	private static bool HasInvalidPathOrTraversal(string? profileName)
	{
		if (string.IsNullOrWhiteSpace(profileName)) return true;
		if (profileName.IndexOf('\0') >= 0 ||
			profileName.IndexOf(Path.DirectorySeparatorChar) >= 0 ||
			profileName.IndexOf(Path.AltDirectorySeparatorChar) >= 0 ||
			profileName.IndexOf(Path.VolumeSeparatorChar) >= 0)
		{
			return true;
		}
		string trimmed = profileName.Trim();
		return trimmed == "." || trimmed == "..";
	}

	private static bool IsDirectChildJsonInConfigsFolder(string filePath)
	{
		try
		{
			if (string.IsNullOrWhiteSpace(filePath)) return false;
			string fullConfigsDir = Path.GetFullPath(ConfigsFolder)
				.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			string fullFilePath = Path.GetFullPath(filePath);
			string? parentDir = Path.GetDirectoryName(fullFilePath)?
				.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			return string.Equals(parentDir, fullConfigsDir, StringComparison.OrdinalIgnoreCase) &&
				string.Equals(Path.GetExtension(fullFilePath), ".json", StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	private static List<(string FilePath, string Stem)> EnumerateSavedConfigFiles()
	{
		var entries = new List<(string FilePath, string Stem)>();
		if (!Directory.Exists(ConfigsFolder))
		{
			return entries;
		}
		foreach (string file in Directory.GetFiles(ConfigsFolder, "*.json"))
		{
			if (!IsDirectChildJsonInConfigsFolder(file)) continue;
			string stem = Path.GetFileNameWithoutExtension(file);
			if (string.IsNullOrWhiteSpace(stem)) continue;
			string trimmed = stem.Trim();
			if (trimmed == "." || trimmed == "..") continue;
			entries.Add((file, stem));
		}
		return entries;
	}

	private static bool TryResolveSavedConfigFile(string? profileName, out string resolvedFilePath, out string resolvedStem)
	{
		resolvedFilePath = string.Empty;
		resolvedStem = string.Empty;
		if (HasInvalidPathOrTraversal(profileName) || !Directory.Exists(ConfigsFolder))
		{
			return false;
		}

		List<(string FilePath, string Stem)> entries = EnumerateSavedConfigFiles();
		if (entries.Count == 0)
		{
			return false;
		}

		string target = profileName!;
		foreach (var entry in entries)
		{
			if (string.Equals(entry.Stem, target, StringComparison.Ordinal))
			{
				resolvedFilePath = entry.FilePath;
				resolvedStem = entry.Stem;
				return true;
			}
		}

		foreach (var entry in entries)
		{
			if (string.Equals(entry.Stem, target, StringComparison.OrdinalIgnoreCase))
			{
				resolvedFilePath = entry.FilePath;
				resolvedStem = entry.Stem;
				return true;
			}
		}

		string trimmed = target.Trim();
		foreach (var entry in entries)
		{
			if (string.Equals(entry.Stem.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
			{
				resolvedFilePath = entry.FilePath;
				resolvedStem = entry.Stem;
				return true;
			}
		}

		string clean = CleanFileName(target);
		if (!string.IsNullOrWhiteSpace(clean) && clean != "." && clean != "..")
		{
			foreach (var entry in entries)
			{
				if (string.Equals(entry.Stem, clean, StringComparison.OrdinalIgnoreCase))
				{
					resolvedFilePath = entry.FilePath;
					resolvedStem = entry.Stem;
					return true;
				}
			}
			foreach (var entry in entries)
			{
				if (string.Equals(CleanFileName(entry.Stem), clean, StringComparison.OrdinalIgnoreCase))
				{
					resolvedFilePath = entry.FilePath;
					resolvedStem = entry.Stem;
					return true;
				}
			}
		}

		return false;
	}

	private static bool MatchesConfigName(string? candidateName, string rawInput, string resolvedStem)
	{
		if (string.IsNullOrWhiteSpace(candidateName)) return false;
		string cleanCandidate = CleanFileName(candidateName);
		string cleanRaw = CleanFileName(rawInput);
		string cleanStem = CleanFileName(resolvedStem);
		return string.Equals(candidateName, resolvedStem, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(candidateName, rawInput, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(candidateName.Trim(), resolvedStem.Trim(), StringComparison.OrdinalIgnoreCase) ||
			(!string.IsNullOrWhiteSpace(cleanCandidate) &&
			 (string.Equals(cleanCandidate, cleanStem, StringComparison.OrdinalIgnoreCase) ||
			  string.Equals(cleanCandidate, cleanRaw, StringComparison.OrdinalIgnoreCase)));
	}

	private static bool IsActiveProfileMatch(string rawInput, string resolvedStem, string resolvedFilePath)
	{
		string? activeName = CurrentConfig?.ActiveConfigProfileName;
		if (string.IsNullOrWhiteSpace(activeName)) return false;
		if (TryResolveSavedConfigFile(activeName, out string activeFile, out _))
		{
			return string.Equals(activeFile, resolvedFilePath, StringComparison.OrdinalIgnoreCase);
		}
		return MatchesConfigName(activeName, rawInput, resolvedStem);
	}

	public static void EnsureConfigsFolder()
	{
		try
		{
			if (!Directory.Exists(ConfigsFolder))
			{
				Directory.CreateDirectory(ConfigsFolder);
			}

			if (IsFallbackConfig)
			{
				return;
			}

			string activeName = CurrentConfig?.ActiveConfigProfileName ?? "默认配置";
			if (string.IsNullOrWhiteSpace(activeName) || HasInvalidPathOrTraversal(activeName))
			{
				activeName = "默认配置";
				if (CurrentConfig != null)
				{
					CurrentConfig.ActiveConfigProfileName = activeName;
				}
			}

			if (TryResolveSavedConfigFile(activeName, out _, out _))
			{
				return;
			}

			string clean = CleanFileName(activeName);
			if (string.IsNullOrWhiteSpace(clean) || clean == "." || clean == "..") clean = "默认配置";

			string activeFile = Path.Combine(ConfigsFolder, $"{clean}.json");
			if (IsDirectChildJsonInConfigsFolder(activeFile) && !File.Exists(activeFile))
			{
				if (CurrentConfig != null)
				{
					JsonSerializerOptions options = new JsonSerializerOptions { WriteIndented = true };
					WriteTextAtomically(activeFile, JsonSerializer.Serialize(CurrentConfig, options));
				}
				else if (File.Exists(ConfigPath))
				{
					File.Copy(ConfigPath, activeFile, overwrite: true);
				}
			}
		}
		catch (Exception ex)
		{
			AppLogger.LogError("Failed to ensure configs folder", ex);
		}
	}

	public static List<string> GetSavedConfigNames()
	{
		EnsureConfigsFolder();
		List<string> list = new List<string>();
		try
		{
			foreach (var entry in EnumerateSavedConfigFiles())
			{
				list.Add(entry.Stem);
			}
		}
		catch (Exception ex)
		{
			AppLogger.LogError("Failed to list saved configs", ex);
		}

		if (list.Count == 0)
		{
			list.Add("默认配置");
		}
		list.Sort(StringComparer.OrdinalIgnoreCase);
		return list;
	}

	public static bool SaveConfigAs(string newProfileName)
	{
		if (HasInvalidPathOrTraversal(newProfileName)) return false;
		string cleanName = CleanFileName(newProfileName);
		if (string.IsNullOrWhiteSpace(cleanName) || cleanName == "." || cleanName == "..") return false;

		EnsureConfigsFolder();
		string? previousProfileName = CurrentConfig?.ActiveConfigProfileName;
		if (CurrentConfig != null)
		{
			CurrentConfig.ActiveConfigProfileName = cleanName;
		}

		string targetFile = Path.Combine(ConfigsFolder, $"{cleanName}.json");
		if (!IsDirectChildJsonInConfigsFolder(targetFile))
		{
			if (CurrentConfig != null && previousProfileName != null)
			{
				CurrentConfig.ActiveConfigProfileName = previousProfileName;
			}
			return false;
		}
		try
		{
			JsonSerializerOptions options = new JsonSerializerOptions { WriteIndented = true };
			string json = JsonSerializer.Serialize(CurrentConfig, options);
			WriteTextAtomically(targetFile, json);
			if (!SaveConfig(allowOverwriteFallback: true))
			{
				if (CurrentConfig != null && previousProfileName != null)
				{
					CurrentConfig.ActiveConfigProfileName = previousProfileName;
				}
				return false;
			}
			MarkConfigurationChanged();
			return true;
		}
		catch (Exception ex)
		{
			if (CurrentConfig != null && previousProfileName != null)
			{
				CurrentConfig.ActiveConfigProfileName = previousProfileName;
			}
			AppLogger.LogError($"Failed to save config as '{cleanName}'", ex);
			return false;
		}
	}

	public static bool SwitchToConfig(string profileName) => SwitchToConfigCore(profileName, ensureConfigsFolder: true);

	private static bool SwitchToConfigCore(string profileName, bool ensureConfigsFolder)
	{
		if (string.IsNullOrWhiteSpace(profileName)) return false;
		if (ensureConfigsFolder)
		{
			EnsureConfigsFolder();
		}
		if (!TryResolveSavedConfigFile(profileName, out string targetFile, out string resolvedStem))
		{
			return false;
		}

		try
		{
			JsonSerializerOptions options = new JsonSerializerOptions
			{
				PropertyNameCaseInsensitive = true,
				AllowTrailingCommas = true,
				ReadCommentHandling = JsonCommentHandling.Skip
			};
			AppConfig? loaded = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(targetFile), options);
			if (loaded != null)
			{
				loaded.ActiveConfigProfileName = resolvedStem;
				EnsureConfigHealth(loaded);
				AppConfig? previousConfig = CurrentConfig;
				CurrentConfig = loaded;
				if (!SaveConfig(allowOverwriteFallback: true))
				{
					CurrentConfig = previousConfig!;
					MarkConfigurationChanged();
					return false;
				}
				I18n.SetLanguage(CurrentConfig.Language);
				MarkConfigurationChanged();
				return true;
			}
		}
		catch (Exception ex)
		{
			AppLogger.LogError($"Failed to switch to config '{profileName}'", ex);
		}
		return false;
	}

	public static bool RenameSavedConfig(string oldName, string newName)
	{
		if (string.IsNullOrWhiteSpace(oldName) || HasInvalidPathOrTraversal(newName)) return false;
		string cleanNew = CleanFileName(newName);
		if (string.IsNullOrWhiteSpace(cleanNew) || cleanNew == "." || cleanNew == "..") return false;

		EnsureConfigsFolder();
		if (!TryResolveSavedConfigFile(oldName, out string oldFile, out string oldStem))
		{
			return false;
		}
		if (string.Equals(oldStem, cleanNew, StringComparison.Ordinal)) return true;

		string newFile = Path.Combine(ConfigsFolder, $"{cleanNew}.json");
		if (!IsDirectChildJsonInConfigsFolder(newFile)) return false;
		bool sameTargetPath = string.Equals(oldFile, newFile, StringComparison.OrdinalIgnoreCase);
		if (!sameTargetPath && File.Exists(newFile)) return false;

		try
		{
			bool wasActive = IsActiveProfileMatch(oldName, oldStem, oldFile);
			if (!sameTargetPath || !string.Equals(oldFile, newFile, StringComparison.Ordinal))
			{
				File.Move(oldFile, newFile);
			}
			if (wasActive && CurrentConfig != null)
			{
				CurrentConfig.ActiveConfigProfileName = cleanNew;
				if (!SaveConfig(allowOverwriteFallback: true))
				{
					return false;
				}
			}
			return true;
		}
		catch (Exception ex)
		{
			AppLogger.LogError($"Failed to rename config '{oldStem}' to '{cleanNew}'", ex);
			return false;
		}
	}

	private static bool CanLoadSavedConfig(string filePath)
	{
		try
		{
			JsonSerializerOptions options = new JsonSerializerOptions
			{
				PropertyNameCaseInsensitive = true,
				AllowTrailingCommas = true,
				ReadCommentHandling = JsonCommentHandling.Skip
			};
			return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(filePath), options) != null;
		}
		catch
		{
			return false;
		}
	}

	public static bool DeleteSavedConfig(string profileName, out string fallbackName)
	{
		fallbackName = "";
		if (string.IsNullOrWhiteSpace(profileName)) return false;
		if (!TryResolveSavedConfigFile(profileName, out string targetFile, out string deletedStem))
		{
			return false;
		}

		List<(string FilePath, string Stem)> allBefore = EnumerateSavedConfigFiles();
		if (allBefore.Count <= 1) return false;

		bool wasActive = IsActiveProfileMatch(profileName, deletedStem, targetFile);
		string cleanProfile = CleanFileName(profileName);
		string cleanStem = CleanFileName(deletedStem);

		var remaining = allBefore
			.Where(e => !string.Equals(e.FilePath, targetFile, StringComparison.OrdinalIgnoreCase))
			.OrderBy(e => e.Stem, StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (remaining.Count == 0) return false;

		string? chosenFallback = null;
		if (wasActive)
		{
			var preferred = remaining
				.Where(e =>
					!string.Equals(e.Stem, profileName, StringComparison.OrdinalIgnoreCase) &&
					!string.Equals(e.Stem, deletedStem, StringComparison.OrdinalIgnoreCase) &&
					(string.IsNullOrWhiteSpace(cleanProfile) || !string.Equals(e.Stem, cleanProfile, StringComparison.OrdinalIgnoreCase)) &&
					(string.IsNullOrWhiteSpace(cleanStem) || !string.Equals(e.Stem, cleanStem, StringComparison.OrdinalIgnoreCase)))
				.ToList();
			var chosen = preferred.FirstOrDefault(e => CanLoadSavedConfig(e.FilePath));
			if (string.IsNullOrEmpty(chosen.Stem))
			{
				chosen = remaining.FirstOrDefault(e => CanLoadSavedConfig(e.FilePath));
			}
			chosenFallback = chosen.Stem;
			if (string.IsNullOrEmpty(chosenFallback))
			{
				return false;
			}
		}

		try
		{
			File.Delete(targetFile);
			if (File.Exists(targetFile))
			{
				AppLogger.LogError($"Deleted config file still exists on disk: '{targetFile}'", new IOException("File remains after delete."));
				return false;
			}

			if (wasActive)
			{
				if (!SwitchToConfigCore(chosenFallback!, ensureConfigsFolder: false))
				{
					fallbackName = "";
					return false;
				}
				fallbackName = CurrentConfig?.ActiveConfigProfileName ?? chosenFallback!;
			}
			else
			{
				fallbackName = CurrentConfig?.ActiveConfigProfileName ?? "默认配置";
			}
			return true;
		}
		catch (Exception ex)
		{
			AppLogger.LogError($"Failed to delete config '{deletedStem}'", ex);
			fallbackName = "";
			return false;
		}
	}

	public static bool ImportExternalConfig(string externalFilePath, string? preferredName, out string importedName)
	{
		importedName = "";
		if (!File.Exists(externalFilePath)) return false;
		try
		{
			return ImportExternalConfigJson(File.ReadAllText(externalFilePath),
				preferredName ?? Path.GetFileNameWithoutExtension(externalFilePath), out importedName);
		}
		catch (Exception ex) { AppLogger.LogError("Failed to read imported configuration", ex); return false; }
	}

	public static bool ImportExternalConfigJson(string json, string? preferredName, out string importedName)
	{
		importedName = "";
		string? createdFile = null;

		try
		{
			JsonSerializerOptions options = new JsonSerializerOptions
			{
				PropertyNameCaseInsensitive = true,
				AllowTrailingCommas = true,
				ReadCommentHandling = JsonCommentHandling.Skip
			};
			AppConfig? loaded = JsonSerializer.Deserialize<AppConfig>(json, options);
			if (loaded == null) return false;

			EnsureConfigsFolder();
			string baseName = !string.IsNullOrWhiteSpace(preferredName) ? preferredName : "Imported";
			baseName = CleanFileName(baseName);
			if (string.IsNullOrWhiteSpace(baseName)) baseName = "导入方案";

			string targetName = baseName;
			int counter = 1;
			while (File.Exists(Path.Combine(ConfigsFolder, $"{targetName}.json")))
			{
				targetName = $"{baseName} ({counter++})";
			}

			loaded.ActiveConfigProfileName = targetName;
			EnsureConfigHealth(loaded);

			string targetFile = Path.Combine(ConfigsFolder, $"{targetName}.json");
			createdFile = targetFile;
			JsonSerializerOptions saveOpts = new JsonSerializerOptions { WriteIndented = true };
			WriteTextAtomically(targetFile, JsonSerializer.Serialize(loaded, saveOpts));

			AppConfig previous = CurrentConfig;
			CurrentConfig = loaded;
			if (!SaveConfig(allowOverwriteFallback: true))
			{
				CurrentConfig = previous;
				MarkConfigurationChanged();
				File.Delete(targetFile);
				return false;
			}
			// Persistence is committed at this point. A presentation subscriber must
			// not turn a successful import into a resource rollback.
			try { I18n.SetLanguage(CurrentConfig.Language); }
			catch (Exception presentation) { AppLogger.LogError("Failed to refresh imported configuration language", presentation); }
			MarkConfigurationChanged();
			importedName = targetName;
			return true;
		}
		catch (Exception ex)
		{
			AppLogger.LogError("Failed to import external configuration", ex);
			if (createdFile != null) { try { File.Delete(createdFile); } catch (Exception cleanup) { AppLogger.LogError("Failed to roll back imported configuration", cleanup); } }
			return false;
		}
	}

	public static bool ExportConfigToFile(string profileName, string targetFilePath)
	{
		try
		{
			if (HasInvalidPathOrTraversal(profileName)) return false;
			EnsureConfigsFolder();
			if (TryResolveSavedConfigFile(profileName, out string profileFile, out string resolvedStem) &&
				!IsActiveProfileMatch(profileName, resolvedStem, profileFile))
			{
				File.Copy(profileFile, targetFilePath, overwrite: true);
				return true;
			}
			return ExportConfig(targetFilePath);
		}
		catch (Exception ex)
		{
			AppLogger.LogError($"Failed to export config '{profileName}' to '{targetFilePath}'", ex);
			return false;
		}
	}

	public static string GetConfigJsonForExport(string profileName)
	{
		if (!HasInvalidPathOrTraversal(profileName) &&
			TryResolveSavedConfigFile(profileName, out string profileFile, out string resolvedStem) &&
			!IsActiveProfileMatch(profileName, resolvedStem, profileFile))
		{
			return File.ReadAllText(profileFile);
		}
		if (CurrentConfig?.Profiles != null)
		{
			foreach (var profile in CurrentConfig.Profiles) profile?.SyncRootPropertiesFromActiveLayer();
		}
		return JsonSerializer.Serialize(CurrentConfig, new JsonSerializerOptions { WriteIndented = true });
	}

	public static string CleanFileName(string fileName)
	{
		if (string.IsNullOrWhiteSpace(fileName)) return "";
		char[] invalid = Path.GetInvalidFileNameChars();
		return new string(fileName.Where(c => !invalid.Contains(c)).ToArray()).Trim();
	}

	public static void ResetToDefault(string? profileName = null)
	{
		string name = !string.IsNullOrWhiteSpace(profileName) ? profileName : (CurrentConfig?.ActiveConfigProfileName ?? "默认配置");
		string clean = CleanFileName(name);
		if (string.IsNullOrWhiteSpace(clean)) clean = "默认配置";

		AppConfig defaultConf = CreateDefaultConfig();
		defaultConf.ActiveConfigProfileName = clean;
		EnsureConfigHealth(defaultConf);
		CurrentConfig = defaultConf;
		I18n.SetLanguage(CurrentConfig.Language);
		SaveConfig(allowOverwriteFallback: true);
		MarkConfigurationChanged();
	}

	private static void EnsureTriggerHealth(AppConfig? config)
	{
		if (config == null) return;
		if (config.Trigger != null &&
		    string.Equals(config.Trigger.MouseButton, "LeftButton", StringComparison.OrdinalIgnoreCase) &&
		    !config.Trigger.RequireCtrl && !config.Trigger.RequireShift &&
		    !config.Trigger.RequireAlt && !config.Trigger.RequireWin)
		{
			// 若配置了单独鼠标左键作为唤醒键，确保长按呼出开关开启，使长按可稳定唤醒轮盘，单机保持原生点击
			config.LongPressTrigger = true;
		}

		// 冲突防护：若开启了独立鼠标手势，且手势按键与主轮盘触发键冲突，自动调整手势按键为 MiddleButton（或避免同键硬拦截）
		string wheelBtn = config.Trigger?.MouseButton ?? config.TriggerButton ?? "RightButton";
		if (config.GestureEnabled && string.Equals(wheelBtn, config.GestureTriggerButton, StringComparison.OrdinalIgnoreCase))
		{
			config.GestureTriggerButton = string.Equals(wheelBtn, "MiddleButton", StringComparison.OrdinalIgnoreCase) ? "XButton1" : "MiddleButton";
		}
	}

	public static bool IsElevated()
	{
		try
		{
			using WindowsIdentity identity = WindowsIdentity.GetCurrent();
			WindowsPrincipal principal = new WindowsPrincipal(identity);
			return principal.IsInRole(WindowsBuiltInRole.Administrator);
		}
		catch
		{
			return false;
		}
	}

	private static readonly Lazy<AutoStartRegistration> AutoStartBackend = new(() =>
	{
		using var identity = WindowsIdentity.GetCurrent();
		return new AutoStartRegistration(new WindowsAutoStartSystem(),
			Environment.ProcessPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "StarPie.exe"),
			identity.User?.Value ?? throw new InvalidOperationException("Current user SID unavailable."));
	});

	public static bool IsAutoStartEnabled()
	{
		return IsRegistryAutoStartEnabled() || (CurrentConfig?.AutoStartAsAdmin == true && IsAdminTaskAutoStartEnabled());
	}

	public static bool IsRegistryAutoStartEnabled()
	{
		try
		{
			var values = new WindowsAutoStartSystem().ReadRunValues();
			return values.ContainsKey("StarPie") || values.ContainsKey("WinPieGestures");
		}
		catch { return false; }
	}

	public static bool IsAdminTaskAutoStartEnabled()
	{
		// Compatibility for older callers; settings interactions use the asynchronous state API.
		try { return GetAutoStartStateAsync().ConfigureAwait(false).GetAwaiter().GetResult().AdminTaskEnabled; }
		catch { return false; }
	}

	public static System.Threading.Tasks.Task<AutoStartState> GetAutoStartStateAsync(CancellationToken cancellationToken = default)
	{
		if (DisableAutoStartSync || IsTestInstanceMode())
		{
			return System.Threading.Tasks.Task.FromResult(new AutoStartState(false, false, true));
		}
		return AutoStartBackend.Value.ReadStateAsync(cancellationToken);
	}

	public static async System.Threading.Tasks.Task<AutoStartChangeResult> SetAutoStartAsync(bool enable, bool asAdmin = false, CancellationToken cancellationToken = default)
	{
		if (DisableAutoStartSync || IsTestInstanceMode())
		{
			return new AutoStartChangeResult(AutoStartChangeStatus.Suppressed, new AutoStartState(false, false, true));
		}
		var result = await AutoStartBackend.Value.ChangeAsync(enable, asAdmin, cancellationToken: cancellationToken).ConfigureAwait(false);
		if (result.IsSuccess && CurrentConfig != null)
		{
			CurrentConfig.AutoStartAsAdmin = asAdmin;
			SaveConfig();
		}
		return result;
	}

	public static async System.Threading.Tasks.Task<AutoStartChangeResult> RepairAutoStartAsync(CancellationToken cancellationToken = default)
	{
		if (DisableAutoStartSync || IsTestInstanceMode())
		{
			return new AutoStartChangeResult(AutoStartChangeStatus.Suppressed, new AutoStartState(false, false, true));
		}
		var result = await AutoStartBackend.Value.ChangeAsync(true, CurrentConfig?.AutoStartAsAdmin == true, repairOnly: true, cancellationToken: cancellationToken).ConfigureAwait(false);
		if (result.IsSuccess && CurrentConfig != null)
		{
			CurrentConfig.AutoStartAsAdmin = result.State.AdminTaskEnabled;
			SaveConfig();
		}
		return result;
	}

	public static void SetAutoStart(bool enable, bool asAdmin = false)
	{
		// Preserve the old signature without blocking the Dispatcher on UAC or task scheduling.
		_ = SetAutoStartAsync(enable, asAdmin).ContinueWith(task =>
		{
			if (task.IsFaulted) { AppLogger.LogError("Failed to change startup registration", task.Exception!); }
			else if (!task.Result.IsSuccess) { AppLogger.LogWarn($"Startup registration status: {task.Result.Status}"); }
		}, System.Threading.Tasks.TaskScheduler.Default);
	}

	/// <summary>显式禁用开机自启同步，用于测试环境与沙箱运行</summary>
	public static bool DisableAutoStartSync { get; set; }

	/// <summary>检测当前进程是否运行在测试实例、自检或多开模式下</summary>
	public static bool IsTestInstanceMode()
	{
		try
		{
			string cmdLine = Environment.CommandLine ?? string.Empty;
			if (cmdLine.Contains("--test-instance", StringComparison.OrdinalIgnoreCase) ||
			    cmdLine.Contains("--plugin-selftest", StringComparison.OrdinalIgnoreCase) ||
			    cmdLine.Contains("--allow-multiple", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}

			string[] args = Environment.GetCommandLineArgs();
			return args.Any(a =>
				string.Equals(a, "--test-instance", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a, "--plugin-selftest", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a, "--allow-multiple", StringComparison.OrdinalIgnoreCase));
		}
		catch
		{
			return false;
		}
	}

	public static void EnsureAutoStartRegistryUpToDate()
	{
		// Startup/configuration reads are side-effect free. Explicit user repair uses RepairAutoStartAsync.
	}
}
