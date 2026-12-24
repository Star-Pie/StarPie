using System.Runtime.InteropServices;
using System.Windows.Input;

namespace WinPieGestures;

internal static class InputActions
{
	private struct MOUSEINPUT
	{
		public int dx;

		public int dy;

		public uint mouseData;

		public uint dwFlags;

		public uint time;

		public nint dwExtraInfo;
	}

	private struct KEYBDINPUT
	{
		public ushort wVk;

		public ushort wScan;

		public uint dwFlags;

		public uint time;

		public nint dwExtraInfo;
	}

	private struct HARDWAREINPUT
	{
		public uint uMsg;

		public ushort wParamL;

		public ushort wParamH;
	}

	[StructLayout(LayoutKind.Explicit)]
	private struct InputUnion
	{
		[FieldOffset(0)]
		public MOUSEINPUT mi;

		[FieldOffset(0)]
		public KEYBDINPUT ki;

		[FieldOffset(0)]
		public HARDWAREINPUT hi;
	}

	private struct INPUT
	{
		public uint type;

		public InputUnion U;
	}

	public class HotkeyStep
	{
		public List<ushort> Modifiers { get; } = new List<ushort>();

		public ushort MainKey { get; set; }

		public string RawToken { get; set; } = string.Empty;

		public override string ToString()
		{
			List<string> parts = new List<string>();
			foreach (ushort mod in Modifiers)
			{
				parts.Add(mod switch
				{
					162 => "Ctrl",
					160 => "Shift",
					164 => "Alt",
					91 => "Win",
					_ => $"Mod({mod})"
				});
			}
			if (MainKey != 0)
			{
				parts.Add($"VK({MainKey})");
			}
			return string.Join("+", parts);
		}
	}

	public class HotkeyDetails
	{
		public List<ushort> Modifiers { get; } = new List<ushort>();

		public List<ushort> SequenceKeys { get; } = new List<ushort>();

		public ushort MainKey { get; set; }

		public List<HotkeyStep> Steps { get; } = new List<HotkeyStep>();
	}

	private const uint INPUT_KEYBOARD = 1u;

	private const uint KEYEVENTF_KEYUP = 2u;

	private const uint KEYEVENTF_EXTENDEDKEY = 1u;

