using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfButton = System.Windows.Controls.Button;
using WpfBrush = System.Windows.Media.Brush;

namespace WinPieGestures;

public partial class SettingsWindow
{
    private sealed class RingPillEntry
    {
        public required Border Container { get; init; }
        public required WpfButton SelectBtn { get; init; }
        public Border? Divider { get; init; }
        public WpfButton? CloseBtn { get; init; }
        public required int Level { get; init; }
        public required string AutomationId { get; init; }
    }

    private bool _ringBarShowExtendedInSimple;
    private bool _syncingAppearanceAnim;
    private bool _isTriggerAdvancedSearchRevealed;
    private string _appearanceSectionFilter = "all";
    private List<RingPillEntry>? _ringPillEntries;
    private bool _ringBarRefreshing;

    private void LocalizeSettingsUx()
    {
        if (ConfigModeSimpleRadio != null) ConfigModeSimpleRadio.Content = I18n.T("SettingsUxModeSimple");
        if (ConfigModeProRadio != null) ConfigModeProRadio.Content = I18n.T("SettingsUxModeExpert");
        if (BottomNoteText != null) BottomNoteText.Text = I18n.T("SettingsUxBottomNote");

        if (TopUndoButton != null)
        {
            TopUndoButton.ToolTip = I18n.T("SettingsUxUndo");
            AutomationProperties.SetName(TopUndoButton, I18n.T("SettingsUxUndo"));
        }
        if (TopRedoButton != null)
        {
            TopRedoButton.ToolTip = I18n.T("SettingsUxRedo");
            AutomationProperties.SetName(TopRedoButton, I18n.T("SettingsUxRedo"));
        }

        if (TriggerFeelPresetsTitleText != null) TriggerFeelPresetsTitleText.Text = I18n.T("SettingsUxFeelPresetsTitle");
        if (TriggerPresetFastTitle != null) TriggerPresetFastTitle.Text = I18n.T("SettingsUxPresetFast");
        if (TriggerPresetFastDesc != null) TriggerPresetFastDesc.Text = I18n.T("SettingsUxPresetFastDesc");
        if (TriggerPresetBalancedTitle != null) TriggerPresetBalancedTitle.Text = I18n.T("SettingsUxPresetBalanced");
        if (TriggerPresetBalancedDesc != null) TriggerPresetBalancedDesc.Text = I18n.T("SettingsUxPresetBalancedDesc");
        if (TriggerPresetPinnedTitle != null) TriggerPresetPinnedTitle.Text = I18n.T("SettingsUxPresetPinned");
        if (TriggerPresetPinnedDesc != null) TriggerPresetPinnedDesc.Text = I18n.T("SettingsUxPresetPinnedDesc");

        if (TriggerPipelineTitleText != null) TriggerPipelineTitleText.Text = I18n.T("SettingsUxPipelineTitle");
        if (TriggerPipeStep1Title != null) TriggerPipeStep1Title.Text = I18n.T("SettingsUxPipeStep1");
        if (TriggerPipeStep1Desc != null) TriggerPipeStep1Desc.Text = I18n.T("SettingsUxPipeStep1Desc");
        if (TriggerPipeStep2Title != null) TriggerPipeStep2Title.Text = I18n.T("SettingsUxPipeStep2");
        if (TriggerPipeStep2Desc != null) TriggerPipeStep2Desc.Text = I18n.T("SettingsUxPipeStep2Desc");
        if (TriggerPipeStep3Title != null) TriggerPipeStep3Title.Text = I18n.T("SettingsUxPipeStep3");
        if (TriggerPipeStep3Desc != null) TriggerPipeStep3Desc.Text = I18n.T("SettingsUxPipeStep3Desc");
        if (TriggerPipeGoActionsBtn != null) TriggerPipeGoActionsBtn.Content = I18n.T("SettingsUxGoToProfiles");

        if (TriggerSimpleUpsellText != null) TriggerSimpleUpsellText.Text = I18n.T("SettingsUxTriggerSimpleHint");
        if (TriggerSimpleUpsellBtn != null) TriggerSimpleUpsellBtn.Content = I18n.T("SettingsUxSwitchToExpert");

        if (AppearanceEditRingsBtn != null) AppearanceEditRingsBtn.Content = I18n.T("SettingsUxApEditRings");
        if (ApFilterAllRadio != null) ApFilterAllRadio.Content = I18n.T("SettingsUxApFilterAll");
        if (ApFilterThemeRadio != null) ApFilterThemeRadio.Content = I18n.T("SettingsUxApFilterTheme");
        if (ApFilterGeoRadio != null) ApFilterGeoRadio.Content = I18n.T("SettingsUxApFilterGeo");
        if (ApFilterLayoutRadio != null) ApFilterLayoutRadio.Content = I18n.T("SettingsUxApFilterLayout");
        if (ApFilterMotionRadio != null) ApFilterMotionRadio.Content = I18n.T("SettingsUxApFilterMotion");
        if (AppearanceAnimSpeedTitleText != null) AppearanceAnimSpeedTitleText.Text = I18n.T("SettingsUxApAnimSpeed");
        if (AppearanceAnimSpeedHintText != null) AppearanceAnimSpeedHintText.Text = I18n.T("SettingsUxApAnimHint");
        if (AppearanceSimpleUpsellText != null) AppearanceSimpleUpsellText.Text = I18n.T("SettingsUxApSimpleHint");
        if (AppearanceSimpleUpsellBtn != null) AppearanceSimpleUpsellBtn.Content = I18n.T("SettingsUxSwitchToExpert");

        LocalizeActionCatalogUi();
        RefreshStudioRingControlBar();
        RefreshAppearanceStructureBanner();
    }

