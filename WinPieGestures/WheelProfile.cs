using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace WinPieGestures;

public class WheelProfile : INotifyPropertyChanged
{
	private string _processName = "Global";
	private string? _displayName;
	private string? _boundProcesses;
	private List<string> _tags = new();

	public List<string> Tags
	{
		get => _tags;
		set => _tags = value ?? new();
	}
	private bool _useApplicationContext = true;

	/// <summary>Missing on legacy profiles means application-scoped routing.</summary>
	public bool UseApplicationContext
	{
		get => _useApplicationContext;
		set
		{
			if (_useApplicationContext == value) return;
			_useApplicationContext = value;
			OnPropertyChanged(nameof(UseApplicationContext));
			OnPropertyChanged(nameof(DisplayTitle));
				OnPropertyChanged(nameof(FriendlyName));
		}
	}

	/// <summary>An explicitly cleared list must not reactivate the legacy name fallback.</summary>
	public bool HasExplicitProcessBindings { get; set; }

	/// <summary>Optional local icon hint, loaded only by the settings UI.</summary>
	public string? ApplicationIconPath { get; set; }

	/// <summary>Optional built-in or imported SVG for the profile’s settings icon.</summary>
	public string? IconKey { get; set; }

	[System.Text.Json.Serialization.JsonExtensionData]
	public Dictionary<string, System.Text.Json.JsonElement>? Extras { get; set; }

	[System.Text.Json.Serialization.JsonIgnore]
	public string FriendlyName => !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName.Trim() :
		string.Equals(ProcessName, "Global", StringComparison.OrdinalIgnoreCase) ? I18n.T("GlobalProfileDefault") : ProcessName;

	public string ProcessName
	{
		get => _processName;
		set
		{
			if (_processName != value)
			{
				_processName = value;
				OnPropertyChanged(nameof(ProcessName));
				OnPropertyChanged(nameof(DisplayName));
				OnPropertyChanged(nameof(DisplayTitle));
				OnPropertyChanged(nameof(FriendlyName));
			}
		}
	}

	/// <summary>方案友好显示名称（如：Photoshop 图像处理、剪映专业版、代码开发）</summary>
	public string? DisplayName
	{
		get => _displayName;
		set
		{
			if (_displayName != value)
			{
				_displayName = value;
				OnPropertyChanged(nameof(DisplayName));
				OnPropertyChanged(nameof(DisplayTitle));
				OnPropertyChanged(nameof(FriendlyName));
			}
		}
	}

	/// <summary>绑定的目标程序进程名称列表（支持逗号或分号分隔，如 "photoshop.exe" 或 "chrome.exe, msedge.exe"）</summary>
	public string? BoundProcesses
	{
		get => _boundProcesses;
		set
		{
			if (_boundProcesses != value)
			{
				_boundProcesses = value;
				OnPropertyChanged(nameof(BoundProcesses));
				OnPropertyChanged(nameof(DisplayTitle));
				OnPropertyChanged(nameof(FriendlyName));
			}
		}
	}

	/// <summary>
	/// 可选的应用专属唤醒触发键。为 null 时保留旧的进程/全局触发路由；
	/// 非 null 时必须与目标进程和规范化物理按键同时匹配。
	/// </summary>
	public TriggerConfig? ActivationTrigger { get; set; }

	/// <summary>下拉框或列表呈现标题（如 "剪映 (jianyingpro.exe)" 或 "Global (全局默认)"）</summary>
	[System.Text.Json.Serialization.JsonIgnore]
	public string DisplayTitle
	{
		get
		{
			if (string.Equals(ProcessName, "Global", StringComparison.OrdinalIgnoreCase))
			{
				return $"🌐 {FriendlyName}";
			}
			if (!UseApplicationContext) return $"🌐 {FriendlyName} · {I18n.T("ParallelProfileMode")}";
			string name = !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName.Trim() : ProcessName.Trim();
			string procs = !string.IsNullOrWhiteSpace(BoundProcesses) ? BoundProcesses.Trim() : ProcessName.Trim();
			if (string.Equals(name, procs, StringComparison.OrdinalIgnoreCase))
			{
				return $"🖥️ {name}";
			}
			return $"🖥️ {name} ({procs})";
		}
	}

