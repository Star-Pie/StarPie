using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Win32;

namespace WinPieGestures;

internal static class ShellActions
{
	[DllImport("shell32.dll", CharSet = CharSet.Auto)]
	private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

	[DllImport("user32.dll", ExactSpelling = true)]
	private static extern nint GetAncestor(nint hwnd, uint gaFlags);

	[DllImport("user32.dll", CharSet = CharSet.Auto)]
	private static extern int GetClassName(nint hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

	private static bool IsDesktopWindow(nint hwnd)
	{
		if (hwnd == IntPtr.Zero) return false;
		var sb = new System.Text.StringBuilder(64);
		if (GetClassName(hwnd, sb, sb.Capacity) <= 0) return false;
		string cls = sb.ToString();
		return cls is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32";
	}

	internal static void ExecuteShellTool(string verb) => ExecuteShellToolCore(verb, StarPie.Plugin.ProcessLaunchMode.Default);

	internal static bool ExecuteShellToolWithMode(string verb, StarPie.Plugin.ProcessLaunchMode mode)
	{
		if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
		if (string.IsNullOrWhiteSpace(verb)) return false;
		if (mode != StarPie.Plugin.ProcessLaunchMode.Default && !SupportsShellToolLaunchMode(verb.Trim()))
			throw new NotSupportedException($"Shell tool '{verb}' does not support an explicit process launch mode.");
		ExecuteShellToolCore(verb, mode);
		return true;
	}

	internal static bool SupportsShellToolLaunchMode(string verb) => verb is
		"VSCode.Open" or "vscode_open" or "Git.BashHere" or "git_bash_here" or
		"Windows.Terminal" or "windows_terminal" or "Windows.CmdHere" or "cmd_here" or
		"Windows.PowerShellHere" or "powershell_here";

	private static void ExecuteShellToolCore(string verb, StarPie.Plugin.ProcessLaunchMode mode)
	{
		if (string.IsNullOrWhiteSpace(verb)) return;
		AppLogger.LogInfo($"Executing ShellTool verb: '{verb}'");

		string v = verb.Trim();
		switch (v)
		{
			case "Windows.CopyAsPath":
			case "copy_path":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count > 0)
				{
					ClipboardActions.SafeSetClipboardText(string.Join(Environment.NewLine, selected));
				}
				else if (!string.IsNullOrEmpty(folder))
				{
					ClipboardActions.SafeSetClipboardText(folder);
				}
				break;
			}
			case "Windows.RunAs":
			case "run_as_admin":
			{
				var (folder, selected) = GetActiveExplorerContext();
				string targetExe = selected.FirstOrDefault(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
															    s.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
															    s.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
															    s.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)) ?? "";
				if (!string.IsNullOrEmpty(targetExe))
				{
					Process.Start(new ProcessStartInfo
					{
						FileName = targetExe,
						Verb = "runas",
						UseShellExecute = true,
						WorkingDirectory = Path.GetDirectoryName(targetExe) ?? folder
					});
				}
				else
				{
					Process.Start(new ProcessStartInfo
					{
						FileName = "cmd.exe",
						Verb = "runas",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				break;
			}
			case "Windows.TaskManager":
			case "task_manager":
			{
				Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
				break;
			}
			case "Windows.SnippingTool":
			case "snipping_tool":
			{
				try
				{
					Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
				}
				catch
				{
					InputActions.ExecuteHotkey("Win+Shift+S");
				}
				break;
			}
			case "Windows.NewFolder":
			case "new_folder":
			{
				InputActions.ExecuteHotkey("Ctrl+Shift+N");
				break;
			}
			case "Windows.Properties":
			case "file_properties":
			{
				InputActions.ExecuteHotkey("Alt+Enter");
				break;
			}
			case "Windows.Lock":
			case "lock_screen":
			{
				SystemActions.LockWorkStation();
				break;
			}
			case "Windows.EmptyRecycleBin":
			case "empty_recycle_bin":
			{
				SHEmptyRecycleBin(IntPtr.Zero, null, 7u);
				break;
			}
			case "VSCode.Open":
			case "vscode_open":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count > 0)
				{
					StartShellToolProcess(new ProcessStartInfo
					{
						FileName = "code",
						Arguments = string.Join(" ", selected.Select(s => $"\"{s}\"")),
						UseShellExecute = true,
						WorkingDirectory = folder
					}, mode);
				}
				else
				{
					StartShellToolProcess(new ProcessStartInfo
					{
						FileName = "code",
						Arguments = $"\"{folder}\"",
						UseShellExecute = true,
						WorkingDirectory = folder
					}, mode);
				}
				break;
			}
			case "Git.BashHere":
			case "git_bash_here":
			{
				var (folder, _) = GetActiveExplorerContext();
				string[] possibleGitPaths = new[]
				{
					@"C:\Program Files\Git\git-bash.exe",
					@"C:\Program Files (x86)\Git\git-bash.exe",
					Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Git\git-bash.exe")
				};
				string gitExe = possibleGitPaths.FirstOrDefault(File.Exists) ?? "git-bash.exe";
				StartShellToolProcess(new ProcessStartInfo
				{
					FileName = gitExe,
					Arguments = $"--cd=\"{folder}\"",
					UseShellExecute = true,
					WorkingDirectory = folder
				}, mode);
				break;
			}
			case "Windows.Terminal":
			case "windows_terminal":
			{
				var (folder, _) = GetActiveExplorerContext();
				try
				{
					StartShellToolProcess(new ProcessStartInfo
					{
						FileName = "wt.exe",
						Arguments = $"-d \"{folder}\"",
						UseShellExecute = true,
						WorkingDirectory = folder
					}, mode);
				}
				catch when (mode == StarPie.Plugin.ProcessLaunchMode.Default)
				{
					StartShellToolProcess(new ProcessStartInfo
					{
						FileName = "powershell.exe",
						Arguments = $"-NoExit -Command \"Set-Location '{folder}'\"",
						UseShellExecute = true,
						WorkingDirectory = folder
					}, mode);
				}
				break;
			}
			case "Windows.CmdHere":
			case "cmd_here":
			{
				var (folder, _) = GetActiveExplorerContext();
				StartShellToolProcess(new ProcessStartInfo
				{
					FileName = "cmd.exe",
					Arguments = $"/K cd /d \"{folder}\"",
					UseShellExecute = true,
					WorkingDirectory = folder
				}, mode);
				break;
			}
			case "Windows.PowerShellHere":
			case "powershell_here":
			{
				var (folder, _) = GetActiveExplorerContext();
				StartShellToolProcess(new ProcessStartInfo
				{
					FileName = "powershell.exe",
					Arguments = $"-NoExit -Command \"Set-Location '{folder}'\"",
					UseShellExecute = true,
					WorkingDirectory = folder
				}, mode);
				break;
			}
			case "7-Zip.ExtractHere":
			case "7z_extract_here":
			{
				var (folder, selected) = GetActiveExplorerContext();
				string targetArchive = selected.FirstOrDefault(s => IsArchive(s)) ?? "";
				if (string.IsNullOrEmpty(targetArchive))
				{
					ActionNotifications.Show(
						"7-Zip 解压",
						"未选中压缩包文件：请先在文件资源管理器或桌面上选中要解压的压缩包。");
					break;
				}
				string? sevenZipExe = Find7ZipExecutable();
				if (string.IsNullOrEmpty(sevenZipExe))
				{
					ActionNotifications.Show(
						"7-Zip 解压",
						"未检测到 7-Zip 安装路径，请确认是否已安装 7-Zip。");
					break;
				}
				try
				{
					Process.Start(new ProcessStartInfo
					{
						FileName = sevenZipExe,
						Arguments = $"x \"{targetArchive}\" -o\"{folder}\" -y",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError($"7-Zip extract failed for '{targetArchive}'", ex);
					ActionNotifications.Show("7-Zip 解压失败", ex.Message);
				}
				break;
			}
			case "7-Zip.ExtractToFolder":
			case "7z_extract_folder":
			{
				var (folder, selected) = GetActiveExplorerContext();
				string targetArchive = selected.FirstOrDefault(s => IsArchive(s)) ?? "";
				if (string.IsNullOrEmpty(targetArchive))
				{
					ActionNotifications.Show(
						"7-Zip 解压",
						"未选中压缩包文件：请先在文件资源管理器或桌面上选中要解压的压缩包。");
					break;
				}
				string? sevenZipExe = Find7ZipExecutable();
				if (string.IsNullOrEmpty(sevenZipExe))
				{
					ActionNotifications.Show(
						"7-Zip 解压",
						"未检测到 7-Zip 安装路径，请确认是否已安装 7-Zip。");
					break;
				}
				try
				{
					string outFolder = Path.Combine(folder, Path.GetFileNameWithoutExtension(targetArchive));
					Process.Start(new ProcessStartInfo
					{
						FileName = sevenZipExe,
						Arguments = $"x \"{targetArchive}\" -o\"{outFolder}\" -y",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError($"7-Zip extract failed for '{targetArchive}'", ex);
					ActionNotifications.Show("7-Zip 解压失败", ex.Message);
				}
				break;
			}
			case "Bandizip.AutoExtract":
			case "bandizip_extract":
			{
				var (folder, selected) = GetActiveExplorerContext();
				string targetArchive = selected.FirstOrDefault(s => IsArchive(s)) ?? "";
				if (string.IsNullOrEmpty(targetArchive))
				{
					ActionNotifications.Show(
						"Bandizip 智能解压",
						"未选中压缩包文件：请先在文件资源管理器或桌面上选中要解压的压缩包。");
					break;
				}
				string? bzExe = FindBandizipExecutable();
				if (string.IsNullOrEmpty(bzExe))
				{
					ActionNotifications.Show(
						"Bandizip 智能解压",
						"未检测到 Bandizip 安装路径，请确认是否已安装 Bandizip。");
					break;
				}
				try
				{
					// Bandizip 官方规范：解压动词为 x，-target:auto 为智能解压模式
					string bzArgs = bzExe.EndsWith("bz.exe", StringComparison.OrdinalIgnoreCase)
						? $"x -y -target:auto -o:\"{folder}\" \"{targetArchive}\""
						: $"x -target:auto -o:\"{folder}\" \"{targetArchive}\"";

					Process.Start(new ProcessStartInfo
					{
						FileName = bzExe,
						Arguments = bzArgs,
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError($"Bandizip extract failed for '{targetArchive}'", ex);
					ActionNotifications.Show("Bandizip 解压失败", ex.Message);
				}
				break;
			}
			case "WinRAR.ExtractHere":
			case "winrar_extract":
			{
				var (folder, selected) = GetActiveExplorerContext();
				string targetArchive = selected.FirstOrDefault(s => IsArchive(s)) ?? "";
				if (string.IsNullOrEmpty(targetArchive))
				{
					ActionNotifications.Show(
						"WinRAR 解压",
						"未选中压缩包文件：请先在文件资源管理器或桌面上选中要解压的压缩包。");
					break;
				}
				string? winrarExe = FindWinRarExecutable();
				if (string.IsNullOrEmpty(winrarExe))
				{
					ActionNotifications.Show(
						"WinRAR 解压",
						"未检测到 WinRAR 安装路径，请确认是否已安装 WinRAR。");
					break;
				}
				try
				{
					Process.Start(new ProcessStartInfo
					{
						FileName = winrarExe,
						Arguments = $"x -ibck -y \"{targetArchive}\" \"{folder}\\\"",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError($"WinRAR extract failed for '{targetArchive}'", ex);
					ActionNotifications.Show("WinRAR 解压失败", ex.Message);
				}
				break;
			}
			case "Windows.ExtractHere":
			case "windows_extract":
			{
				var (folder, selected) = GetActiveExplorerContext();
				string targetArchive = selected.FirstOrDefault(s => IsArchive(s)) ?? "";
				if (string.IsNullOrEmpty(targetArchive))
				{
					ActionNotifications.Show(
						"Windows 原生解压",
						"未选中压缩包文件：请先在文件资源管理器或桌面上选中要解压的压缩包。");
					break;
				}
				System.Threading.Tasks.Task.Run(() =>
				{
					try
					{
						string outDir = Path.Combine(folder, Path.GetFileNameWithoutExtension(targetArchive));
						Directory.CreateDirectory(outDir);
						ZipFile.ExtractToDirectory(targetArchive, outDir, overwriteFiles: true);
						ActionNotifications.Show("解压完成", $"已成功解压至：{Path.GetFileName(outDir)}");
					}
					catch (Exception ex)
					{
						AppLogger.LogError($"Windows.ExtractHere failed for '{targetArchive}'", ex);
						ActionNotifications.Show("Windows 原生解压失败", ex.Message);
					}
				});
				break;
			}

			// --- 压缩扩展 (Compression) ---
			case "7-Zip.CompressZip":
			case "7z_compress_zip":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("7-Zip 压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string? sevenZipExe = Find7ZipExecutable();
				if (string.IsNullOrEmpty(sevenZipExe))
				{
					ActionNotifications.Show("7-Zip 压缩", "未检测到 7-Zip 安装路径。");
					break;
				}
				try
				{
					string targetZip = GetUniqueArchiveDestination(GenerateArchiveDestination(folder, selected, ".zip"));
					string itemsArg = string.Join(" ", selected.Select(s => $"\"{s}\""));
					Process.Start(new ProcessStartInfo
					{
						FileName = sevenZipExe,
						Arguments = $"a -tzip \"{targetZip}\" {itemsArg} -y",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError("7-Zip compress zip failed", ex);
					ActionNotifications.Show("7-Zip 压缩失败", ex.Message);
				}
				break;
			}
			case "7-Zip.Compress7z":
			case "7z_compress_7z":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("7-Zip 压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string? sevenZipExe = Find7ZipExecutable();
				if (string.IsNullOrEmpty(sevenZipExe))
				{
					ActionNotifications.Show("7-Zip 压缩", "未检测到 7-Zip 安装路径。");
					break;
				}
				try
				{
					string target7z = GetUniqueArchiveDestination(GenerateArchiveDestination(folder, selected, ".7z"));
					string itemsArg = string.Join(" ", selected.Select(s => $"\"{s}\""));
					Process.Start(new ProcessStartInfo
					{
						FileName = sevenZipExe,
						Arguments = $"a -t7z \"{target7z}\" {itemsArg} -y",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError("7-Zip compress 7z failed", ex);
					ActionNotifications.Show("7-Zip 压缩失败", ex.Message);
				}
				break;
			}
			case "7-Zip.CompressGui":
			case "7z_compress_gui":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("7-Zip 压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string? sevenZipExe = Find7ZipExecutable();
				if (string.IsNullOrEmpty(sevenZipExe))
				{
					ActionNotifications.Show("7-Zip 压缩", "未检测到 7-Zip 安装路径。");
					break;
				}
				try
				{
					string target7z = GetUniqueArchiveDestination(GenerateArchiveDestination(folder, selected, ".7z"));
					string itemsArg = string.Join(" ", selected.Select(s => $"\"{s}\""));
					Process.Start(new ProcessStartInfo
					{
						FileName = sevenZipExe,
						Arguments = $"a -ad \"{target7z}\" -- {itemsArg}",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError("7-Zip compress GUI failed", ex);
					ActionNotifications.Show("7-Zip 压缩失败", ex.Message);
				}
				break;
			}
			case "Bandizip.CompressZip":
			case "bandizip_compress_zip":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("Bandizip 压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string? bzExe = FindBandizipExecutable();
				if (string.IsNullOrEmpty(bzExe))
				{
					ActionNotifications.Show("Bandizip 压缩", "未检测到 Bandizip 安装路径。");
					break;
				}
				try
				{
					string targetZip = GetUniqueArchiveDestination(GenerateArchiveDestination(folder, selected, ".zip"));
					string itemsArg = string.Join(" ", selected.Select(s => $"\"{s}\""));
					Process.Start(new ProcessStartInfo
					{
						FileName = bzExe,
						Arguments = $"c -y -fmt:zip \"{targetZip}\" {itemsArg}",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError("Bandizip compress zip failed", ex);
					ActionNotifications.Show("Bandizip 压缩失败", ex.Message);
				}
				break;
			}
			case "Bandizip.Compress7z":
			case "bandizip_compress_7z":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("Bandizip 压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string? bzExe = FindBandizipExecutable();
				if (string.IsNullOrEmpty(bzExe))
				{
					ActionNotifications.Show("Bandizip 压缩", "未检测到 Bandizip 安装路径。");
					break;
				}
				try
				{
					string target7z = GetUniqueArchiveDestination(GenerateArchiveDestination(folder, selected, ".7z"));
					string itemsArg = string.Join(" ", selected.Select(s => $"\"{s}\""));
					Process.Start(new ProcessStartInfo
					{
						FileName = bzExe,
						Arguments = $"c -y -fmt:7z \"{target7z}\" {itemsArg}",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError("Bandizip compress 7z failed", ex);
					ActionNotifications.Show("Bandizip 压缩失败", ex.Message);
				}
				break;
			}
			case "Bandizip.CompressGui":
			case "bandizip_compress_gui":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("Bandizip 压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string? bzExe = FindBandizipExecutable();
				if (string.IsNullOrEmpty(bzExe))
				{
					ActionNotifications.Show("Bandizip 压缩", "未检测到 Bandizip 安装路径。");
					break;
				}
				try
				{
					string itemsArg = string.Join(" ", selected.Select(s => $"\"{s}\""));
					Process.Start(new ProcessStartInfo
					{
						FileName = bzExe,
						Arguments = $"cd {itemsArg}",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError("Bandizip compress GUI failed", ex);
					ActionNotifications.Show("Bandizip 压缩失败", ex.Message);
				}
				break;
			}
			case "WinRAR.CompressRar":
			case "winrar_compress_rar":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("WinRAR 压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string? winrarExe = FindWinRarExecutable();
				if (string.IsNullOrEmpty(winrarExe))
				{
					ActionNotifications.Show("WinRAR 压缩", "未检测到 WinRAR 安装路径。");
					break;
				}
				try
				{
					string targetRar = GetUniqueArchiveDestination(GenerateArchiveDestination(folder, selected, ".rar"));
					string itemsArg = string.Join(" ", selected.Select(s => $"\"{s}\""));
					Process.Start(new ProcessStartInfo
					{
						FileName = winrarExe,
						Arguments = $"a -ibck -r \"{targetRar}\" {itemsArg}",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError("WinRAR compress rar failed", ex);
					ActionNotifications.Show("WinRAR 压缩失败", ex.Message);
				}
				break;
			}
			case "WinRAR.CompressZip":
			case "winrar_compress_zip":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("WinRAR 压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string? winrarExe = FindWinRarExecutable();
				if (string.IsNullOrEmpty(winrarExe))
				{
					ActionNotifications.Show("WinRAR 压缩", "未检测到 WinRAR 安装路径。");
					break;
				}
				try
				{
					string targetZip = GetUniqueArchiveDestination(GenerateArchiveDestination(folder, selected, ".zip"));
					string itemsArg = string.Join(" ", selected.Select(s => $"\"{s}\""));
					Process.Start(new ProcessStartInfo
					{
						FileName = winrarExe,
						Arguments = $"a -afzip -ibck -r \"{targetZip}\" {itemsArg}",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError("WinRAR compress zip failed", ex);
					ActionNotifications.Show("WinRAR 压缩失败", ex.Message);
				}
				break;
			}
			case "WinRAR.CompressGui":
			case "winrar_compress_gui":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("WinRAR 压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string? winrarExe = FindWinRarExecutable();
				if (string.IsNullOrEmpty(winrarExe))
				{
					ActionNotifications.Show("WinRAR 压缩", "未检测到 WinRAR 安装路径。");
					break;
				}
				try
				{
					string itemsArg = string.Join(" ", selected.Select(s => $"\"{s}\""));
					Process.Start(new ProcessStartInfo
					{
						FileName = winrarExe,
						Arguments = $"a {itemsArg}",
						UseShellExecute = true,
						WorkingDirectory = folder
					});
				}
				catch (Exception ex)
				{
					AppLogger.LogError("WinRAR compress GUI failed", ex);
					ActionNotifications.Show("WinRAR 压缩失败", ex.Message);
				}
				break;
			}
			case "Windows.CompressZip":
			case "windows_compress_zip":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("Windows 原生压缩", "请先在资源管理器或桌面上选中要压缩的文件或文件夹。");
					break;
				}
				string targetZip = GetUniqueArchiveDestination(GenerateArchiveDestination(folder, selected, ".zip"));
				System.Threading.Tasks.Task.Run(() =>
				{
					try
					{
						if (selected.Count == 1 && Directory.Exists(selected[0]))
						{
							ZipFile.CreateFromDirectory(selected[0], targetZip, CompressionLevel.Optimal, false);
						}
						else
						{
							using var zip = ZipFile.Open(targetZip, ZipArchiveMode.Create);
							foreach (var item in selected)
							{
								if (File.Exists(item))
								{
									zip.CreateEntryFromFile(item, Path.GetFileName(item));
								}
								else if (Directory.Exists(item))
								{
									string rootDirName = Path.GetFileName(item.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
									foreach (var file in Directory.EnumerateFiles(item, "*", SearchOption.AllDirectories))
									{
										string rel = Path.GetRelativePath(item, file);
										zip.CreateEntryFromFile(file, Path.Combine(rootDirName, rel));
									}
								}
							}
						}
						ActionNotifications.Show("Windows 原生压缩完成", $"已成功生成：{Path.GetFileName(targetZip)}");
					}
					catch (Exception ex)
					{
						AppLogger.LogError($"Windows.CompressZip failed for '{targetZip}'", ex);
						ActionNotifications.Show("Windows 原生压缩失败", ex.Message);
					}
				});
				break;
			}

			// --- 高频右键与系统扩展 (Explorer & System Essentials) ---
			case "Windows.CopyFileName":
			case "copy_filename":
			{
				var (_, selected) = GetActiveExplorerContext();
				if (selected.Count > 0)
				{
					ClipboardActions.SafeSetClipboardText(string.Join(Environment.NewLine, selected.Select(s => Path.GetFileName(s.TrimEnd('\\', '/')))));
				}
				break;
			}
			case "Windows.OpenWithNotepad":
			case "open_with_notepad":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count > 0)
				{
					foreach (var s in selected)
					{
						Process.Start(new ProcessStartInfo("notepad.exe", $"\"{s}\"") { UseShellExecute = true, WorkingDirectory = folder });
					}
				}
				else
				{
					Process.Start(new ProcessStartInfo("notepad.exe") { UseShellExecute = true });
				}
				break;
			}
			case "Windows.OpenWithDefault":
			case "open_with_default":
			{
				var (folder, selected) = GetActiveExplorerContext();
				if (selected.Count > 0)
				{
					foreach (var s in selected)
					{
						Process.Start(new ProcessStartInfo(s) { UseShellExecute = true, WorkingDirectory = folder });
					}
				}
				break;
			}
			case "Windows.ComputeSha256":
			case "compute_sha256":
			{
				var (_, selected) = GetActiveExplorerContext();
				string targetFile = selected.FirstOrDefault(File.Exists) ?? "";
				if (string.IsNullOrEmpty(targetFile))
				{
					ActionNotifications.Show("SHA-256 计算", "请先在资源管理器中选中一个文件。");
					break;
				}
				System.Threading.Tasks.Task.Run(() =>
				{
					try
					{
						using var stream = File.OpenRead(targetFile);
						using var sha256 = SHA256.Create();
						byte[] hashBytes = sha256.ComputeHash(stream);
						string hashStr = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
						ClipboardActions.SafeSetClipboardText(hashStr);
						ActionNotifications.Show("SHA-256 计算完成已复制", $"{Path.GetFileName(targetFile)}:\n{hashStr}");
					}
					catch (Exception ex)
					{
						ActionNotifications.Show("SHA-256 计算失败", ex.Message);
					}
				});
				break;
			}
			case "Windows.ComputeMd5":
			case "compute_md5":
			{
				var (_, selected) = GetActiveExplorerContext();
				string targetFile = selected.FirstOrDefault(File.Exists) ?? "";
				if (string.IsNullOrEmpty(targetFile))
				{
					ActionNotifications.Show("MD5 计算", "请先在资源管理器中选中一个文件。");
					break;
				}
				System.Threading.Tasks.Task.Run(() =>
				{
					try
					{
						using var stream = File.OpenRead(targetFile);
						using var md5 = MD5.Create();
						byte[] hashBytes = md5.ComputeHash(stream);
						string hashStr = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
						ClipboardActions.SafeSetClipboardText(hashStr);
						ActionNotifications.Show("MD5 计算完成已复制", $"{Path.GetFileName(targetFile)}:\n{hashStr}");
					}
					catch (Exception ex)
					{
						ActionNotifications.Show("MD5 计算失败", ex.Message);
					}
				});
				break;
			}
			case "Windows.ClassicContextMenu":
			case "classic_context_menu":
			{
				InputActions.ExecuteHotkey("Shift+F10");
				break;
			}
			case "Windows.PermanentDelete":
			case "permanent_delete":
			{
				InputActions.ExecuteHotkey("Shift+Delete");
				break;
			}
			case "Windows.SendToDesktop":
			case "send_to_desktop":
			{
				var (_, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("发送到桌面快捷方式", "请先在资源管理器中选中要发送的文件或文件夹。");
					break;
				}
				try
				{
					string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
					Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
					if (shellType != null)
					{
						dynamic? wsh = Activator.CreateInstance(shellType);
						if (wsh != null)
						{
							foreach (var item in selected)
							{
								string itemName = Path.GetFileName(item.TrimEnd('\\', '/'));
								string linkPath = Path.Combine(desktopPath, $"{itemName} - 快捷方式.lnk");
								dynamic shortcut = wsh.CreateShortcut(linkPath);
								shortcut.TargetPath = item;
								shortcut.WorkingDirectory = Directory.Exists(item) ? item : (Path.GetDirectoryName(item) ?? "");
								shortcut.Save();
							}
							ActionNotifications.Show("创建快捷方式成功", "已成功在桌面上创建快捷方式。");
						}
					}
				}
				catch (Exception ex)
				{
					AppLogger.LogError("Send to desktop failed", ex);
					ActionNotifications.Show("创建快捷方式失败", ex.Message);
				}
				break;
			}
			case "Windows.ToggleHidden":
			case "toggle_hidden":
			{
				var (_, selected) = GetActiveExplorerContext();
				if (selected.Count == 0)
				{
					ActionNotifications.Show("切换隐藏属性", "请先选中要切换属性的文件或文件夹。");
					break;
				}
				try
				{
					foreach (var item in selected)
					{
						var attr = File.GetAttributes(item);
						if ((attr & FileAttributes.Hidden) == FileAttributes.Hidden)
						{
							File.SetAttributes(item, attr & ~FileAttributes.Hidden);
						}
						else
						{
							File.SetAttributes(item, attr | FileAttributes.Hidden);
						}
					}
				}
				catch (Exception ex)
				{
					AppLogger.LogError("Toggle hidden attribute failed", ex);
				}
				break;
			}
			default:
				AppLogger.LogWarn($"Unknown ShellTool verb: '{verb}'");
				break;
		}
	}

	internal static bool TryGetActiveExplorerSelection(nint preferredHwnd, out string folder, out List<string> selectedPaths)
	{
		folder = "";
		selectedPaths = new List<string>();
		bool matchedExplorer = false;
		try
		{
			nint fgHwnd = preferredHwnd != IntPtr.Zero ? preferredHwnd : WindowActions.GetForegroundWindow();
			nint rootHwnd = fgHwnd != IntPtr.Zero ? GetAncestor(fgHwnd, 2 /* GA_ROOT */) : IntPtr.Zero;
			bool isDesktop = IsDesktopWindow(fgHwnd) || (rootHwnd != IntPtr.Zero && IsDesktopWindow(rootHwnd));

			Type? shellType = Type.GetTypeFromProgID("Shell.Application");
			if (shellType == null) return false;
			dynamic? shell = Activator.CreateInstance(shellType);
			if (shell == null) return false;

			dynamic windows = shell.Windows();
			int count = windows.Count;
			dynamic? bestFallbackDoc = null;

			for (int i = 0; i < count; i++)
			{
				try
				{
					dynamic item = windows.Item(i);
					if (item == null) continue;
					nint itemHwnd = (nint)(long)item.HWND;
					if (itemHwnd == fgHwnd || (rootHwnd != IntPtr.Zero && itemHwnd == rootHwnd))
					{
						matchedExplorer = true;
						dynamic doc = item.Document;
						if (doc == null) continue;
						dynamic sel = doc.SelectedItems();
						if (sel != null && sel.Count > 0)
						{
							folder = doc.Folder?.Self?.Path ?? "";
							int selCount = sel.Count;
							for (int j = 0; j < selCount; j++)
							{
								string p = sel.Item(j)?.Path ?? "";
								if (!string.IsNullOrEmpty(p)) selectedPaths.Add(p);
							}
							if (selectedPaths.Count > 0) break;
						}
						else if (bestFallbackDoc == null)
						{
							bestFallbackDoc = doc;
						}
					}
				}
				catch { }
			}

			if (selectedPaths.Count == 0 && bestFallbackDoc != null)
			{
				try { folder = bestFallbackDoc.Folder?.Self?.Path ?? ""; }
				catch { }
			}

			if (selectedPaths.Count == 0 && isDesktop)
			{
				try
				{
					dynamic? desk = windows.Item();
					if (desk != null && desk.Document != null)
					{
						matchedExplorer = true;
						string deskFolder = desk.Document.Folder?.Self?.Path ?? "";
						if (!string.IsNullOrEmpty(deskFolder)) folder = deskFolder;
						dynamic deskSel = desk.Document.SelectedItems();
						if (deskSel != null && deskSel.Count > 0)
						{
							int dCount = deskSel.Count;
							for (int j = 0; j < dCount; j++)
							{
								string p = deskSel.Item(j)?.Path ?? "";
								if (!string.IsNullOrEmpty(p)) selectedPaths.Add(p);
							}
						}
					}
				}
				catch { }
			}
		}
		catch { }

		return selectedPaths.Count > 0 || (matchedExplorer && !string.IsNullOrEmpty(folder) && Directory.Exists(folder));
	}

	private static (string folder, List<string> selectedPaths) GetActiveExplorerContext()
	{
		string folder = "";
		List<string> selected = new List<string>();
		try
		{
			nint fgHwnd = WindowActions.GetForegroundWindow();
			nint rootHwnd = fgHwnd != IntPtr.Zero ? GetAncestor(fgHwnd, 2 /* GA_ROOT */) : IntPtr.Zero;

			Type? shellType = Type.GetTypeFromProgID("Shell.Application");
			if (shellType != null)
			{
				dynamic? shell = Activator.CreateInstance(shellType);
				if (shell != null)
				{
					dynamic windows = shell.Windows();
					int count = windows.Count;
					dynamic? bestFallbackDoc = null;

					// 1. 遍历打开的资源管理器窗口与标签页
					for (int i = 0; i < count; i++)
					{
						try
						{
							dynamic item = windows.Item(i);
							if (item == null) continue;
							long hwnd = item.HWND;
							nint itemHwnd = (nint)hwnd;

							// 匹配当前活动窗口或其根窗口句柄
							if (itemHwnd == fgHwnd || (rootHwnd != IntPtr.Zero && itemHwnd == rootHwnd))
							{
								dynamic doc = item.Document;
								if (doc != null)
								{
									dynamic sel = doc.SelectedItems();
									if (sel != null && sel.Count > 0)
									{
										// 找到了包含选中项的活动标签页，优先采纳！
										folder = doc.Folder?.Self?.Path ?? "";
										int selCount = sel.Count;
										for (int j = 0; j < selCount; j++)
										{
											string p = sel.Item(j)?.Path ?? "";
											if (!string.IsNullOrEmpty(p)) selected.Add(p);
										}
										if (selected.Count > 0)
										{
											break;
										}
									}
									else if (bestFallbackDoc == null)
									{
										bestFallbackDoc = doc;
									}
								}
							}
						}
						catch { }
					}

					// 如果在匹配窗口中没有选中文件，使用其目录作为工作目录
					if (selected.Count == 0 && bestFallbackDoc != null)
					{
						try
						{
							folder = bestFallbackDoc.Folder?.Self?.Path ?? "";
						}
						catch { }
					}

					// 2. 桌面场景探测：如果前面没取到任何选中文件，检查 Windows 桌面选中项
					if (selected.Count == 0)
					{
						try
						{
							// Shell.Application.Windows().Item() 无参调用返回桌面的 ShellFolderView
							dynamic? desk = windows.Item();
							if (desk != null && desk.Document != null)
							{
								string deskFolder = desk.Document.Folder?.Self?.Path ?? "";
								dynamic deskSel = desk.Document.SelectedItems();
								if (deskSel != null && deskSel.Count > 0)
								{
									int dCount = deskSel.Count;
									for (int j = 0; j < dCount; j++)
									{
										string p = deskSel.Item(j)?.Path ?? "";
										if (!string.IsNullOrEmpty(p)) selected.Add(p);
									}
									if (selected.Count > 0 && !string.IsNullOrEmpty(deskFolder))
									{
										folder = deskFolder;
									}
								}
							}
						}
						catch { }
					}
				}
			}
		}
		catch { }

		if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
		{
			folder = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
		}
		return (folder, selected);
	}

	private static bool IsArchive(string path)
	{
		if (string.IsNullOrEmpty(path)) return false;
		string ext = Path.GetExtension(path).ToLowerInvariant();
		return ext is ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" or ".xz" or ".iso"
			or ".tgz" or ".tbz" or ".tbz2" or ".txz" or ".zst" or ".zstd" or ".cab" or ".wim"
			or ".apk" or ".jar" or ".lzma" or ".lz4" or ".001";
	}

	private static string GenerateArchiveDestination(string folder, List<string> selected, string extension)
	{
		if (selected.Count == 1)
		{
			string item = selected[0];
			string baseName = Directory.Exists(item)
				? Path.GetFileName(item.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
				: Path.GetFileNameWithoutExtension(item);
			if (string.IsNullOrEmpty(baseName)) baseName = "Archive";
			return Path.Combine(folder, baseName + extension);
		}
		else if (selected.Count > 1)
		{
			string firstItem = selected[0];
			string baseName = Directory.Exists(firstItem)
				? Path.GetFileName(firstItem.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
				: Path.GetFileNameWithoutExtension(firstItem);
			if (string.IsNullOrEmpty(baseName)) baseName = "Archive";
			return Path.Combine(folder, $"{baseName}_等{selected.Count}项" + extension);
		}
		else
		{
			string folderName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
			if (string.IsNullOrEmpty(folderName)) folderName = "Archive";
			return Path.Combine(folder, folderName + extension);
		}
	}

	private static string GetUniqueArchiveDestination(string targetArchive)
	{
		if (!File.Exists(targetArchive)) return targetArchive;
		string dir = Path.GetDirectoryName(targetArchive) ?? "";
		string name = Path.GetFileNameWithoutExtension(targetArchive);
		string ext = Path.GetExtension(targetArchive);
		int counter = 1;
		while (File.Exists(Path.Combine(dir, $"{name} ({counter}){ext}")))
		{
			counter++;
		}
		return Path.Combine(dir, $"{name} ({counter}){ext}");
	}

	private static string? _cachedBandizipExe;
	private static string? _cached7ZipExe;
	private static string? _cachedWinRarExe;

	public static string? FindBandizipExecutable()
	{
		if (!string.IsNullOrEmpty(_cachedBandizipExe) && File.Exists(_cachedBandizipExe))
		{
			return _cachedBandizipExe;
		}

		string? found = QueryAppPathFromRegistry("Bandizip.exe", new[]
		{
			@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Bandizip.exe",
			@"SOFTWARE\Bandisoft\Bandizip",
			@"SOFTWARE\WOW6432Node\Bandisoft\Bandizip"
		});

		if (string.IsNullOrEmpty(found) || !File.Exists(found))
		{
			found = ScanDrivesForExecutable(new[]
			{
				@"Program Files\Bandizip\Bandizip.exe",
				@"Program Files\Bandizip\bz.exe",
				@"Program Files (x86)\Bandizip\Bandizip.exe",
				@"Program Files (x86)\Bandizip\bz.exe",
				@"Bandzip\Bandizip\Bandizip.exe",
				@"Bandzip\Bandizip\bz.exe",
				@"Bandizip\Bandizip.exe",
				@"Bandizip\bz.exe"
			});
		}

		if (string.IsNullOrEmpty(found) || !File.Exists(found))
		{
			found = FindExecutableInPath("Bandizip.exe") ?? FindExecutableInPath("bz.exe");
		}

		if (!string.IsNullOrEmpty(found) && File.Exists(found))
		{
			_cachedBandizipExe = found;
			return found;
		}

		return null;
	}

	public static string? Find7ZipExecutable()
	{
		if (!string.IsNullOrEmpty(_cached7ZipExe) && File.Exists(_cached7ZipExe))
		{
			return _cached7ZipExe;
		}

		string? found = QueryAppPathFromRegistry("7zG.exe", new[]
		{
			@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\7zFM.exe",
			@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\7z.exe",
			@"SOFTWARE\7-Zip",
			@"SOFTWARE\WOW6432Node\7-Zip"
		});

		if (string.IsNullOrEmpty(found) || !File.Exists(found))
		{
			found = ScanDrivesForExecutable(new[]
			{
				@"Program Files\7-Zip-Zstandard\7zG.exe",
				@"Program Files\7-Zip-Zstandard\7z.exe",
				@"Program Files\7-Zip\7zG.exe",
				@"Program Files\7-Zip\7z.exe",
				@"Program Files (x86)\7-Zip\7zG.exe",
				@"Program Files (x86)\7-Zip\7z.exe",
				@"7-Zip\7zG.exe",
				@"7-Zip\7z.exe"
			});
		}

		if (string.IsNullOrEmpty(found) || !File.Exists(found))
		{
			found = FindExecutableInPath("7zG.exe") ?? FindExecutableInPath("7z.exe");
		}

		if (!string.IsNullOrEmpty(found) && File.Exists(found))
		{
			_cached7ZipExe = found;
			return found;
		}

		return null;
	}

	public static string? FindWinRarExecutable()
	{
		if (!string.IsNullOrEmpty(_cachedWinRarExe) && File.Exists(_cachedWinRarExe))
		{
			return _cachedWinRarExe;
		}

		string? found = QueryAppPathFromRegistry("WinRAR.exe", new[]
		{
			@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\WinRAR.exe",
			@"SOFTWARE\WinRAR",
			@"SOFTWARE\WOW6432Node\WinRAR"
		});

		if (string.IsNullOrEmpty(found) || !File.Exists(found))
		{
			found = ScanDrivesForExecutable(new[]
			{
				@"Program Files\WinRAR\WinRAR.exe",
				@"Program Files (x86)\WinRAR\WinRAR.exe",
				@"WinRAR\WinRAR.exe"
			});
		}

		if (string.IsNullOrEmpty(found) || !File.Exists(found))
		{
			found = FindExecutableInPath("WinRAR.exe");
		}

		if (!string.IsNullOrEmpty(found) && File.Exists(found))
		{
			_cachedWinRarExe = found;
			return found;
		}

		return null;
	}

	private static string? QueryAppPathFromRegistry(string targetFileName, string[] subKeys)
	{
		RegistryKey[] roots = new[] { Registry.CurrentUser, Registry.LocalMachine };
		string[] valueNames = new[] { "", "Path", "InstallLocation", "exe64", "exe32" };

		foreach (var root in roots)
		{
			foreach (var subKey in subKeys)
			{
				try
				{
					using var key = root.OpenSubKey(subKey);
					if (key == null) continue;

					foreach (var valName in valueNames)
					{
						object? val = key.GetValue(valName);
						if (val is string str && !string.IsNullOrWhiteSpace(str))
						{
							string candidate = str.Trim('\"', ' ');
							if (File.Exists(candidate))
							{
								if (targetFileName.Equals("7zG.exe", StringComparison.OrdinalIgnoreCase) &&
								    !candidate.EndsWith("7zG.exe", StringComparison.OrdinalIgnoreCase))
								{
									string dir = Path.GetDirectoryName(candidate) ?? "";
									string gPath = Path.Combine(dir, "7zG.exe");
									if (File.Exists(gPath)) return gPath;
									string cPath = Path.Combine(dir, "7z.exe");
									if (File.Exists(cPath)) return cPath;
								}
								if (targetFileName.Equals("Bandizip.exe", StringComparison.OrdinalIgnoreCase) &&
								    !candidate.EndsWith("Bandizip.exe", StringComparison.OrdinalIgnoreCase))
								{
									string dir = Path.GetDirectoryName(candidate) ?? "";
									string bzPath = Path.Combine(dir, "Bandizip.exe");
									if (File.Exists(bzPath)) return bzPath;
									string cPath = Path.Combine(dir, "bz.exe");
									if (File.Exists(cPath)) return cPath;
								}
								return candidate;
							}
							if (Directory.Exists(candidate))
							{
								string full = Path.Combine(candidate, targetFileName);
								if (File.Exists(full)) return full;
								if (targetFileName.Equals("7zG.exe", StringComparison.OrdinalIgnoreCase))
								{
									string alt = Path.Combine(candidate, "7z.exe");
									if (File.Exists(alt)) return alt;
								}
								if (targetFileName.Equals("Bandizip.exe", StringComparison.OrdinalIgnoreCase))
								{
									string alt = Path.Combine(candidate, "bz.exe");
									if (File.Exists(alt)) return alt;
								}
							}
						}
					}
				}
				catch { }
			}
		}
		return null;
	}

	private static string? ScanDrivesForExecutable(string[] relativePaths)
	{
		try
		{
			var drives = DriveInfo.GetDrives();
			foreach (var drive in drives)
			{
				if (!drive.IsReady) continue;
				foreach (var rel in relativePaths)
				{
					try
					{
						string full = Path.Combine(drive.RootDirectory.FullName, rel);
						if (File.Exists(full)) return full;
					}
					catch { }
				}
			}
		}
		catch { }
		return null;
	}

	public static string? FindExecutableInPath(string fileName)
	{
		try
		{
			string? pathEnv = Environment.GetEnvironmentVariable("PATH");
			if (string.IsNullOrEmpty(pathEnv)) return null;

			string[] dirs = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
			foreach (var dir in dirs)
			{
				try
				{
					string full = Path.Combine(dir.Trim('\"', ' '), fileName);
					if (File.Exists(full)) return full;
				}
				catch { }
			}
		}
		catch { }
		return null;
	}

    private static void StartShellToolProcess(ProcessStartInfo info, StarPie.Plugin.ProcessLaunchMode mode)
    {
        if (!ProcessLaunchExecutor.Start(info, mode))
            throw new InvalidOperationException($"Could not launch '{info.FileName}' in mode {mode}.");
    }
}
