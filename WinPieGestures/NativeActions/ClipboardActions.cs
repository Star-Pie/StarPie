using System.Windows;

namespace WinPieGestures;

internal static class ClipboardActions
{
	internal static void SafeSetClipboardText(string text)
	{
		TrySetClipboardText(text);
	}

	internal static bool TrySetClipboardText(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return false;
		}
		try
		{
			if (Application.Current?.Dispatcher != null)
			{
				Application.Current.Dispatcher.Invoke(() =>
				{
					try
					{
						System.Windows.Clipboard.SetDataObject(text, true);
					}
					catch
					{
						System.Windows.Clipboard.SetText(text);
					}
				});
				return true;
			}
		}
		catch
		{
		}

		// 备用：若 Dispatcher 不可用或发生跨线程异常，启动独立 STA 线程安全写入
		try
		{
			bool copied = false;
			Thread staThread = new Thread(() =>
			{
				try
				{
					System.Windows.Clipboard.SetDataObject(text, true);
					copied = true;
				}
				catch
				{
					try { System.Windows.Clipboard.SetText(text); copied = true; } catch { }
				}
			});
			staThread.SetApartmentState(ApartmentState.STA);
			staThread.IsBackground = true;
			staThread.Start();
			return staThread.Join(500) && copied;
		}
		catch
		{
		}
		return false;
	}
}