	[DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
	private static extern uint NativeMapVirtualKey(uint uCode, uint uMapType);

	[DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")]
	private static extern short NativeGetAsyncKeyState(int nVirtKey);

	[DllImport("user32.dll", EntryPoint = "keybd_event")]
	private static extern void NativeKeybdEvent(byte bVk, byte bScan, uint dwFlags, nint dwExtraInfo);

	[DllImport("user32.dll", EntryPoint = "SendInput", SetLastError = true)]
	private static extern uint NativeSendInput(uint nInputs, INPUT[] pInputs, int cbSize);

	private static uint MapVirtualKey(uint code, uint mapType) =>
		KeyboardMapVirtualKeyOverride?.Invoke(code, mapType) ?? NativeMapVirtualKey(code, mapType);

	private static short GetAsyncKeyState(int key) =>
		KeyboardKeyStateOverride?.Invoke(key) ?? NativeGetAsyncKeyState(key);

	private static void keybd_event(byte key, byte scan, uint flags, nint extraInfo)
	{
		if (LegacyKeyboardInputOverride is { } legacy) legacy(key, scan, flags, extraInfo);
		else NativeKeybdEvent(key, scan, flags, extraInfo);
	}

	private static uint SendInput(uint count, INPUT[] inputs, int size)
	{
		if (KeyboardInputSenderOverride is not { } sender) return NativeSendInput(count, inputs, size);
		var packets = new (ushort Key, ushort Scan, uint Flags, nint ExtraInfo)[count];
		for (int i = 0; i < count; i++)
		{
			if (inputs[i].type != INPUT_KEYBOARD) throw new InvalidOperationException("Expected keyboard input.");
			var key = inputs[i].U.ki;
			packets[i] = (key.wVk, key.wScan, key.dwFlags, key.dwExtraInfo);
		}
		return sender(packets);
	}

	internal static Action? ReleaseStuckModifiersOverride { get; set; }
	internal static Action<HotkeyDetails>? InputPanelHotkeyExecutionOverride { get; set; }
	internal static Func<(ushort Key, ushort Scan, uint Flags, nint ExtraInfo)[], uint>? KeyboardInputSenderOverride { get; set; }
	internal static Action<byte, byte, uint, nint>? LegacyKeyboardInputOverride { get; set; }
	internal static Func<int, short>? KeyboardKeyStateOverride { get; set; }
	internal static Func<uint, uint, uint>? KeyboardMapVirtualKeyOverride { get; set; }

	internal static void ResetTestSeams()
	{
		ReleaseStuckModifiersOverride = null;
		InputPanelHotkeyExecutionOverride = null;
		KeyboardInputSenderOverride = null;
		LegacyKeyboardInputOverride = null;
		KeyboardKeyStateOverride = null;
		KeyboardMapVirtualKeyOverride = null;
	}

	// Background plugin services can enter directly, outside the single-reader action queue.
	private static readonly object s_keyboardInputGate = new();

	private static bool IsStandardKeyToken(string token)
	{
		string t = token.Trim().ToLowerInvariant();
		return t == "ctrl" || t == "shift" || t == "alt" || t == "win" ||
		       t == "tab" || t == "enter" || t == "esc" || t == "space" ||
		       t == "backspace" || t == "delete" || t == "insert" ||
		       (t.StartsWith("f") && int.TryParse(t.Substring(1), out _)) ||
		       (t.StartsWith("num"));
	}

	public const nint StarPieExtraInfo = 0x53544152;

	public static void ReleaseStuckModifiers()
	{
		if (ReleaseStuckModifiersOverride != null)
		{
			ReleaseStuckModifiersOverride();
			return;
		}
		try
		{
			// 智能解卡自愈：强制下发 KeyUp 清空系统粘滞状态（双通道 SendInput + keybd_event 注入）
			// 核心守卫：若用户手指物理上正在按着该修饰键（GetAsyncKeyState & 0x8000 != 0），绝不可注销抬起，杜绝破坏前台应用（如 Maya、Photoshop、Blender）的原生组合键
			ushort[] modifiers = new ushort[] { 162, 163, 17, 160, 161, 16, 164, 165, 18, 91, 92 };
			List<INPUT> upInputs = new List<INPUT>();
			foreach (ushort mod in modifiers)
			{
				if ((GetAsyncKeyState((int)mod) & 0x8000) != 0)
				{
					// 用户物理手指正在按压此修饰键，保持物理按下，跳过注销
					continue;
				}
				upInputs.Add(CreateKeyInput(mod, down: false));
				uint flags = KEYEVENTF_KEYUP;
				if (mod == 91 || mod == 92 || mod == 165 || mod == 163)
				{
					flags |= KEYEVENTF_EXTENDEDKEY;
				}
				keybd_event((byte)mod, 0, flags, StarPieExtraInfo);
			}
			if (upInputs.Count > 0)
			{
				SendInput((uint)upInputs.Count, upInputs.ToArray(), Marshal.SizeOf(typeof(INPUT)));
			}
		}
		catch
		{
		}
	}

	private static bool IsModifierAlreadyDown(ushort key)
	{
		bool Down(int value) => (GetAsyncKeyState(value) & 0x8000) != 0;
		return key switch
		{
			17 or 162 or 163 => Down(17) || Down(162) || Down(163),
			16 or 160 or 161 => Down(16) || Down(160) || Down(161),
			18 or 164 or 165 => Down(18) || Down(164) || Down(165),
			91 or 92 => Down(91) || Down(92),
			_ => Down(key)
		};
	}

	private const ushort VK_MENU_MASK = 0xE8;

	private static bool ContainsModifierFamily(IReadOnlyCollection<ushort>? requiredModifiers, ushort mainKey, ushort generic, ushort left, ushort right)
	{
		if (mainKey == generic || mainKey == left || mainKey == right) return true;
		if (requiredModifiers == null) return false;
		foreach (ushort mod in requiredModifiers)
		{
			if (mod == generic || mod == left || mod == right) return true;
		}
		return false;
	}

	private static void CollectHeldModifierKeys(List<ushort> target, ushort generic, ushort left, ushort right)
	{
		bool leftDown = (GetAsyncKeyState(left) & 0x8000) != 0;
		bool rightDown = (GetAsyncKeyState(right) & 0x8000) != 0;
		if (leftDown) target.Add(left);
		if (rightDown) target.Add(right);
		if (!leftDown && !rightDown && generic != 0 && (GetAsyncKeyState(generic) & 0x8000) != 0)
		{
			target.Add(left);
		}
	}

	private static void SuppressHeldTriggerModifiers(ModifierKeys triggerModifiers, IReadOnlyCollection<ushort>? requiredModifiers, ushort mainKey)
	{
		if (triggerModifiers == ModifierKeys.None)
		{
			return;
		}
		var toRelease = new List<ushort>(4);
		if (triggerModifiers.HasFlag(ModifierKeys.Control) && !ContainsModifierFamily(requiredModifiers, mainKey, 17, 162, 163))
		{
			CollectHeldModifierKeys(toRelease, 17, 162, 163);
		}
		if (triggerModifiers.HasFlag(ModifierKeys.Shift) && !ContainsModifierFamily(requiredModifiers, mainKey, 16, 160, 161))
		{
			CollectHeldModifierKeys(toRelease, 16, 160, 161);
		}
		if (triggerModifiers.HasFlag(ModifierKeys.Alt) && !ContainsModifierFamily(requiredModifiers, mainKey, 18, 164, 165))
		{
			CollectHeldModifierKeys(toRelease, 18, 164, 165);
		}
		if (triggerModifiers.HasFlag(ModifierKeys.Windows) && !ContainsModifierFamily(requiredModifiers, mainKey, 0, 91, 92))
		{
			CollectHeldModifierKeys(toRelease, 0, 91, 92);
		}
		if (toRelease.Count == 0)
		{
			return;
		}

		bool needsMenuMask = toRelease.Any(vk => vk is 164 or 165 or 91 or 92);
		var inputs = new List<INPUT>(toRelease.Count + (needsMenuMask ? 2 : 0));
		if (needsMenuMask)
		{
			inputs.Add(CreateKeyInput(VK_MENU_MASK, down: true));
			inputs.Add(CreateKeyInput(VK_MENU_MASK, down: false));
		}
		foreach (ushort vk in toRelease)
		{
			inputs.Add(CreateKeyInput(vk, down: false));
		}
		SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(INPUT)));
		System.Threading.Thread.Sleep(10);
	}