    // ==================== RING CONTROL BAR (1-5 RINGS) ====================

    private void EnsureStudioRingPillsInitialized()
    {
        if (StudioRingPillsPanel == null || _ringPillEntries != null) return;

        var pillTemplate = CreateFlatRingPillTemplate();
        var entries = new List<RingPillEntry>(7);

        void CreateEntry(int level, string automationId, bool withClose)
        {
            var container = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 4, 2),
                SnapsToDevicePixels = true
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal };

            var selectBtn = new WpfButton
            {
                Template = pillTemplate,
                Padding = new Thickness(8, 2, withClose ? 6 : 8, 2),
                MinHeight = 22,
                FontSize = 11,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            AutomationProperties.SetAutomationId(selectBtn, automationId);
            selectBtn.Click += (_, _) =>
            {
                if (level == -1)
                {
                    _ringBarShowExtendedInSimple = true;
                    RefreshStudioRingControlBar();
                }
                else
                {
                    ActivateRingFromBar(level);
                }
            };
            row.Children.Add(selectBtn);

            Border? divider = null;
            WpfButton? closeBtn = null;
            if (withClose)
            {
                divider = new Border
                {
                    Width = 1,
                    Margin = new Thickness(0, 4, 0, 4),
                    Visibility = Visibility.Collapsed
                };
                closeBtn = new WpfButton
                {
                    Template = pillTemplate,
                    Content = "✕",
                    Padding = new Thickness(5, 2, 6, 2),
                    MinHeight = 22,
                    MinWidth = 18,
                    FontSize = 9.5,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Visibility = Visibility.Collapsed
                };
                AutomationProperties.SetAutomationId(closeBtn, $"RingBarClose{level}");
                closeBtn.Click += (_, _) => CloseOuterRingFromBar(level);
                row.Children.Add(divider);
                row.Children.Add(closeBtn);
            }

            container.Child = row;
            StudioRingPillsPanel.Children.Add(container);
            entries.Add(new RingPillEntry
            {
                Container = container,
                SelectBtn = selectBtn,
                Divider = divider,
                CloseBtn = closeBtn,
                Level = level,
                AutomationId = automationId
            });
        }

        CreateEntry(0, "RingBarCenter", withClose: false);
        CreateEntry(1, "RingBar1", withClose: false);
        CreateEntry(2, "RingBar2", withClose: false);
        CreateEntry(3, "RingBar3", withClose: true);
        CreateEntry(4, "RingBar4", withClose: true);
        CreateEntry(5, "RingBar5", withClose: true);
        CreateEntry(-1, "RingBarExpandExt", withClose: false);

