using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using StarPie.Plugin;

namespace WinPieGestures;

/// <summary>只有启动机制，没有插件参数或动作策略。显式权限没有默认启动兜底。</summary>
internal static class ProcessLaunchExecutor
{
    internal static bool Start(ProcessStartInfo info, ProcessLaunchMode mode) =>
        Start(info, mode,
            (file, args, directory, show) => TryLaunchUnelevatedViaExplorer(file, args, directory, show),
            startInfo =>
            {
                using Process? process = Process.Start(startInfo);
                return true; // Shell 激活可能成功但不返回进程句柄；返回值表示发起，不是进程退出状态。
            });

    // 可替换的内部接缝：回归测试不启动进程、不弹 UAC，也能证明失败时没有回退。
    internal static bool Start(ProcessStartInfo info, ProcessLaunchMode mode,
        Func<string, string, string, int, bool> startStandardUser,
        Func<ProcessStartInfo, bool> startProcess)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (mode == ProcessLaunchMode.Default) return startProcess(info);

        bool hidden = info.CreateNoWindow || info.WindowStyle == ProcessWindowStyle.Hidden;
        string directory = string.IsNullOrEmpty(info.WorkingDirectory) ? Environment.CurrentDirectory : info.WorkingDirectory;
        if (mode == ProcessLaunchMode.StandardUser)
            return startStandardUser(info.FileName, info.Arguments, directory, hidden ? 0 : 1);

        return startProcess(new ProcessStartInfo
        {
            FileName = info.FileName,
            Arguments = info.Arguments,
            WorkingDirectory = directory,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = hidden ? ProcessWindowStyle.Hidden : info.WindowStyle,
        });
    }

	/// <summary>
	/// 优先通过未提权的桌面 Shell 启动；桌面 Shell 已提权时，由统一令牌启动器尝试同用户／同会话的普通权限后备。
	/// 解决以普通权限启动失效、终端仍带管理员盾牌、以及因 UIPI 隔离无法拖入外部文件的问题。
	/// </summary>
	public static bool TryLaunchUnelevatedViaExplorer(string path, string arguments, string workingDir) =>
        TryLaunchUnelevatedViaExplorer(path, arguments, workingDir, 1);

    internal static bool TryLaunchUnelevatedViaExplorer(string path, string arguments, string workingDir, int showCommand)
	{
        if (!DesktopShellToken.IsStandardUser())
        {
            return StandardUserProcessLauncher.TryStart(path, arguments ?? "", workingDir ?? "", showCommand);
        }
        var comObjects = new System.Collections.Generic.List<object>();
		try
		{
			Type? shellType = Type.GetTypeFromProgID("Shell.Application");
			if (shellType == null) return false;

			object? shell = Activator.CreateInstance(shellType);
			if (shell == null) return false;
            comObjects.Add(shell);

			object? windows = shellType.InvokeMember("Windows", BindingFlags.InvokeMethod, null, shell, null);
			if (windows == null) return false;
            comObjects.Add(windows);

			// SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1
			object[] args = new object[] { 0, Type.Missing, 8, 0, 1 };
			ParameterModifier[] modifiers = new ParameterModifier[1];
			modifiers[0] = new ParameterModifier(5);
			modifiers[0][3] = true;

			object? desktop = windows.GetType().InvokeMember(
				"FindWindowSW",
				BindingFlags.InvokeMethod,
				null,
				windows,
				args,
				modifiers,
				null,
				null);

			if (desktop == null) return false;
            comObjects.Add(desktop);

			object? doc = desktop.GetType().InvokeMember("Document", BindingFlags.GetProperty, null, desktop, null);
			if (doc == null) return false;
            comObjects.Add(doc);

			object? app = doc.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, doc, null);
			if (app == null) return false;
            comObjects.Add(app);

			app.GetType().InvokeMember(
				"ShellExecute",
				BindingFlags.InvokeMethod,
				null,
				app,
				new object[] { path, arguments ?? "", workingDir ?? "", "open", showCommand });

			return true;
		}
		catch (Exception ex)
		{
			AppLogger.LogWarn($"TryLaunchUnelevatedViaExplorer failed for '{path}': {ex.Message}");
			return false;
		}
        finally
        {
            // COM 对象只在本次调用中创建，逆序释放；同一 RCW 可能由不同属性返回。
            var released = new System.Collections.Generic.HashSet<object>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
            for (int i = comObjects.Count - 1; i >= 0; i--)
            {
                object value = comObjects[i];
                if (released.Add(value) && Marshal.IsComObject(value))
                {
                    try { Marshal.ReleaseComObject(value); }
                    catch (Exception ex) { AppLogger.LogWarn($"Releasing launch COM object: {ex.Message}"); }
                }
            }
        }
	}
}