	private static void ExecuteSingleStep(HotkeyStep step, bool privateInput = false, ModifierKeys triggerModifiers = ModifierKeys.None)
	{
		// Ownership is local to this synchronous step. Wheel teardown and later steps
		// must never emit releases for a successfully completed input operation.
		var ownedKeys = new List<ushort>();
		void Emit(INPUT[] inputs)
		{
			uint accepted = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
			for (int i = 0; i < Math.Min(accepted, (uint)inputs.Length); i++)
			{
				var key = inputs[i].U.ki;
				if ((key.dwFlags & KEYEVENTF_KEYUP) == 0) ownedKeys.Add(key.wVk);
				else ownedKeys.Remove(key.wVk);
			}
			if (accepted != inputs.Length) throw new InvalidOperationException(I18n.T("KeyboardInputIncomplete"));
		}
		try
		{
			SuppressHeldTriggerModifiers(triggerModifiers, step.Modifiers, step.MainKey);
			var modifiers = new List<ushort>();
			var borrowed = new List<ushort>();
			foreach (ushort key in step.Modifiers)
			{
				if (IsModifierAlreadyDown(key)) borrowed.Add(key);
				else modifiers.Add(key);
			}
			// An explicit modifier tap needs its own down/up; borrowing a held key
			// would silently change the macro's meaning and releasing it would steal user input.
			if (step.MainKey == 0 && borrowed.Count > 0)
				throw new InvalidOperationException(I18n.T("KeyboardModifierHeld"));
			if (modifiers.Count > 0)
			{
				Emit(modifiers.Select(key => CreateKeyInput(key, down: true)).ToArray());
				System.Threading.Thread.Sleep(12);
			}
			if (step.MainKey != 0)
			{
				if (borrowed.Any(key => !IsModifierAlreadyDown(key)))
					throw new InvalidOperationException(I18n.T("KeyboardInputIncomplete"));
				INPUT down = CreateKeyInput(step.MainKey, down: true);
				INPUT up = CreateKeyInput(step.MainKey, down: false);
				if (step.MainKey == 44) Emit(new[] { down, up });
				else
				{
					Emit(new[] { down });
					System.Threading.Thread.Sleep(15);
					Emit(new[] { up });
				}
			}
			if (ownedKeys.Count > 0)
				Emit(ownedKeys.AsEnumerable().Reverse().Select(key => CreateKeyInput(key, down: false)).ToArray());
		}
		finally
		{
			// Compensate only downs confirmed by SendInput's accepted prefix. A failed
			// normal up gets one synchronous recovery attempt; no detached retries.
			bool incomplete = false;
			foreach (ushort key in ownedKeys.AsEnumerable().Reverse().ToArray())
			{
				try
				{
					if (SendInput(1, new[] { CreateKeyInput(key, down: false) }, Marshal.SizeOf(typeof(INPUT))) != 1)
						incomplete = true;
				}
				catch { incomplete = true; }
			}
			if (incomplete) throw new InvalidOperationException(I18n.T("KeyboardInputIncomplete"));
		}
	}