        _ringPillEntries = entries;
    }

    private static ControlTemplate CreateFlatRingPillTemplate()
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.Name = "PillHoverBorder";
        borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));

        var contentFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        contentFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        contentFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        contentFactory.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        borderFactory.AppendChild(contentFactory);

        var template = new ControlTemplate(typeof(WpfButton)) { VisualTree = borderFactory };
        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(System.Windows.Media.Color.FromArgb(24, 128, 128, 128)), "PillHoverBorder"));
        var pressedTrigger = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(System.Windows.Media.Color.FromArgb(44, 128, 128, 128)), "PillHoverBorder"));
        template.Triggers.Add(hoverTrigger);
        template.Triggers.Add(pressedTrigger);
        return template;
    }

    private void RefreshStudioRingControlBar()
    {
        if (StudioRingControlBar == null || StudioRingPillsPanel == null || _ringBarRefreshing) return;
        _ringBarRefreshing = true;
        try
        {
            EnsureStudioRingPillsInitialized();
            if (_ringPillEntries == null) return;

            var profile = GetSelectedProfile();
            var layer = profile?.GetActiveLayer();
            bool hasFixed = layer?.ActiveFixedRings != null && layer.EffectiveMaxMenuDepth >= 3;
            int depth = layer == null ? 2 : layer.EffectiveMaxMenuDepth;
            bool isSimple = !string.Equals(ConfigManager.CurrentConfig?.ConfigMode, "Pro", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ConfigManager.CurrentConfig?.ConfigMode, "Advanced", StringComparison.OrdinalIgnoreCase);

            bool centerActive = !EditingOuterFixedSlot && _selectedSlotIndex < 0;
            bool ring2Active = !EditingOuterFixedSlot &&
                               (_selectedSubActionIndex.HasValue ||
                                (_selectedSlotIndex >= 0 && MappingsTier2SegmentRadio?.IsChecked == true));
            bool ring1Active = !EditingOuterFixedSlot && _selectedSlotIndex >= 0 && !ring2Active;
            bool tier2On = ConfigManager.CurrentConfig?.EnableMultiTier == true;
            bool showExt = !isSimple || _ringBarShowExtendedInSimple || depth >= 3;

            var activeBg = (WpfBrush)(TryFindResource("NavTabActiveBgBrush") ?? Brushes.Transparent);
            var activeFg = (WpfBrush)(TryFindResource("NavTabActiveFgBrush") ?? Brushes.White);
            var activeBorder = (WpfBrush)(TryFindResource("AccentPrimaryBrush") ?? Brushes.Gray);
            var idleBg = (WpfBrush)(TryFindResource("CardBackgroundBrush") ?? Brushes.Transparent);
            var idleFg = (WpfBrush)(TryFindResource("TextPrimaryBrush") ?? Brushes.Black);
            var mutedFg = (WpfBrush)(TryFindResource("TextSecondaryBrush") ?? Brushes.Gray);
            var idleBorder = (WpfBrush)(TryFindResource("CardBorderBrush") ?? Brushes.Gray);

            void ApplyPill(RingPillEntry entry, bool visible, string text, bool active, bool enabled, bool showClose)
            {
                entry.Container.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (!visible) return;

                if (!Equals(entry.SelectBtn.Content, text)) entry.SelectBtn.Content = text;
                entry.Container.Opacity = enabled || active ? 1.0 : 0.72;
                entry.Container.Background = active ? activeBg : idleBg;
                entry.Container.BorderBrush = active ? activeBorder : idleBorder;
                entry.SelectBtn.Foreground = active ? activeFg : (enabled ? idleFg : mutedFg);
                entry.SelectBtn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                entry.SelectBtn.Padding = new Thickness(8, 2, showClose ? 6 : 8, 2);

                if (entry.Divider != null && entry.CloseBtn != null)
                {
                    var closeVis = showClose ? Visibility.Visible : Visibility.Collapsed;
                    entry.Divider.Visibility = closeVis;
                    entry.CloseBtn.Visibility = closeVis;
                    if (showClose)
                    {
                        entry.Divider.Background = active ? activeBorder : idleBorder;
                        entry.Divider.Opacity = active ? 0.45 : 0.7;
                        entry.CloseBtn.Foreground = active ? activeFg : mutedFg;
                        string closeTip = I18n.TF("SettingsUxRingCloseTip", entry.Level);
                        entry.CloseBtn.ToolTip = closeTip;
                        AutomationProperties.SetName(entry.CloseBtn, closeTip);
                    }
                }
            }

            foreach (var entry in _ringPillEntries)
            {
                switch (entry.Level)
                {
                    case 0:
                        ApplyPill(entry, true, I18n.T("SettingsUxRingCenter"), centerActive, true, false);
                        break;
                    case 1:
                        ApplyPill(entry, true, I18n.TF("SettingsUxRingLabel", 1) + $" · {profile?.SectorCount ?? 8}", ring1Active, true, false);
                        break;
                    case 2:
                        ApplyPill(entry, true, I18n.TF("SettingsUxRingLabel", 2) + (tier2On ? "" : " · " + I18n.T("SettingsUxRingOff")), ring2Active, tier2On, false);
                        break;
                    case 3:
                    case 4:
                    case 5:
                        {
                            bool enabled = hasFixed && depth >= entry.Level;
                            string suffix = enabled && layer?.ActiveFixedRings != null
                                ? $" · {layer.ActiveFixedRings.GetCount(entry.Level)}"
                                : " · " + I18n.T("SettingsUxRingOff");
                            bool active = EditingOuterFixedSlot && _fixedLevel == entry.Level;
                            ApplyPill(entry, showExt, I18n.TF("SettingsUxRingLabel", entry.Level) + suffix, active, enabled, enabled);
                            break;
                        }
                    case -1:
                        ApplyPill(entry, !showExt, I18n.T("SettingsUxRingExpandExt"), false, false, false);
                        break;
                }
            }

            StudioRingControlBar.ToolTip = I18n.T("SettingsUxRingBarTip");
        }
        finally
        {
            _ringBarRefreshing = false;
        }
    }

    internal static bool HasConfiguredSlotsInFixedRing(FixedRingMenu? menu, int level)
    {
        if (menu == null || level is < 3 or > 5) return false;
        int count = menu.GetCount(level);
        for (int i = 0; i < count; i++)
        {
            var slot = menu.GetSlot(level, i);
            if (slot != null && WheelProfile.IsActionConfigured(slot.Action)) return true;
        }
        return false;
    }

    private bool TrimTrailingEmptyOuterRings(WheelProfile profile, int targetLevel)
    {
        var layer = profile.GetActiveLayer();
        if (layer.ActiveFixedRings is not { } menu || layer.EffectiveMaxMenuDepth < 3) return false;

        int floorDepth = Math.Clamp(targetLevel, 2, 5);
        int currentDepth = layer.EffectiveMaxMenuDepth;
        if (currentDepth <= floorDepth) return false;

        int trimmedDepth = currentDepth;
        while (trimmedDepth > floorDepth && !HasConfiguredSlotsInFixedRing(menu, trimmedDepth))
        {
            trimmedDepth--;
        }
        if (trimmedDepth == currentDepth) return false;

        int oldDepth = layer.MaxMenuDepth;
        var address = new ActionAddress(profile.ProcessName, profile.ActiveLayerIndex, -1, null, GetProfileInstanceId(profile), layer);
        _transactionHistory.Push(new RingEdit(address, "SettingsUxTxRingTrim",
            l => { l.MaxMenuDepth = oldDepth; },
            l => { l.MaxMenuDepth = trimmedDepth; }));

        layer.MaxMenuDepth = trimmedDepth;
        _boundFixedState = null;
        _fixedTransientSlot = null;
        if (trimmedDepth < 3)
            CloseFixedCanvas();
        else
            _fixedLevel = Math.Min(_fixedLevel, trimmedDepth);

        RefreshMenuDepth(profile);
        UpdateUndoRedoButtonStates();
        ScheduleAutoSave();
        return true;
    }

    internal void ActivateRingFromBar(int level)
    {
        if (GetSelectedProfile() is not { } profile) return;
        var cfg = ConfigManager.CurrentConfig;
        if (cfg == null) return;

        if (level == 0)
        {
            TrimTrailingEmptyOuterRings(profile, 0);
            if (MappingsViewModeCanvasRadio.IsChecked != true) MappingsViewModeCanvasRadio.IsChecked = true;
            SelectCenterCore();
            return;
        }

        if (level == 1)
        {
            TrimTrailingEmptyOuterRings(profile, 1);
            if (MappingsViewModeCanvasRadio.IsChecked != true) MappingsViewModeCanvasRadio.IsChecked = true;
            if (profile.Actions.Count > 0)
                SelectPrimarySlot(Math.Clamp(_selectedSlotIndex, 0, profile.Actions.Count - 1));
            else
                SelectCenterCore();
            return;
        }

        if (level == 2)
        {
            if (!cfg.EnableMultiTier)
            {
                cfg.EnableMultiTier = true;
                if (EnableMultiTierCheckBox != null)
                {
                    _isUpdatingUi = true;
                    try { EnableMultiTierCheckBox.IsChecked = true; }
                    finally { _isUpdatingUi = false; }
                }
                ScheduleAutoSave();
            }
            TrimTrailingEmptyOuterRings(profile, 2);
            if (MappingsViewModeCanvasRadio.IsChecked != true) MappingsViewModeCanvasRadio.IsChecked = true;
            int parentIdx = profile.Actions.Count > 0 ? Math.Clamp(_selectedSlotIndex, 0, profile.Actions.Count - 1) : -1;
            if (parentIdx >= 0 && profile.Actions[parentIdx].InlineSubActions is { Count: > 0 } subs)
            {
                int subIdx = Math.Clamp(_selectedSubActionIndex ?? 0, 0, subs.Count - 1);
                SelectSubAction(parentIdx, subIdx);
            }
            else
            {
                ShowStudioActionInspector(keepChildrenPage: true);
                SelectFixedInnerLevel(2);
                CloseDeepCanvas();
                if (parentIdx >= 0) _selectedSlotIndex = parentIdx;
                _selectedSubActionIndex = null;
                if (MappingsTier2SegmentRadio != null && MappingsTier2SegmentRadio.IsChecked != true)
                {
                    _isUpdatingUi = true;
                    try { MappingsTier2SegmentRadio.IsChecked = true; }
                    finally { _isUpdatingUi = false; }
                }
                UpdateFocusEditorUi();
                RefreshFocusSubActionsListAndChips();
                RenderMappingsWheelPreview();
            }
            return;
        }

        if (level is < 3 or > 5) return;
        var layer = profile.GetActiveLayer();
        var oldMenu = layer.FixedRings;
        bool oldPaused = layer.FixedRingsPaused;
        int oldDepth = layer.MaxMenuDepth;

        if (MappingsViewModeCanvasRadio.IsChecked != true) MappingsViewModeCanvasRadio.IsChecked = true;
        if (layer.ActiveFixedRings == null || layer.EffectiveMaxMenuDepth < level)
        {
            var newMenu = oldMenu ?? FixedRingMenu.FromLegacy(profile);
            if (oldMenu == null && cfg.SubmenuStyle == "Fan") newMenu.AlwaysVisible = false;
            int targetDepth = Math.Max(level, oldDepth);
            var address = new ActionAddress(profile.ProcessName, profile.ActiveLayerIndex, -1, null, GetProfileInstanceId(profile), layer);
            _transactionHistory.Push(new RingEdit(address, "SettingsUxTxRingActivate",
                l => { l.FixedRings = oldMenu; l.FixedRingsPaused = oldPaused; l.MaxMenuDepth = oldDepth; },
                l => { l.FixedRings = newMenu; l.FixedRingsPaused = false; l.MaxMenuDepth = targetDepth; }));
            layer.FixedRings = newMenu;
            layer.FixedRingsPaused = false;
            layer.MaxMenuDepth = targetDepth;
            RefreshMenuDepth(profile);
            UpdateUndoRedoButtonStates();
            ScheduleAutoSave();
        }
        else if (layer.EffectiveMaxMenuDepth > level)
        {
            TrimTrailingEmptyOuterRings(profile, level);
        }

        if (OnFixedCanvas && ReferenceEquals(_fixedProfile, profile) && ReferenceEquals(_fixedLayer, layer))
        {
            ShowStudioActionInspector();
            _fixedInnerLevel = null;
            _selectedMultiSlots.Clear();
            ExitBatchModeUi();
            _fixedLevel = Math.Clamp(level, 3, layer.EffectiveMaxMenuDepth);
            _boundFixedState = null;
            _fixedTransientSlot = null;
            RenderMappingsWheelPreview();
        }
        else
        {
            OpenFixedCanvas(profile, level);
        }
    }

    internal void CloseOuterRingFromBar(int level)
    {
        if (level is < 3 or > 5 || GetSelectedProfile() is not { } profile) return;
        var layer = profile.GetActiveLayer();
        if (layer.ActiveFixedRings == null || layer.EffectiveMaxMenuDepth < level) return;

        int oldDepth = layer.MaxMenuDepth;
        int newDepth = Math.Clamp(level - 1, 2, 4);
        CommitFixedChange(profile, "SettingsUxTxRingTrim",
            l => { l.MaxMenuDepth = oldDepth; },
            l => { l.MaxMenuDepth = newDepth; });
    }

    // ==================== TRIGGER FEEL PRESETS ====================

    private void TriggerFeelPreset_Click(object sender, RoutedEventArgs e)
    {
        if (!_isUiInitialized || ConfigManager.CurrentConfig is not { } cfg ||
            sender is not FrameworkElement { Tag: string preset }) return;

        _isUpdatingUi = true;
        try
        {
            switch (preset)
            {
                case "fast":
                    cfg.LongPressTrigger = false;
                    cfg.LongPressOnlyTrigger = false;
                    cfg.DragThreshold = 16;
                    cfg.LongPressDelayMs = 280;
                    cfg.PinWheelAfterTrigger = false;
                    break;
                case "balanced":
                    cfg.LongPressTrigger = true;
                    cfg.LongPressOnlyTrigger = false;
                    cfg.DragThreshold = 25;
                    cfg.LongPressDelayMs = 450;
                    cfg.PinWheelAfterTrigger = false;
                    break;
                case "pinned":
                    cfg.LongPressTrigger = true;
                    cfg.LongPressOnlyTrigger = true;
                    cfg.DragThreshold = 28;
                    cfg.LongPressDelayMs = 400;
                    cfg.PinWheelAfterTrigger = true;
                    break;
                default:
                    return;
            }
            if (ThresholdSlider != null) ThresholdSlider.Value = cfg.DragThreshold;
            if (ThresholdValueLabel != null) ThresholdValueLabel.Text = $"{cfg.DragThreshold:0} px";
            if (LongPressDelaySlider != null) LongPressDelaySlider.Value = cfg.LongPressDelayMs;
            if (LongPressDelayLabel != null) LongPressDelayLabel.Text = $"{cfg.LongPressDelayMs:0} ms";
            if (PinWheelCheckBox != null) PinWheelCheckBox.IsChecked = cfg.PinWheelAfterTrigger;
            UpdateLongPressTriggerControls();
        }
        finally { _isUpdatingUi = false; }
        RefreshTriggerSimulation();
        ScheduleAutoSave();
    }

    private void GoToMappingsTab_Click(object sender, RoutedEventArgs e) => SwitchToTab(2);

    private void SwitchToExpertMode_Click(object sender, RoutedEventArgs e) => ApplyConfigMode("Pro", save: true);

    // ==================== APPEARANCE FILTERS & SYNCED ANIMATION ====================

    private void RefreshAppearanceStructureBanner()
    {
        if (AppearanceStructureText == null) return;
        var profile = GetSelectedProfile() ?? ConfigManager.CurrentConfig?.Profiles.FirstOrDefault();
        var layer = profile?.GetActiveLayer();
        string desc = profile == null ? "-" : $"{profile.FriendlyName} · {layer?.Name ?? ""}";
        if (layer != null) desc += $" ({layer.EffectiveMaxMenuDepth})";
        AppearanceStructureText.Text = I18n.TF("SettingsUxApStructureLink", desc);
        if (AppearanceAnimSpeedSlider != null && AppearanceAnimSpeedValueText != null && ConfigManager.CurrentConfig != null)
        {
            _syncingAppearanceAnim = true;
            try
            {
                double ms = Math.Clamp(Math.Round(ConfigManager.CurrentConfig.CustomAnimationDurationMs), 10, 500);
                AppearanceAnimSpeedSlider.Value = ms;
                AppearanceAnimSpeedValueText.Text = $"{ms:0} ms";
            }
            finally { _syncingAppearanceAnim = false; }
        }
    }

    private void AppearanceAnimSpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingAppearanceAnim || _isUpdatingUi || !_isUiInitialized || ConfigManager.CurrentConfig == null) return;
        double ms = Math.Round(e.NewValue);
        if (AppearanceAnimSpeedValueText != null) AppearanceAnimSpeedValueText.Text = $"{ms:0} ms";
        _syncingAppearanceAnim = true;
        try
        {
            if (AnimSpeedSlider != null && Math.Abs(AnimSpeedSlider.Value - ms) >= 0.5)
                AnimSpeedSlider.Value = ms;
        }
        finally { _syncingAppearanceAnim = false; }
        ConfigManager.CurrentConfig.CustomAnimationDurationMs = ms;
        ScheduleAutoSave();
    }

    private void AppearanceSectionFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isUiInitialized || sender is not System.Windows.Controls.RadioButton { Tag: string tag }) return;
        _appearanceSectionFilter = tag;
        ApplyAppearanceSectionFilter();
    }

    private void ApplyAppearanceSectionFilter()
    {
        if (AppearanceThemeCardBorder == null || WheelAppearanceSidebar == null) return;
        bool isSimple = !string.Equals(ConfigManager.CurrentConfig?.ConfigMode, "Pro", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(ConfigManager.CurrentConfig?.ConfigMode, "Advanced", StringComparison.OrdinalIgnoreCase);
        string f = _appearanceSectionFilter;
        bool all = f == "all";
        bool effects = _appearancePreview == AppearancePreviewKind.Effects;

        AppearanceThemeCardBorder.Visibility = all || f == "theme" ? Visibility.Visible : Visibility.Collapsed;
        if (ThemeStudioHost != null) ThemeStudioHost.Visibility = all || f == "theme" ? Visibility.Visible : Visibility.Collapsed;
        if (Tier2ThemeExpanderBorder != null)
            Tier2ThemeExpanderBorder.Visibility = (!isSimple && (all || f == "theme")) ? Visibility.Visible : Visibility.Collapsed;

        WheelAppearanceSidebar.Visibility = !effects && (all || f == "geo") ? Visibility.Visible : Visibility.Collapsed;
        if (LegacyWheelDimensions != null)
            LegacyWheelDimensions.Visibility = effects && (all || f == "geo") ? Visibility.Visible : Visibility.Collapsed;

        if (AppearanceLayoutCardBorder != null)
            AppearanceLayoutCardBorder.Visibility = all || f == "layout" ? Visibility.Visible : Visibility.Collapsed;
        if (AppearanceCoreCardBorder != null)
            AppearanceCoreCardBorder.Visibility = all || f == "layout" ? Visibility.Visible : Visibility.Collapsed;

        if (AppearanceAnimSpeedCardBorder != null)
            AppearanceAnimSpeedCardBorder.Visibility = all || f == "motion" ? Visibility.Visible : Visibility.Collapsed;
        if (Tab1_LayerIndicatorCardBorder != null)
            Tab1_LayerIndicatorCardBorder.Visibility = (!isSimple && (all || f == "motion")) ? Visibility.Visible : Visibility.Collapsed;
        if (Tab1_PortalAppearanceCardBorder != null)
            Tab1_PortalAppearanceCardBorder.Visibility = (!isSimple && (all || f == "motion")) ? Visibility.Visible : Visibility.Collapsed;

        if (AppearanceSimpleUpsellBanner != null)
            AppearanceSimpleUpsellBanner.Visibility = isSimple ? Visibility.Visible : Visibility.Collapsed;
    }

    // ==================== TOPBAR UNDO/REDO SYNC ====================

    private void TopUndoButton_Click(object sender, RoutedEventArgs e) => ExecuteUndo();
    private void TopRedoButton_Click(object sender, RoutedEventArgs e) => ExecuteRedo();

    private void SettingsContentBody_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width is > 0 and < 580;
        var vis = compact ? Visibility.Collapsed : Visibility.Visible;
        if (TopAutoSaveStatusBadge != null) TopAutoSaveStatusBadge.Visibility = vis;
        if (TopUndoButton != null) TopUndoButton.Visibility = vis;
        if (TopRedoButton != null) TopRedoButton.Visibility = vis;
    }

    private void UpdateTopUndoRedoAndSaveBadges(bool canUndo, bool canRedo)
    {
        if (TopUndoButton != null)
        {
            TopUndoButton.IsEnabled = canUndo;
            TopUndoButton.Opacity = canUndo ? 1.0 : 0.42;
        }
        if (TopRedoButton != null)
        {
            TopRedoButton.IsEnabled = canRedo;
            TopRedoButton.Opacity = canRedo ? 1.0 : 0.42;
        }
    }
}
