using System.Runtime.InteropServices;

namespace WinPieGestures;

internal static class WindowActions
{
	[DllImport("user32.dll")]
	internal static extern nint GetForegroundWindow();

	/// <summary>
	/// 切换到任务栏第 N 个窗口；参数缺失/非法时默认第 1 个。
	/// 全程在后台线程执行 —— UIA 遍历与前台激活都不得阻塞 UI 与钩子线程。
	/// <para>
	/// <b>刻意保持 <c>void</c>、不改成 <c>bool</c></b>：实现体把工作丢给 <c>Task.Run</c> 就返回了，
	/// 真正的失败（第 N 个槽位不存在）发生在后台线程上，这里根本无从得知。
	/// 与其编一个不可靠的返回值，不如把语义留空，由调用方如实说明「只表示已受理」。
	/// </para>
	/// </summary>
	internal static void ExecuteSwitchWindow(string? parameter)
	{
		int n = 1;
		if (int.TryParse(parameter?.Trim(), out int parsed) && parsed > 0)
		{
			n = parsed;
		}
		System.Threading.Tasks.Task.Run(delegate
		{
			if (!WindowTaskbarHelper.ActivateTaskbarSlot(n))
			{
				System.Diagnostics.Debug.WriteLine($"[SwitchWindow] 任务栏第 {n} 个槽位不可用");
			}
		});
	}
}