	internal static void ExecuteHotkey(string hotkeyString) => ExecuteHotkey(hotkeyString, false, ModifierKeys.None);

	internal static void ExecuteHotkey(string hotkeyString, bool privateInput) => ExecuteHotkey(hotkeyString, privateInput, ModifierKeys.None);

	internal static void ExecuteHotkey(string hotkeyString, bool privateInput, ModifierKeys triggerModifiers)
	{
		lock (s_keyboardInputGate) ExecuteHotkeyCore(hotkeyString, privateInput, triggerModifiers);
	}

	private static void ExecuteHotkeyCore(string hotkeyString, bool privateInput, ModifierKeys triggerModifiers)
	{
		if (string.IsNullOrWhiteSpace(hotkeyString))
		{
			return;
		}
		if (privateInput)
		{
			// Panel input has one validated chord; never fall back to literal text.
			if (!InputPanelHotkey.TryNormalize(hotkeyString, out string normalized)) return;
			hotkeyString = normalized;
		}

		HotkeyDetails hotkeyDetails = ParseHotkey(hotkeyString);
		if (hotkeyDetails.Modifiers.Count == 0 && hotkeyDetails.MainKey == 0)
		{
			// 如果是短的纯 ASCII 连续按键序列（例如 "UU", "US", "WASD"），发送原生虚拟按键流；
			// 其他无法识别的快捷键名或纯分隔符安全忽略，不再误退化为向焦点窗口输入文本（文本输入请走 Text 动作）。
			string rawStr = hotkeyString.Trim();
			if (rawStr.Length >= 2 && rawStr.Length <= 8 && rawStr.All(char.IsAsciiLetterOrDigit))
			{
				if (!privateInput) AppLogger.LogInfo($"Executing Key Sequence from raw token: '{rawStr}'");
				foreach (char c in rawStr)
				{
					ushort vk = MapKeyStringToVk(c.ToString());
					if (vk != 0)
					{
						ExecuteSingleStep(new HotkeyStep { MainKey = vk }, privateInput, triggerModifiers);
						System.Threading.Thread.Sleep(25);
					}
				}
				return;
			}
			if (!privateInput) AppLogger.LogWarn($"Unrecognized hotkey ignored: '{hotkeyString}'");
			return;
		}

		// 多步骤序列（包括显式步进如 "Alt, H, V, F"、连续多键如 "Alt+H+V+F"、"U+U"、"Ctrl+K, Ctrl+C" 等）
		if (hotkeyDetails.Steps.Count > 1)
		{
			if (!privateInput) AppLogger.LogInfo($"Executing Multi-Step Hotkey: '{hotkeyString}' ({hotkeyDetails.Steps.Count} steps: [{string.Join(" -> ", hotkeyDetails.Steps)}])");
			System.Threading.Thread.Sleep(15);
			for (int s = 0; s < hotkeyDetails.Steps.Count; s++)
			{
				HotkeyStep step = hotkeyDetails.Steps[s];
				ExecuteSingleStep(step, privateInput, triggerModifiers);
				if (s < hotkeyDetails.Steps.Count - 1)
				{
					int stepDelay = (step.Modifiers.Contains(164) && step.MainKey == 0) ? 35 : 25;
					System.Threading.Thread.Sleep(stepDelay);
				}
			}
			return;
		}

		// 无修饰键的多键序列回退兼容（例如 "U+U", "U+S", "A+B"）
		if (hotkeyDetails.Modifiers.Count == 0 && hotkeyDetails.SequenceKeys.Count > 1)
		{
			if (!privateInput) AppLogger.LogInfo($"Executing Key Sequence: [{string.Join(" -> ", hotkeyDetails.SequenceKeys)}]");
			foreach (ushort vk in hotkeyDetails.SequenceKeys)
			{
				ExecuteSingleStep(new HotkeyStep { MainKey = vk }, privateInput, triggerModifiers);
				System.Threading.Thread.Sleep(25);
			}
			return;
		}

		if (!privateInput) AppLogger.LogInfo($"Executing Hotkey: '{hotkeyString}' (MainKey: {hotkeyDetails.MainKey}, Modifiers: [{string.Join(",", hotkeyDetails.Modifiers)}])");
		if (privateInput && InputPanelHotkeyExecutionOverride != null)
		{
			InputPanelHotkeyExecutionOverride(hotkeyDetails);
			return;
		}

		// Keep the existing focus settling delay, then share the same ownership path
		// as a multi-step macro. Normal completion sends exactly one matching up.
		System.Threading.Thread.Sleep(10);
		HotkeyStep single = hotkeyDetails.Steps.FirstOrDefault() ?? new HotkeyStep { MainKey = hotkeyDetails.MainKey };
		if (single.Modifiers.Count == 0) single.Modifiers.AddRange(hotkeyDetails.Modifiers);
		ExecuteSingleStep(single, privateInput, triggerModifiers);
	}