	public int SectorCount { get; set; } = 8;

	public List<ActionItem> Actions { get; set; } = new List<ActionItem>();

	/// <summary>中心核心圆死区动作（在外甩脱离取消开启时，松开光标于中心死区触发）</summary>
	public ActionItem? CenterAction { get; set; }

	/// <summary>是否启用中心核心圆动作</summary>
	public bool EnableCenterAction { get; set; } = false;

	/// <summary>多层轮盘层级列表（支持无限多层独立配置）</summary>
	public List<WheelLayer> Layers { get; set; } = new List<WheelLayer>();

	/// <summary>当前活跃的轮盘层级索引（默认 0 = 第 1 层）</summary>
	public int ActiveLayerIndex { get; set; } = 0;

	public event PropertyChangedEventHandler? PropertyChanged;

	internal bool RemoveLayer(WheelLayer layer)
	{
		if (layer == null || Layers == null) return false;
		int index = Layers.IndexOf(layer);
		if (index < 0 || Layers.Count <= 1) return false;
		// The legacy scheme trigger belonged to the original first layer. Deleting
		// that layer must not silently transfer a hidden trigger to its successor.
		if (index == 0) ActivationTrigger = null;
		layer.ActivationTrigger = null;
		LayerHierarchyHelper.PromoteChildrenOnDelete(this, layer);
		Layers.RemoveAt(index);
		ActiveLayerIndex = Math.Clamp(ActiveLayerIndex - (index <= ActiveLayerIndex ? 1 : 0), 0, Layers.Count - 1);
		SyncRootPropertiesFromActiveLayer();
		return true;
	}

