using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace WinPieGestures;

internal static class LaunchActions
{
	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(nint hWnd);

	[DllImport("user32.dll")]
	private static extern bool ShowWindow(nint hWnd, int nCmdShow);

	[DllImport("user32.dll")]
	private static extern bool IsIconic(nint hWnd);

	[DllImport("user32.dll")]
	private static extern bool BringWindowToTop(nint hWnd);

	public static bool TryToggleProcessWindow(string processOrExePath)
	{
		LaunchWindowToggleResult result = LaunchWindowToggle.TryToggle(processOrExePath);
		return result is LaunchWindowToggleResult.Minimized or LaunchWindowToggleResult.Activated;
	}

	public static bool TryToggleFolderWindow(string folderPath)
	{
		if (string.IsNullOrWhiteSpace(folderPath))
		{
			return false;
		}
		string b = folderPath.Trim().Trim('"').TrimEnd('\\', '/');
		try
		{
			Type typeFromProgID = Type.GetTypeFromProgID("Shell.Application");
			if (typeFromProgID != null)
			{
				dynamic val = Activator.CreateInstance(typeFromProgID);
				if (val != null)
				{
					dynamic val2 = val.Windows();
					int num = val2.Count;
					nint foregroundWindow = WindowActions.GetForegroundWindow();
					for (int i = 0; i < num; i++)
					{
						try
						{
							dynamic val3 = val2.Item(i);
							if (!((val3 != null) ? true : false))
							{
								continue;
							}
							string text = val3.LocationURL?.ToString() ?? "";
							if (string.IsNullOrEmpty(text) || !text.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) || !string.Equals(Uri.UnescapeDataString(new Uri(text).LocalPath).TrimEnd('\\', '/'), b, StringComparison.OrdinalIgnoreCase))
							{
								continue;
							}
							nint num2 = (nint)val3.HWND;
							if (num2 == IntPtr.Zero)
							{
								continue;
							}
							if (num2 == foregroundWindow && !IsIconic(num2))
							{
								ShowWindow(num2, 6);
							}
							else
							{
								if (IsIconic(num2))
								{
									ShowWindow(num2, 9);
								}
								else
								{
									ShowWindow(num2, 5);
								}
								SetForegroundWindow(num2);
								BringWindowToTop(num2);
							}
							return true;
						}
						catch
						{
						}
					}
				}
			}
		}
		catch
		{
		}
		return false;
	}

	public static string? FindBrowserExecutable(string browserName)
	{
		string exeName = browserName.ToLowerInvariant() switch
		{
			"chrome" => "chrome.exe",
			"edge" => "msedge.exe",
			"firefox" => "firefox.exe",
			_ => browserName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? browserName : (browserName + ".exe")
		};

		try
		{
			string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName;
			using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(subKey))
			{
				if (key?.GetValue(null) is string hklmPath && File.Exists(hklmPath))
				{
					return hklmPath;
				}
			}
			using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKey))
			{
				if (key?.GetValue(null) is string hkcuPath && File.Exists(hkcuPath))
				{
					return hkcuPath;
				}
			}
		}
		catch
		{
		}

		try
		{
			string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
			string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
			string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

			List<string> candidatePaths = new List<string>();
			if (browserName.Equals("Chrome", StringComparison.OrdinalIgnoreCase))
			{
				candidatePaths.Add(Path.Combine(progFiles, @"Google\Chrome\Application\chrome.exe"));
				candidatePaths.Add(Path.Combine(progFilesX86, @"Google\Chrome\Application\chrome.exe"));
				candidatePaths.Add(Path.Combine(localAppData, @"Google\Chrome\Application\chrome.exe"));
			}
			else if (browserName.Equals("Edge", StringComparison.OrdinalIgnoreCase))
			{
				candidatePaths.Add(Path.Combine(progFilesX86, @"Microsoft\Edge\Application\msedge.exe"));
				candidatePaths.Add(Path.Combine(progFiles, @"Microsoft\Edge\Application\msedge.exe"));
			}
			else if (browserName.Equals("Firefox", StringComparison.OrdinalIgnoreCase))
			{
				candidatePaths.Add(Path.Combine(progFiles, @"Mozilla Firefox\firefox.exe"));
				candidatePaths.Add(Path.Combine(progFilesX86, @"Mozilla Firefox\firefox.exe"));
			}

			foreach (string path in candidatePaths)
			{
				if (File.Exists(path))
				{
					return path;
				}
			}
		}
		catch
		{
		}

		return null;
	}

	internal static void ExecuteWebUrl(string url, string? browserChoice, string? customBrowserPath, bool privateResult = false)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			return;
		}
		string target = url.Trim();
		if (!target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
		    !target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
		    !target.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase))
		{
			target = "https://" + target;
		}

		string browser = browserChoice?.Trim() ?? "Default";
		AppLogger.LogInfo(privateResult ? "Opening confirmed private web result." :
			$"Executing WebUrl: URL='{target}', Browser='{browser}', CustomPath='{customBrowserPath}'");

		try
		{
			if (browser.Equals("Chrome", StringComparison.OrdinalIgnoreCase))
			{
				string? chromeExe = FindBrowserExecutable("Chrome");
				Process.Start(new ProcessStartInfo
				{
					FileName = !string.IsNullOrEmpty(chromeExe) ? chromeExe : "chrome.exe",
					Arguments = $"\"{target}\"",
					UseShellExecute = true
				});
			}
			else if (browser.Equals("Edge", StringComparison.OrdinalIgnoreCase))
			{
				string? edgeExe = FindBrowserExecutable("Edge");
				if (!string.IsNullOrEmpty(edgeExe))
				{
					Process.Start(new ProcessStartInfo
					{
						FileName = edgeExe,
						Arguments = $"\"{target}\"",
						UseShellExecute = true
					});
				}
				else
				{
					Process.Start(new ProcessStartInfo
					{
						FileName = "microsoft-edge:" + target,
						UseShellExecute = true
					});
				}
			}
			else if (browser.Equals("Firefox", StringComparison.OrdinalIgnoreCase))
			{
				string? firefoxExe = FindBrowserExecutable("Firefox");
				Process.Start(new ProcessStartInfo
				{
					FileName = !string.IsNullOrEmpty(firefoxExe) ? firefoxExe : "firefox.exe",
					Arguments = $"\"{target}\"",
					UseShellExecute = true
				});
			}
			else if (browser.Equals("Custom", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(customBrowserPath) && File.Exists(customBrowserPath))
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = customBrowserPath,
					Arguments = $"\"{target}\"",
					UseShellExecute = true
				});
			}
			else
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = target,
					UseShellExecute = true
				});
			}
		}
		catch (Exception ex)
		{
			// QR/login payloads must not enter logs; the caller presents a localized failure.
			if (privateResult) throw new InvalidOperationException($"Web result opening failed ({ex.GetType().Name}).");
			AppLogger.LogError($"Failed to open WebUrl '{target}' with browser '{browser}'", ex);
			try
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = target,
					UseShellExecute = true
				});
			}
			catch (Exception ex2)
			{
				MessageBox.Show("无法打开目标网址: " + ex2.Message, "StarPie", MessageBoxButton.OK, MessageBoxImage.Warning);
			}
		}
	}

	internal static void ExecuteFolder(string folderPath)
	{
		if (string.IsNullOrWhiteSpace(folderPath))
		{
			return;
		}
		string text = Environment.ExpandEnvironmentVariables(folderPath.Trim().Trim('"'));
		AppLogger.LogInfo($"Executing OpenFolder: '{text}'");
		try
		{
			if (text.StartsWith("::{", StringComparison.OrdinalIgnoreCase) || text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = "explorer.exe",
					Arguments = text,
					UseShellExecute = true
				});
				return;
			}
			if (Directory.Exists(text))
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = "explorer.exe",
					Arguments = "\"" + text + "\"",
					UseShellExecute = true
				});
			}
			else if (File.Exists(text))
			{
				Process.Start(new ProcessStartInfo
				{
					FileName = "explorer.exe",
					Arguments = "/select,\"" + text + "\"",
					UseShellExecute = true
				});
			}
			else
			{
				try
				{
					string? root = System.IO.Path.GetPathRoot(text);
					if (!string.IsNullOrEmpty(root) && !Directory.Exists(root))
					{
						AppLogger.LogWarn($"Target drive '{root}' for path '{text}' is not available on this machine.");
						Application.Current?.Dispatcher.BeginInvoke(() =>
						{
							try
							{
								MessageBox.Show($"无法打开目标路径 '{folderPath}'：\n当前计算机上找不到指定的驱动器或磁盘分区（{root}）。", "StarPie - 路径不可用", MessageBoxButton.OK, MessageBoxImage.Warning);
							}
							catch { }
						});
						return;
					}
				}
				catch { }

				Process.Start(new ProcessStartInfo
				{
					FileName = text,
					UseShellExecute = true
				});
			}
		}
		catch (Exception ex)
		{
			AppLogger.LogError($"Failed to open folder '{folderPath}'", ex);
			Application.Current?.Dispatcher.BeginInvoke(() =>
			{
				try
				{
					MessageBox.Show("无法打开文件夹 '" + folderPath + "':\n" + ex.Message, "StarPie", MessageBoxButton.OK, MessageBoxImage.Exclamation);
				}
				catch { }
			});
		}
	}

    internal static bool StartProcessWithPostActivation(ProcessStartInfo startInfo)
    {
        Process? proc = Process.Start(startInfo);
        if (proc != null)
        {
            Task.Run(delegate
            {
                try
                {
                    using (proc)
                    {
                        for (int i = 0; i < 40; i++)
                        {
                            proc.Refresh();
                            if (proc.HasExited) break;
                            if (proc.MainWindowHandle != IntPtr.Zero) break;
                            Thread.Sleep(50);
                        }
                        if (!proc.HasExited && proc.MainWindowHandle != IntPtr.Zero)
                        {
                            Thread.Sleep(150);
                            WindowTaskbarHelper.ActivateWindow(proc.MainWindowHandle);
                        }
                    }
                }
                catch
                {
                }
            });
        }
        return true;
    }

    internal static bool ExecuteLaunchWithMode(
        string path,
        string arguments,
        StarPie.Plugin.ProcessLaunchMode mode,
        Func<string, LaunchWindowToggleResult>? toggleExisting = null,
        Func<ProcessStartInfo, StarPie.Plugin.ProcessLaunchMode, bool>? launchProcess = null, string? targetMonitor = null,
        Func<ProcessStartInfo, string, bool>? launchOnMonitor = null)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (string.IsNullOrWhiteSpace(path)) return false;

        string file = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        AppLogger.LogInfo($"Executing Launch: Mode={mode}");

        // HTTP(S) 目标既不能按 exe 名去切换已有窗口，也不能因为含 '!' 或缺 .exe 后缀被推断成打包应用 appId。
        bool isHttpUrl = IsHttpUrlTarget(file);
        bool appId = !isHttpUrl && (file.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase) ||
            (file.Contains('!') && !file.Contains(":\\") && !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)));
        if (appId && mode == StarPie.Plugin.ProcessLaunchMode.Administrator)
            throw new NotSupportedException("Packaged application activation does not support administrator launch.");
        if (appId)
        {
            arguments = file.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase) ? file : "shell:AppsFolder\\" + file;
            file = "explorer.exe";
            var uwpStartInfo = new ProcessStartInfo
            {
                FileName = file,
                Arguments = arguments ?? "",
                WorkingDirectory = "",
                UseShellExecute = true,
            };
            if (launchProcess != null)
                return launchProcess(uwpStartInfo, mode);

            return ProcessLaunchExecutor.Start(uwpStartInfo, mode,
                (f, args, dir, show) => ProcessLaunchExecutor.TryLaunchUnelevatedViaExplorer(f, args, dir, show),
                StartProcessWithPostActivation);
        }

        string exeName = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
        bool isShellOrSpecial = ProcessWindowSelector.IsSpecialProgram(exeName);
        bool followMonitor = LaunchMonitorPlacement.CanTrack(targetMonitor, file, mode, isShellOrSpecial || isHttpUrl);

        // 仅在 Default 与 StandardUser 且无参数且非特殊程序时优先进行已有窗口切换
        if (!followMonitor && !isHttpUrl && mode != StarPie.Plugin.ProcessLaunchMode.Administrator && !isShellOrSpecial && string.IsNullOrWhiteSpace(arguments))
        {
            var toggleFunc = toggleExisting ?? (p => LaunchWindowToggle.TryToggle(p));
            LaunchWindowToggleResult toggleResult = toggleFunc(file);
            switch (toggleResult)
            {
                case LaunchWindowToggleResult.Minimized:
                    AppLogger.LogInfo($"Minimized active window for existing process '{file}'");
                    return true;
                case LaunchWindowToggleResult.Activated:
                    AppLogger.LogInfo($"Activated window for existing process '{file}'");
                    return true;
                case LaunchWindowToggleResult.ActivationFailed:
                    AppLogger.LogWarn($"Existing window for '{file}' was found but activation failed; aborting launch to avoid duplicate instances");
                    return false;
                case LaunchWindowToggleResult.NoWindow:
                    break;
            }
        }

        string workDir = "";
        try
        {
            if (File.Exists(file))
            {
                string? dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    workDir = dir;
            }
            else if (Directory.Exists(file))
            {
                workDir = file;
            }
        }
        catch
        {
        }

        var processStartInfo = new ProcessStartInfo
        {
            FileName = file,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = workDir,
            UseShellExecute = true,
        };

        if (followMonitor)
            return (launchOnMonitor ?? LaunchMonitorPlacement.StartWithPlacement)(processStartInfo, targetMonitor!);

        if (launchProcess != null)
            return launchProcess(processStartInfo, mode);

        bool started = ProcessLaunchExecutor.Start(processStartInfo, mode,
            (f, args, dir, show) => ProcessLaunchExecutor.TryLaunchUnelevatedViaExplorer(f, args, dir, show),
            StartProcessWithPostActivation);

        if (!started && mode == StarPie.Plugin.ProcessLaunchMode.StandardUser)
        {
            AppLogger.LogWarn($"Standard user launch failed for '{file}'; no fallback to elevated Process.Start");
        }
        return started;
    }

    /// <summary>HTTP(S) 地址直接交给启动后端，不参与已有窗口切换或打包应用推断。</summary>
    private static bool IsHttpUrlTarget(string value) =>
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    internal static void ExecuteLaunch(
        string path,
        string arguments,
        bool runAsStandardUser = false,
        Func<string, LaunchWindowToggleResult>? toggleExisting = null,
        Func<ProcessStartInfo, StarPie.Plugin.ProcessLaunchMode, bool>? launchProcess = null, string? targetMonitor = null)
    {
        bool ok = ExecuteLaunchWithMode(
            path,
            arguments,
            runAsStandardUser ? StarPie.Plugin.ProcessLaunchMode.StandardUser : StarPie.Plugin.ProcessLaunchMode.Default,
            toggleExisting,
            launchProcess, targetMonitor);
        if (!ok)
        {
            throw new InvalidOperationException($"Launch execution failed for '{path}'");
        }
    }

	/// <summary>Runs a command in the selected terminal (cmd / PowerShell / WSL), with or without a window.</summary>
	internal static bool ExecuteCommand(string command, string? terminal) =>
        ExecuteCommandWithMode(command, StarPie.Plugin.ProcessLaunchMode.Default, terminal);

    internal static bool ExecuteCommandWithMode(string command, StarPie.Plugin.ProcessLaunchMode mode, string? terminal)
	{
		if (string.IsNullOrWhiteSpace(command))
		{
			return false;
		}
		string term = string.IsNullOrEmpty(terminal) ? "cmd" : terminal.Trim().ToLowerInvariant();
		bool hidden = term.EndsWith("_hidden", StringComparison.OrdinalIgnoreCase);
		string shell = hidden ? term.Substring(0, term.Length - "_hidden".Length) : term;
		// Escape embedded quotes for the cmd/PowerShell wrappers ("" is the escape inside Windows quoting)
		string quoted = command.Replace("\"", "\"\"");
		AppLogger.LogInfo($"Executing Command: Shell='{shell}', Hidden={hidden}");
		try
		{
			switch (shell)
			{
			case "powershell":
				// Visible: keep the window open (-NoExit). Hidden: run to completion.
				return ProcessLaunchExecutor.Start(new ProcessStartInfo("powershell.exe", (hidden ? "-NoProfile -Command \"" : "-NoProfile -NoExit -Command \"") + quoted + "\"")
				{
					UseShellExecute = false,
					CreateNoWindow = hidden
				}, mode);
			case "wsl":
				// WSL receives the raw command after "--"; no extra quoting needed
				return ProcessLaunchExecutor.Start(new ProcessStartInfo("wsl.exe", "-- " + command)
				{
					UseShellExecute = false,
					CreateNoWindow = hidden
				}, mode);
			default:
				// Visible: keep the window open (/k). Hidden: /c so no lingering process.
				return ProcessLaunchExecutor.Start(new ProcessStartInfo("cmd.exe", (hidden ? "/c \"" : "/k \"") + quoted + "\"")
				{
					UseShellExecute = false,
					CreateNoWindow = hidden
				}, mode);
			}
		}
		catch (Exception ex)
		{
			AppLogger.LogError($"Command failed ({ex.GetType().Name})");
			return false;
		}
	}
}