	internal static void SimulateSingleKey(ushort vk) => SimulateSingleKey(vk, ModifierKeys.None);

	internal static void SimulateSingleKey(ushort vk, ModifierKeys triggerModifiers)
	{
		lock (s_keyboardInputGate)
		{
			SuppressHeldTriggerModifiers(triggerModifiers, null, vk);
			INPUT[] pInputs = new INPUT[2]
			{
				CreateKeyInput(vk, down: true),
				CreateKeyInput(vk, down: false)
			};
			SendInput(2u, pInputs, Marshal.SizeOf(typeof(INPUT)));
		}
	}

	public static void SendTextInput(string text) => SendTextInput(text, ModifierKeys.None);

	internal static void SendTextInput(string text, ModifierKeys triggerModifiers)
	{
		lock (s_keyboardInputGate) SendTextInputCore(text, triggerModifiers);
	}

	private static void SendTextInputCore(string text, ModifierKeys triggerModifiers)
	{
		if (string.IsNullOrEmpty(text)) return;
		SuppressHeldTriggerModifiers(triggerModifiers, null, 0);
		List<INPUT> inputs = new List<INPUT>();
		foreach (char c in text)
		{
			INPUT down = new INPUT { type = 1u };
			down.U.ki = new KEYBDINPUT
			{
				wVk = 0,
				wScan = (ushort)c,
				dwFlags = 4u, // KEYEVENTF_UNICODE
				time = 0u,
				dwExtraInfo = StarPieExtraInfo
			};
			INPUT up = new INPUT { type = 1u };
			up.U.ki = new KEYBDINPUT
			{
				wVk = 0,
				wScan = (ushort)c,
				dwFlags = 4u | 2u, // KEYEVENTF_UNICODE | KEYEVENTF_KEYUP
				time = 0u,
				dwExtraInfo = StarPieExtraInfo
			};
			inputs.Add(down);
			inputs.Add(up);
		}
		SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(INPUT)));
	}

	private static INPUT CreateKeyInput(ushort vk, bool down)
	{
		INPUT result = new INPUT
		{
			type = 1u
		};
		ushort scan = (ushort)MapVirtualKey((uint)vk, 0u);
		if (vk == 44) // VK_SNAPSHOT: 扫描码必须为 0，规避 PS/2 SysReq (0x54) 扫描码异常
		{
			scan = 0;
		}
		result.U.ki = new KEYBDINPUT
		{
			wVk = vk,
			wScan = scan,
			dwFlags = ((!down) ? 2u : 0u),
			time = 0u,
			dwExtraInfo = StarPieExtraInfo
		};
		if (vk == 33 || vk == 34 || vk == 35 || vk == 36 ||
		    vk == 37 || vk == 38 || vk == 39 || vk == 40 ||
		    vk == 45 || vk == 46 ||
		    vk == 91 || vk == 92 ||
		    vk == 111 ||
		    vk == 163 || vk == 165 ||
		    (vk >= 166 && vk <= 179))
		{
			result.U.ki.dwFlags |= 1u;
		}
		return result;
	}

	private static List<string> SplitKeyTokens(string token)
	{
		List<string> tokens = new List<string>();
		if (string.IsNullOrEmpty(token))
		{
			return tokens;
		}

		bool afterPlus = false;
		for (int i = 0; i < token.Length;)
		{
			if (char.IsWhiteSpace(token[i]))
			{
				i++;
				continue;
			}

			if (token[i] == '+')
			{
				if (afterPlus || tokens.Count == 0)
				{
					tokens.Add("+");
					afterPlus = false;
				}
				else
				{
					afterPlus = true;
				}
				i++;
				continue;
			}

			int start = i;
			while (i < token.Length && !char.IsWhiteSpace(token[i]) && token[i] != '+')
			{
				i++;
			}
			tokens.Add(token.Substring(start, i - start));
			afterPlus = false;
		}

		return tokens;
	}

	private static List<string> SplitHotkeySteps(string normalized, out bool hasStepSeparator)
	{
		List<string> chunks = new List<string>();
		hasStepSeparator = false;
		if (normalized == "," || normalized == ";")
		{
			chunks.Add(normalized);
			return chunks;
		}

		int chunkStart = 0;
		bool chunkHasToken = false;
		bool expectKeyAfterPlus = false;

		void Flush(int end)
		{
			string part = normalized.Substring(chunkStart, end - chunkStart).Trim();
			if (part.Length > 0)
			{
				chunks.Add(part);
			}
		}

		for (int i = 0; i < normalized.Length; i++)
		{
			char c = normalized[i];
			if (char.IsWhiteSpace(c))
			{
				continue;
			}

			// 紧邻 '->' 优先识别为步进分隔符（如 "Ctrl+->X" 拆为 "Ctrl+" 与 "X"；要发送减号请用 "Ctrl + - > X" 或 "Ctrl+-->X"）
			int sepLen = 0;
			if (c == '-' && i + 1 < normalized.Length && normalized[i + 1] == '>')
			{
				sepLen = 2;
			}
			else if (c == '>' || ((c == ',' || c == ';') && !expectKeyAfterPlus))
			{
				sepLen = 1;
			}
			if (sepLen > 0)
			{
				hasStepSeparator = true;
				Flush(i);
				i += sepLen - 1;
				chunkStart = i + 1;
				chunkHasToken = false;
				expectKeyAfterPlus = false;
				continue;
			}

			if (c == '+')
			{
				bool isLiteralPlus = expectKeyAfterPlus || !chunkHasToken;
				chunkHasToken = true;
				expectKeyAfterPlus = !isLiteralPlus;
				continue;
			}

			chunkHasToken = true;
			expectKeyAfterPlus = false;
		}

		Flush(normalized.Length);
		return chunks;
	}

	public static HotkeyStep ParseHotkeyStepToken(string token)
	{
		HotkeyStep step = new HotkeyStep { RawToken = token };
		List<string> pieces = SplitKeyTokens(token);
		foreach (string piece in pieces)
		{
			string lower = piece.Trim().ToLowerInvariant();
			switch (lower)
			{
				case "ctrl":
				case "control":
				case "lctrl":
				case "rctrl":
					if (!step.Modifiers.Contains(162)) step.Modifiers.Add(162);
					break;
				case "shift":
				case "lshift":
				case "rshift":
					if (!step.Modifiers.Contains(160)) step.Modifiers.Add(160);
					break;
				case "alt":
				case "menu":
				case "lalt":
				case "ralt":
					if (!step.Modifiers.Contains(164)) step.Modifiers.Add(164);
					break;
				case "win":
				case "lwin":
				case "rwin":
				case "windows":
					if (!step.Modifiers.Contains(91)) step.Modifiers.Add(91);
					break;
				default:
					ushort vk = MapKeyStringToVk(lower);
					if (vk != 0)
					{
						step.MainKey = vk;
					}
					break;
			}
		}
		return step;
	}

	public static HotkeyDetails ParseHotkey(string hotkeyString)
	{
		HotkeyDetails details = new HotkeyDetails();
		if (string.IsNullOrWhiteSpace(hotkeyString))
		{
			return details;
		}

		string normalized = hotkeyString.Trim();

		// 1. 如果包含显式步进分隔符（逗号 ','、分号 ';'、'->' 或 '>'，排除作为主键的 "Ctrl + ," / "Ctrl + ;" 等）
		List<string> chunks = SplitHotkeySteps(normalized, out bool hasStepSeparator);
		if (hasStepSeparator)
		{
			foreach (string chunk in chunks)
			{
				HotkeyStep step = ParseHotkeyStepToken(chunk);
				if (step.Modifiers.Count == 0 && step.MainKey == 0)
				{
					continue;
				}
				details.Steps.Add(step);
				foreach (ushort mod in step.Modifiers)
				{
					if (!details.Modifiers.Contains(mod)) details.Modifiers.Add(mod);
				}
				if (step.MainKey != 0)
				{
					details.MainKey = step.MainKey;
					details.SequenceKeys.Add(step.MainKey);
				}
			}
			return details;
		}

		// 2. 无显式步进分隔符：解析以 '+' 或空格分隔的按键（保留字面量 '+' 主键）
		List<string> tokens = SplitKeyTokens(normalized);
		List<ushort> detectedModifiers = new List<ushort>();
		List<ushort> detectedMainKeys = new List<ushort>();
		List<string> rawNonModifiers = new List<string>();

		for (int i = 0; i < tokens.Count; i++)
		{
			string text = tokens[i].Trim().ToLowerInvariant();
			switch (text)
			{
				case "ctrl":
				case "control":
				case "lctrl":
				case "rctrl":
					if (!detectedModifiers.Contains(162)) detectedModifiers.Add(162);
					break;
				case "shift":
				case "lshift":
				case "rshift":
					if (!detectedModifiers.Contains(160)) detectedModifiers.Add(160);
					break;
				case "alt":
				case "menu":
				case "lalt":
				case "ralt":
					if (!detectedModifiers.Contains(164)) detectedModifiers.Add(164);
					break;
				case "win":
				case "lwin":
				case "rwin":
				case "windows":
					if (!detectedModifiers.Contains(91)) detectedModifiers.Add(91);
					break;
				default:
					ushort vk = MapKeyStringToVk(text);
					if (vk != 0)
					{
						detectedMainKeys.Add(vk);
						rawNonModifiers.Add(tokens[i]);
					}
					break;
			}
		}

		// 2.1 若包含多个非修饰键（如 "Alt+H+V+F"、"U+U"、"A+B+C"），自动按步进序列解析
		if (detectedMainKeys.Count > 1)
		{
			// 如果首项是修饰键（如 Alt），则将其作为第 1 步，后续每一个键作为独立步
			if (detectedModifiers.Count > 0 && tokens.Count > detectedMainKeys.Count)
			{
				string firstLower = tokens[0].Trim().ToLowerInvariant();
				bool firstIsMod = (firstLower == "alt" || firstLower == "menu" || firstLower == "ctrl" || firstLower == "shift" || firstLower == "win");
				if (firstIsMod)
				{
					// 第一步：轻敲修饰键（如 Alt 唤醒 Ribbon KeyTips）
					HotkeyStep modStep = new HotkeyStep { RawToken = tokens[0] };
					modStep.Modifiers.AddRange(detectedModifiers);
					details.Steps.Add(modStep);

					// 后续步：每个非修饰键作为独立步（如 H -> V -> F）
					for (int k = 0; k < detectedMainKeys.Count; k++)
					{
						HotkeyStep keyStep = new HotkeyStep
						{
							MainKey = detectedMainKeys[k],
							RawToken = rawNonModifiers[k]
						};
						details.Steps.Add(keyStep);
					}
				}
				else
				{
					// 若修饰键与主键混合，第一步组合，后续单键
					HotkeyStep firstComboStep = new HotkeyStep { RawToken = tokens[0] };
					firstComboStep.Modifiers.AddRange(detectedModifiers);
					firstComboStep.MainKey = detectedMainKeys[0];
					details.Steps.Add(firstComboStep);

					for (int k = 1; k < detectedMainKeys.Count; k++)
					{
						HotkeyStep keyStep = new HotkeyStep
						{
							MainKey = detectedMainKeys[k],
							RawToken = rawNonModifiers[k]
						};
						details.Steps.Add(keyStep);
					}
				}
			}
			else
			{
				// 无修饰键的多键序列（如 "U+U", "A+B+C"）
				for (int k = 0; k < detectedMainKeys.Count; k++)
				{
					HotkeyStep keyStep = new HotkeyStep
					{
						MainKey = detectedMainKeys[k],
						RawToken = rawNonModifiers[k]
					};
					details.Steps.Add(keyStep);
				}
			}

			details.Modifiers.AddRange(detectedModifiers);
			details.SequenceKeys.AddRange(detectedMainKeys);
			details.MainKey = detectedMainKeys.LastOrDefault();
			return details;
		}

		// 2.2 常规单步快捷键（如 "Ctrl+C", "Win+Shift+S", "Alt+F4", "Shift+Alt"）
		HotkeyStep singleStep = new HotkeyStep { RawToken = normalized };
		singleStep.Modifiers.AddRange(detectedModifiers);
		if (detectedMainKeys.Count == 1)
		{
			singleStep.MainKey = detectedMainKeys[0];
		}
		details.Steps.Add(singleStep);
		details.Modifiers.AddRange(detectedModifiers);
		if (detectedMainKeys.Count == 1)
		{
			details.MainKey = detectedMainKeys[0];
			details.SequenceKeys.Add(detectedMainKeys[0]);
		}
		return details;
	}

	private static ushort MapKeyStringToVk(string keyToken)
	{
		if (string.IsNullOrEmpty(keyToken))
		{
			return 0;
		}
		string text = keyToken.ToLower().Trim();
		if (text.StartsWith("d") && text.Length == 2 && char.IsDigit(text[1]))
		{
			return (ushort)text[1];
		}
		if (text.Length == 1)
		{
			char c = text[0];
			if (c >= 'a' && c <= 'z')
			{
				return (ushort)(65 + (c - 97));
			}
			if (c >= '0' && c <= '9')
			{
				return c;
			}
			switch (c)
			{
			case ';':
				return 186;
			case '+':
			case '=':
				return 187;
			case ',':
				return 188;
			case '-':
				return 189;
			case '.':
				return 190;
			case '/':
				return 191;
			case '`':
				return 192;
			case '[':
				return 219;
			case '\\':
				return 220;
			case ']':
				return 221;
			case '\'':
				return 222;
			}
		}
		if (text.StartsWith("f") && int.TryParse(text.Substring(1), out var result) && result >= 1 && result <= 24)
		{
			return (ushort)(112 + (result - 1));
		}
		if (text.StartsWith("num") || text.StartsWith("numpad"))
		{
			string text2 = text.Replace("numpad", "").Replace("num", "");
			if (int.TryParse(text2, out var result2) && result2 >= 0 && result2 <= 9)
			{
				return (ushort)(96 + result2);
			}
			switch (text2)
			{
			case "add":
			case "plus":
			case "+":
				return 107;
			case "subtract":
			case "minus":
			case "-":
				return 109;
			case "multiply":
			case "star":
			case "*":
				return 106;
			case "divide":
			case "slash":
			case "/":
				return 111;
			case "decimal":
			case "dot":
			case ".":
				return 110;
			}
		}
		switch (text)
		{
		case "left":
			return 37;
		case "up":
			return 38;
		case "right":
			return 39;
		case "down":
			return 40;
		case "home":
			return 36;
		case "end":
			return 35;
		case "pgup":
		case "prior":
		case "pageup":
			return 33;
		case "pgdn":
		case "next":
		case "pagedown":
			return 34;
		case "ins":
		case "insert":
			return 45;
		case "del":
		case "delete":
			return 46;
		case "back":
		case "backspace":
			return 8;
		case "tab":
			return 9;
		case "enter":
		case "return":
			return 13;
		case "esc":
		case "escape":
			return 27;
		case "space":
		case "spacebar":
			return 32;
		case "prtscn":
		case "prtsc":
		case "prntscrn":
		case "snapshot":
		case "printscreen":
		case "print_screen":
		case "print screen":
		case "print":
			return 44;
		case "pause":
			return 19;
		case "clear":
			return 12;
		case "apps":
			return 93;
		case "sleep":
			return 95;
		case "capslock":
			return 20;
		case "scroll":
		case "scrolllock":
			return 145;
		case "numlock":
			return 144;
		case "plus":
			return 187;
		case "minus":
			return 189;
		case "comma":
			return 188;
		case "dot":
		case "period":
			return 190;
		case "slash":
			return 191;
		case "backslash":
			return 220;
		case "semicolon":
			return 186;
		case "quote":
			return 222;
		case "bracketleft":
		case "openbracket":
			return 219;
		case "bracketright":
		case "closebracket":
			return 221;
		case "tilde":
		case "backquote":
			return 192;
		case "volumeup":
			return 175;
		case "volumedown":
			return 174;
		case "mute":
		case "volumemute":
			return 173;
		case "playpause":
		case "mediaplaypause":
			return 179;
		case "nexttrack":
		case "medianext":
		case "medianexttrack":
			return 176;
		case "mediaprev":
		case "prevtrack":
		case "mediaprevioustrack":
			return 177;
		case "stopmedia":
		case "mediastop":
			return 178;
		case "browserback":
			return 166;
		case "browserforward":
			return 167;
		case "browserrefresh":
			return 168;
		case "browserstop":
			return 169;
		case "browsersearch":
			return 170;
		case "browserfavorites":
			return 171;
		case "browserhome":
			return 172;
		default:
			return 0;
		}
	}
}