	protected void OnPropertyChanged(string propertyName)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
	}

	/// <summary>
	/// 确保 Layers 至少包含一个有效层；若旧配置未包含 Layers，自动无损迁移根属性为第 1 层；
	/// 校验并自愈各层动作完整性，防止因反序列化空列表导致层级覆盖与动作丢失。
	/// </summary>
	public void EnsureLayers()
	{
		if (Layers == null)
		{
			Layers = new List<WheelLayer>();
		}
		if (Layers.Count == 0)
		{
			WheelLayer layer0 = new WheelLayer
			{
				Name = "第 1 层",
				SectorCount = this.SectorCount > 0 ? this.SectorCount : 8,
				CenterAction = this.CenterAction?.Clone(),
				EnableCenterAction = this.EnableCenterAction,
				Actions = new List<ActionItem>()
			};
			if (this.Actions != null && this.Actions.Count > 0)
			{
				int sCount = layer0.SectorCount;
				int takeCount = Math.Min(this.Actions.Count, sCount);
				for (int i = 0; i < takeCount; i++)
				{
					layer0.Actions.Add(this.Actions[i]?.Clone() ?? new ActionItem { Type = "Hotkey", Name = $"动作 {i + 1}", Parameter = "" });
				}
				while (layer0.Actions.Count < sCount)
				{
					layer0.Actions.Add(new ActionItem { Type = "Hotkey", Name = $"动作 {layer0.Actions.Count + 1}", Parameter = "" });
				}
			}
			else
			{
				for (int i = 0; i < layer0.SectorCount; i++)
				{
					layer0.Actions.Add(new ActionItem { Type = "Hotkey", Name = $"动作 {i + 1}", Parameter = "" });
				}
			}
			Layers.Add(layer0);
		}
		else if (Layers.Count == 1 && !ReferenceEquals(Actions, Layers[0].Actions) &&
			(Layers[0].Actions == null || Layers[0].Actions.All(a => !(a?.SubActions?.Count > 0) &&
				(string.IsNullOrEmpty(a?.Type) || (a.Type == "Hotkey" && string.IsNullOrEmpty(a.Parameter) &&
					string.IsNullOrEmpty(a.InheritAppIconPath))))))
		{
			// 自愈保护：若仅有第 1 层且层内动作全空，但根属性 Actions 中存在真实自定义配置，则无损同步给第 1 层
			if (this.Actions != null && this.Actions.Count > 0 && this.Actions.Any(a => a?.IsWheelPortal == true || !string.IsNullOrEmpty(a?.Parameter) || !string.IsNullOrEmpty(a?.InheritAppIconPath) || a?.SubActions is { Count: > 0 }))
			{
				Layers[0].Actions = new List<ActionItem>();
				int sCount = Layers[0].SectorCount;
				int takeCount = Math.Min(this.Actions.Count, sCount);
				for (int i = 0; i < takeCount; i++)
				{
					Layers[0].Actions.Add(this.Actions[i]?.Clone() ?? new ActionItem { Type = "Hotkey", Name = $"动作 {i + 1}", Parameter = "" });
				}
				while (Layers[0].Actions.Count < sCount)
				{
					Layers[0].Actions.Add(new ActionItem { Type = "Hotkey", Name = $"动作 {Layers[0].Actions.Count + 1}", Parameter = "" });
				}
			}
		}

		// 确保每一层均具备合法结构、有效扇区数与非空动作列表
		for (int l = 0; l < Layers.Count; l++)
		{
			var layer = Layers[l];
			if (string.IsNullOrWhiteSpace(layer.Name))
			{
				layer.Name = $"第 {l + 1} 层";
			}
			if (layer.SectorCount != 4 && layer.SectorCount != 8 && layer.SectorCount != 12)
			{
				layer.SectorCount = (this.SectorCount is 4 or 8 or 12) ? this.SectorCount : 8;
			}
			if (layer.Actions == null)
			{
				layer.Actions = new List<ActionItem>();
			}
			if (layer.Actions.Count > layer.SectorCount)
			{
				layer.Actions = layer.Actions.Take(layer.SectorCount).ToList();
			}
			while (layer.Actions.Count < layer.SectorCount)
			{
				layer.Actions.Add(new ActionItem
				{
					Type = "Hotkey",
					Name = $"动作 {layer.Actions.Count + 1}",
					Parameter = ""
				});
			}
			for (int a = 0; a < layer.Actions.Count; a++)
			{
				if (layer.Actions[a] == null)
				{
					layer.Actions[a] = new ActionItem { Type = "Hotkey", Name = $"动作 {a + 1}", Parameter = "" };
				}
				else
				{
					if (string.IsNullOrEmpty(layer.Actions[a].Type))
					{
						layer.Actions[a].Type = "Hotkey";
						if (string.IsNullOrEmpty(layer.Actions[a].Name))
						{
							layer.Actions[a].Name = $"动作 {a + 1}";
						}
					}
					layer.Actions[a].SubActions ??= new List<ActionItem>();
				}
			}
			layer.SectorCountSnapshots = WheelLayer.CloneSectorCountSnapshots(layer.SectorCountSnapshots);
		}

		if (ActiveLayerIndex < 0 || ActiveLayerIndex >= Layers.Count)
		{
			ActiveLayerIndex = 0;
		}
		SyncRootPropertiesFromActiveLayer();
	}

	/// <summary>将当前活跃层的数据同步到根属性（保证旧有读取逻辑 100% 兼容）</summary>
	public void SyncRootPropertiesFromActiveLayer()
	{
		if (Layers != null && ActiveLayerIndex >= 0 && ActiveLayerIndex < Layers.Count)
		{
			WheelLayer current = Layers[ActiveLayerIndex];
			this.SectorCount = current.SectorCount;
			this.Actions = current.Actions;
			this.CenterAction = current.CenterAction;
			this.EnableCenterAction = current.EnableCenterAction;
		}
	}

	/// <summary>将根属性的变更同步写回当前活跃层</summary>
	public void SyncActiveLayerFromRootProperties()
	{
		if (Layers != null && ActiveLayerIndex >= 0 && ActiveLayerIndex < Layers.Count)
		{
			WheelLayer current = Layers[ActiveLayerIndex];
			current.SectorCount = this.SectorCount;
			current.Actions = this.Actions;
			current.CenterAction = this.CenterAction;
			current.EnableCenterAction = this.EnableCenterAction;
		}
	}

	public WheelLayer GetActiveLayer()
	{
		EnsureLayers();
		return Layers[ActiveLayerIndex];
	}

	public WheelProfile Clone(string newProcessName, string? newDisplayName = null, string? newBoundProcesses = null)
	{
		EnsureLayers();
		WheelProfile clone = new WheelProfile
		{
			ProcessName = newProcessName,
			DisplayName = newDisplayName ?? this.DisplayName,
			BoundProcesses = newBoundProcesses ?? (this.HasExplicitProcessBindings ? this.BoundProcesses : (!string.IsNullOrWhiteSpace(this.BoundProcesses) ? this.BoundProcesses : (string.Equals(this.ProcessName, "Global", StringComparison.OrdinalIgnoreCase) ? "" : this.ProcessName))),
			UseApplicationContext = this.UseApplicationContext,
			HasExplicitProcessBindings = this.HasExplicitProcessBindings,
			ApplicationIconPath = this.ApplicationIconPath,
			IconKey = this.IconKey,
			Extras = Extras == null ? null : new(Extras),
			Tags = new List<string>(Tags),
			ActivationTrigger = this.ActivationTrigger?.Clone(),
			SectorCount = this.SectorCount,
			EnableCenterAction = this.EnableCenterAction,
			CenterAction = this.CenterAction?.Clone(),
			ActiveLayerIndex = this.ActiveLayerIndex,
			Actions = new List<ActionItem>(),
			Layers = new List<WheelLayer>()
		};
		foreach (var layer in this.Layers)
		{
			clone.Layers.Add(layer.Clone());
		}
		PortalReferenceAnalyzer.RemapClonedLayers(this, clone);
		clone.SyncRootPropertiesFromActiveLayer();
		return clone;
	}

	/// <summary>
	/// 判断某个动作项是否被用户真实配置过（非留空、非默认未命名占位符、非继承类型、非 None 禁用）
	/// </summary>
	public static bool IsActionConfigured(ActionItem? action)
	{
		if (action == null) return false;
		if (string.IsNullOrEmpty(action.Type)) return false;
		if (string.Equals(action.Type, "Inherit", StringComparison.OrdinalIgnoreCase)) return false;
		if (string.Equals(action.Type, "None", StringComparison.OrdinalIgnoreCase)) return false;

		// 检查是否仅为默认占位未配置热键
		if (string.Equals(action.Type, "Hotkey", StringComparison.OrdinalIgnoreCase))
		{
			if (action.OverrideGlobalMenu) return true;
			bool hasParam = !string.IsNullOrWhiteSpace(action.Parameter);
			bool hasAppIcon = !string.IsNullOrWhiteSpace(action.InheritAppIconPath);
			bool hasSvg = !string.IsNullOrWhiteSpace(action.CustomIconSvg);
			bool hasIconKey = !string.IsNullOrWhiteSpace(action.IconKey);
			bool hasSub = action.SubActions != null && action.SubActions.Any(s => IsActionConfigured(s));

			// 「有自定义名」= 名字非空且不是系统填的占位名。判据收归一处，
			// 别在这里再抄一份中文字面量 —— 原先是 StartsWith("动作 ") + 两个 Equals，
			// 那套字面量与真正被填进去的默认名（I18n 词条值）从来没有对齐过。
			bool hasCustomName = !ActionNameDefaults.IsAutoFilled(action.Name);
			if (!hasParam && !hasAppIcon && !hasSvg && !hasIconKey && !hasSub && !hasCustomName)
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// 获取当前方案在指定层、指定槽位及子槽位上的最终生效动作（若当前专属方案未配置且开启了全局继承，则级联继承 Global 对应层/方位的动作）
	/// </summary>
	public ActionItem? GetEffectiveAction(int sectorIndex, int subSectorIndex = -1, WheelProfile? globalProfile = null, int layerIndex = -1)
	{
		if (sectorIndex < 0) return null;

		EnsureLayers();
		int actualLayerIndex = (layerIndex >= 0 && layerIndex < Layers.Count) ? layerIndex : ActiveLayerIndex;
		WheelLayer localLayer = (actualLayerIndex >= 0 && actualLayerIndex < Layers.Count) ? Layers[actualLayerIndex] : GetActiveLayer();
		var localActions = localLayer.Actions ?? this.Actions;

		ActionItem? localAction = (localActions != null && sectorIndex < localActions.Count) ? localActions[sectorIndex] : null;

		// 1. 如果是 Global 方案自身，直接读取本地动作（只要不是 None 禁用即返回）
		if (string.Equals(ProcessName, "Global", StringComparison.OrdinalIgnoreCase))
		{
			if (localAction == null) return null;
			if (string.Equals(localAction.Type, "None", StringComparison.OrdinalIgnoreCase)) return null;
			if (subSectorIndex >= 0)
			{
				if (localAction.InlineSubActions is { } children && subSectorIndex < children.Count)
				{
					var sub = children[subSectorIndex];
					if (sub != null && !string.Equals(sub.Type, "None", StringComparison.OrdinalIgnoreCase))
					{
						return sub;
					}
				}
				return null;
			}
			return localAction;
		}

		// 2. 如果本地专属槽位配置了有效动作
		if (IsActionConfigured(localAction))
		{
			if (subSectorIndex >= 0)
			{
				if (localAction!.InlineSubActions is { } children && subSectorIndex < children.Count)
				{
					var sub = children[subSectorIndex];
					if (IsActionConfigured(sub))
					{
						return sub;
					}
				}
				return null; // 本地专属已明确配置有效主动作，未配置的子槽位不串挂全局无关动作
			}
			else
			{
				return localAction;
			}
		}

		// 3. 如果本地明确指定为 None (禁用)，则直接返回 null，不继承全局
		if (localAction != null && string.Equals(localAction.Type, "None", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		// 4. 若开启了全局继承，且当前槽位留空，尝试回退继承 Global 方案对应层/对应槽位
		if (ConfigManager.CurrentConfig?.EnableGlobalInheritance == true)
		{
			globalProfile ??= ConfigManager.GetGlobalProfile();
			if (globalProfile != null && !ReferenceEquals(this, globalProfile))
			{
				globalProfile.EnsureLayers();
				if (globalProfile.Layers != null && globalProfile.Layers.Count > 0)
				{
					// 同层优先对应继承：若全局方案拥有相同序号的层，优先对应继承该层；若全局层数较少，则优雅回退至全局第 1 层 (Layers[0])
					int targetGlobalLayerIdx = (actualLayerIndex >= 0 && actualLayerIndex < globalProfile.Layers.Count)
						? actualLayerIndex
						: 0;
					WheelLayer globalLayer = globalProfile.Layers[targetGlobalLayerIdx];
					var globalActions = globalLayer.Actions ?? globalProfile.Actions;
					int globalSectorCount = globalLayer.SectorCount > 0 ? globalLayer.SectorCount : globalProfile.SectorCount;
					int mySectorCount = localLayer.SectorCount > 0 ? localLayer.SectorCount : this.SectorCount;

					if (globalActions != null && globalActions.Count > 0)
					{
						int targetGlobalIndex = MapInheritedSector(sectorIndex, mySectorCount, globalSectorCount);

						if (targetGlobalIndex >= 0 && targetGlobalIndex < globalActions.Count)
						{
							ActionItem? globalAction = globalActions[targetGlobalIndex];
							if (IsActionConfigured(globalAction))
							{
								if (subSectorIndex >= 0 && globalAction!.InlineSubActions is { } children && subSectorIndex < children.Count)
								{
									var globalSub = children[subSectorIndex];
									if (IsActionConfigured(globalSub))
									{
										var clonedSub = globalSub.Clone();
										clonedSub.IsInherited = true;
										return clonedSub;
									}
								}
								else if (subSectorIndex < 0)
								{
									var cloned = globalAction!.Clone();
									cloned.IsInherited = true;
									return cloned;
								}
							}
						}
					}
				}
			}
		}

		return IsActionConfigured(localAction) ? localAction : null;
	}

	internal static int MapInheritedSector(int index, int localCount, int globalCount)
	{
		if (localCount == globalCount || localCount <= 0 || globalCount <= 0) return index;
		double angle = index * (360.0 / localCount);
		return (int)Math.Round(angle / (360.0 / globalCount)) % globalCount;
	}

	/// <summary>Resolve a menu path within one effective root, using the local layer's depth limit.</summary>
	public ActionItem? GetEffectiveMenuAction(IReadOnlyList<int> path, WheelProfile? globalProfile = null, int layerIndex = -1)
	{
		if (path == null || path.Count is < 1 or > 5 || path[0] < 0 || layerIndex < -1) return null;
		EnsureLayers();
		int index = layerIndex < 0 ? ActiveLayerIndex : layerIndex;
		if ((uint)index >= (uint)Layers.Count || path.Count > Layers[index].EffectiveMaxMenuDepth ||
			path[0] >= Layers[index].SectorCount) return null;
		ActionItem? node = GetEffectiveAction(path[0], -1, globalProfile, index);
		if (Layers[index].ActiveFixedRings is { } menu && path.Count > 2)
		{
			if (!IsActionConfigured(node)) return null;
			if (node!.InlineSubActions is not { } children || (uint)path[1] >= (uint)children.Count ||
				!IsActionConfigured(children[path[1]])) return null;
			node = children[path[1]];
			int parent = FixedRingMenu.SecondaryKey(path[0], path[1]);
			for (int i = 2; i < path.Count; i++)
			{
				if (node?.IsWheelPortal == true || (uint)path[i] >= (uint)menu.GetCount(i + 1) ||
					menu.GetSlot(i + 1, path[i]) is not { } slot || slot.ParentIndex != parent) return null;
				node = slot.Action;
				parent = path[i];
			}
			return node;
		}
		bool inherited = node?.IsInherited == true;
		for (int i = 1; i < path.Count; i++)
		{
			if (!IsActionConfigured(node) || node!.InlineSubActions is not { } children ||
				(uint)path[i] >= (uint)children.Count) return null;
			node = children[path[i]];
		}
		if (!IsActionConfigured(node)) return null;
		// An inherited root and its descendants are already a detached clone.
		if (inherited) node!.IsInherited = true;
		return node;
	}

	/// <summary>
	/// 获取中心死区生效动作（支持按层从 Global 对应层继承）
	/// </summary>
	public ActionItem? GetEffectiveCenterAction(WheelProfile? globalProfile = null, int layerIndex = -1)
	{
		EnsureLayers();
		int actualLayerIndex = (layerIndex >= 0 && layerIndex < Layers.Count) ? layerIndex : ActiveLayerIndex;
		WheelLayer localLayer = (actualLayerIndex >= 0 && actualLayerIndex < Layers.Count) ? Layers[actualLayerIndex] : GetActiveLayer();
		bool localEnableCenter = localLayer.EnableCenterAction;
		ActionItem? localCenter = localLayer.CenterAction ?? this.CenterAction;

		if (localEnableCenter && localCenter is { IsWheelPortal: false } && !string.Equals(localCenter.Type, "None", StringComparison.OrdinalIgnoreCase))
		{
			return localCenter;
		}

		if (string.Equals(ProcessName, "Global", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		if (ConfigManager.CurrentConfig?.EnableGlobalInheritance == true)
		{
			globalProfile ??= ConfigManager.GetGlobalProfile();
			if (globalProfile != null && !ReferenceEquals(this, globalProfile))
			{
				globalProfile.EnsureLayers();
				if (globalProfile.Layers != null && globalProfile.Layers.Count > 0)
				{
					int targetGlobalLayerIdx = (actualLayerIndex >= 0 && actualLayerIndex < globalProfile.Layers.Count)
						? actualLayerIndex
						: 0;
					WheelLayer globalLayer = globalProfile.Layers[targetGlobalLayerIdx];
					bool globalEnableCenter = globalLayer.EnableCenterAction;
					ActionItem? globalCenter = globalLayer.CenterAction;

					if (globalEnableCenter && globalCenter is { IsWheelPortal: false } && !string.Equals(globalCenter.Type, "None", StringComparison.OrdinalIgnoreCase))
					{
						var cloned = globalCenter.Clone();
						cloned.IsInherited = true;
						return cloned;
					}
				}
			}
		}

		return null;
	}

	public override string ToString()
	{
		return DisplayTitle;
	}
}
