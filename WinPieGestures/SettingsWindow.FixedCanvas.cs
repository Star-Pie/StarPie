using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace WinPieGestures;

public partial class SettingsWindow
{
    private WheelLayer? _fixedLayer;
    private WheelProfile? _fixedProfile;
    private int _fixedLevel = 3;
    private int? _fixedInnerLevel;
    private WheelLayer? _twoTierEditorLayer;
    private readonly int[] _fixedIndices = new int[6];
    private (FixedRingMenu Menu, int Level, int Index, FixedRingSlot? Slot)? _boundFixedState;
    private (FixedRingMenu Menu, int Level, int Index, ActionItem Item)? _fixedTransientSlot;
    private (FixedRingMenu Menu, int Level, int Index, FixedRingSlot? Slot, int TierCount, bool OldTierWasNull, int OldSlotsLength)? _fixedEditStart;
    private bool _fixedFilling, _fixedBindRequired;
    private bool EditingOuterFixedSlot => _fixedInnerLevel == null && OnFixedCanvas;
    private bool OnFixedCanvas => _fixedLayer != null && _fixedLayer.EffectiveMaxMenuDepth >= 3 &&
        ReferenceEquals(GetSelectedProfile(), _fixedProfile) &&
        ReferenceEquals(GestureController.CaptureReleaseLayer(_fixedProfile!), _fixedLayer) &&
        _fixedLayer.ActiveFixedRings != null && MappingsViewModeCanvasRadio?.IsChecked == true;

    private sealed record RingEdit(ActionAddress Address, string Description, Action<WheelLayer> Revert,
        Action<WheelLayer> Apply, int ItemsCount = 1) : IActionTransaction
    {
        public bool MatchesContext(WheelProfile? profile, int index) => Address.MatchesContext(profile, index);
        public bool MatchesContext(string? name, int index) => Address.MatchesContext(name, index);
        public void Undo(SettingsWindow window) => window.ApplyFixedChange(Address, Revert);
        public void Redo(SettingsWindow window) => window.ApplyFixedChange(Address, Apply);
    }

    internal sealed record FixedSlotEditTransaction(
        ActionAddress Address,
        string Description,
        FixedRingMenu Menu,
        int Level,
        int Index,
        FixedRingSlot? Before,
        FixedRingSlot? After,
        int OldTierCount,
        bool OldTierWasNull,
        int OldSlotsLength,
        bool CanCoalesce = false) : IActionTransaction
    {
        public int ItemsCount => 2;
        public bool MatchesContext(WheelProfile? profile, int index) => Address.MatchesContext(profile, index);
        public bool MatchesContext(string? name, int index) => Address.MatchesContext(name, index);

        public void Undo(SettingsWindow window)
        {
            if (window.GetSelectedProfile() is not { } profile || !MatchesContext(profile, profile.ActiveLayerIndex)) return;
            var layer = Address.LayerInstance;
            if (layer == null || !ReferenceEquals(layer.ActiveFixedRings, Menu)) return;
            Menu.SetSlot(Level, Index, Before?.Clone());
            if (Menu.Tiers.Count > Level - 3 && Menu.Tiers[Level - 3] is { } tier)
            {
                if (tier.Slots.Count > OldSlotsLength && tier.Slots.Skip(OldSlotsLength).All(s => s == null))
                    tier.Slots.RemoveRange(OldSlotsLength, tier.Slots.Count - OldSlotsLength);
                if (OldTierWasNull && tier.Slots.Count == 0)
                    Menu.Tiers[Level - 3] = null;
            }
            if (Menu.Tiers.Count > OldTierCount && Menu.Tiers.Skip(OldTierCount).All(t => t == null))
                Menu.Tiers.RemoveRange(OldTierCount, Menu.Tiers.Count - OldTierCount);
            window.OnFixedSlotTransactionApplied(Level, Index);
        }

        public void Redo(SettingsWindow window)
        {
            if (window.GetSelectedProfile() is not { } profile || !MatchesContext(profile, profile.ActiveLayerIndex)) return;
            var layer = Address.LayerInstance;
            if (layer == null || !ReferenceEquals(layer.ActiveFixedRings, Menu)) return;
            Menu.SetSlot(Level, Index, After?.Clone());
            window.OnFixedSlotTransactionApplied(Level, Index);
        }
    }

    private void CommitFixedChange(WheelProfile profile, string label, Action<WheelLayer> revert, Action<WheelLayer> apply, int items = 1)
    {
        var layer = profile.GetActiveLayer();
        var address = new ActionAddress(profile.ProcessName, profile.ActiveLayerIndex, -1, null, GetProfileInstanceId(profile), layer);
        _transactionHistory.Push(new RingEdit(address, label, revert, apply, items));
        ApplyFixedChange(address, apply);
    }

    private void ApplyFixedChange(ActionAddress address, Action<WheelLayer> change)
    {
        if (GetSelectedProfile() is not { } profile || !address.MatchesContext(profile, profile.ActiveLayerIndex)) return;
        change(address.LayerInstance!);
        _boundFixedState = null;
        _fixedTransientSlot = null;
        RefreshMenuDepth(profile);
        RenderMappingsWheelPreview();
        UpdateUndoRedoButtonStates();
        ScheduleAutoSave();
    }

    internal void OnFixedSlotTransactionApplied(int level, int index)
    {
        if (GetSelectedProfile() is not { } profile) return;
        _boundFixedState = null;
        _fixedTransientSlot = null;
        if (OnFixedCanvas && _fixedLayer?.ActiveFixedRings is { } menu)
        {
            _fixedInnerLevel = null;
            _fixedLevel = Math.Clamp(level, 3, _fixedLayer.EffectiveMaxMenuDepth);
            _fixedIndices[_fixedLevel] = Math.Clamp(index, 0, menu.GetCount(_fixedLevel) - 1);
        }
        RefreshMenuDepth(profile);
        UpdateFocusEditorUi();
        RenderMappingsWheelPreview();
        UpdateUndoRedoButtonStates();
        ScheduleAutoSave();
    }

    private void FixedLayoutToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!_isUiInitialized || _isUpdatingUi || GetSelectedProfile() is not { } profile) return;
        var layer = profile.GetActiveLayer();
        var before = layer.FixedRings;
        bool paused = layer.FixedRingsPaused, disable = layer.ActiveFixedRings != null;
        var menu = before ?? FixedRingMenu.FromLegacy(profile);
        if (before == null && ConfigManager.CurrentConfig.SubmenuStyle == "Fan") menu.AlwaysVisible = false;
        CloseDeepCanvas();
        MappingsViewModeCanvasRadio.IsChecked = true;
        int oldDepth = layer.MaxMenuDepth;
        if (!disable) BeginFixedCanvas(profile);
        CommitFixedChange(profile, disable ? "FixedReturnLegacy" : "FixedEnableLayout",
            l => { l.FixedRings = before; l.FixedRingsPaused = paused; l.MaxMenuDepth = oldDepth; },
            l => { l.FixedRings = menu; l.FixedRingsPaused = disable; if (!disable && oldDepth < 3) l.MaxMenuDepth = 3; });
    }

    private void BeginFixedCanvas(WheelProfile profile, int targetLevel = 3)
    {
        ShowStudioActionInspector();
        CloseDeepCanvas();
        SetFixedCanvasContext(profile, profile.GetActiveLayer(), targetLevel);
    }

    private void SetFixedCanvasContext(WheelProfile profile, WheelLayer layer, int targetLevel = 3)
    {
        _twoTierEditorLayer = null;
        _fixedInnerLevel = null;
        _fixedProfile = profile;
        _fixedLayer = layer;
        _fixedLevel = Math.Clamp(targetLevel, 3, Math.Max(3, layer.EffectiveMaxMenuDepth));
        Array.Clear(_fixedIndices);
        _boundFixedState = null;
        _fixedTransientSlot = null;
        _fixedEditStart = null;
    }

    private void SelectFixedInnerLevel(int level)
    {
        if (OnFixedCanvas)
        {
            _fixedInnerLevel = level;
            _boundFixedState = null;
            _fixedTransientSlot = null;
        }
        else if (_fixedLayer != null) CloseFixedCanvas();
    }

    private void OpenFixedCanvas(WheelProfile profile, int targetLevel = 3)
    {
        BeginFixedCanvas(profile, targetLevel);
        RenderMappingsWheelPreview();
    }

    private void FixedOpenCanvas_Click(object sender, RoutedEventArgs e)
    {
        if (EditingOuterFixedSlot || GetSelectedProfile() is not { } profile || profile.GetActiveLayer().ActiveFixedRings == null) return;
        MappingsViewModeCanvasRadio.IsChecked = true;
        OpenFixedCanvas(profile);
    }

    private void FixedBack_Click(object sender, RoutedEventArgs e)
    {
        _twoTierEditorLayer = _fixedLayer;
        CloseFixedCanvas();
        RenderMappingsWheelPreview();
    }

    private void CloseFixedCanvas()
    {
        if (_fixedLayer == null) return;
        _fixedLayer = null;
        _fixedProfile = null;
        _fixedInnerLevel = null;
        StudioFixedBreadcrumb.Visibility = Visibility.Collapsed;
        _fixedGeometry = null;
        _boundFixedState = null;
        _fixedTransientSlot = null;
        _fixedEditStart = null;
        FixedControlsCard.Visibility = Visibility.Collapsed;
        CanvasTierSelector.Visibility = FocusActionEditorBorder.Visibility = Visibility.Visible;
        MappingsLinkSubActionsBtn.Visibility = Visibility.Visible;
        RefreshMenuDepth(GetSelectedProfile());
        MappingsCanvasInstructionsText.Text = I18n.T("MappingsCanvasInstructions");
        UpdateFocusEditorUi();
    }

    private bool RenderFixedCanvas(WheelProfile profile)
    {
        if (FixedControlsCard == null) return false;
        var layer = GestureController.CaptureReleaseLayer(profile);
        if (!ReferenceEquals(_fixedLayer, layer) || !ReferenceEquals(_fixedProfile, profile)) CloseFixedCanvas();
        if (!ReferenceEquals(_twoTierEditorLayer, layer)) _twoTierEditorLayer = null;
        if (layer?.ActiveFixedRings is not { } menu || MappingsViewModeCanvasRadio.IsChecked != true ||
            layer.EffectiveMaxMenuDepth < 3)
        {
            CloseFixedCanvas();
            return false;
        }
        // A multi-level fan opens on the same grid as the live wheel. Browsing only binds view state.
        if (_fixedLayer == null)
        {
            if (ConfigManager.CurrentConfig.SubmenuStyle != "Fan" || _twoTierEditorLayer != null || _deepCanvasParent != null) return false;
            SetFixedCanvasContext(profile, layer);
            _fixedInnerLevel = _selectedSlotIndex < 0 ? 0 : _selectedSubActionIndex.HasValue ? 2 : 1;
        }
        _fixedLevel = Math.Clamp(_fixedLevel, 3, layer.EffectiveMaxMenuDepth);
        int count = menu.GetCount(_fixedLevel);
        int index = _fixedIndices[_fixedLevel] = Math.Clamp(_fixedIndices[_fixedLevel], 0, count - 1);
        ClearCanvasHitItems();
        if (_fixedInnerLevel.HasValue)
        {
            FixedControlsCard.Visibility = Visibility.Collapsed;
            FocusActionEditorBorder.Visibility = CanvasTierSelector.Visibility = MappingsLinkSubActionsBtn.Visibility = Visibility.Visible;
            FixedOpenCanvas.Visibility = Visibility.Visible;
            MappingsCanvasInstructionsText.Text = I18n.T("MappingsCanvasInstructions");
            DrawFixedWheel(profile, layer, menu);
            return true;
        }
        FixedControlsCard.Visibility = Visibility.Visible;
        FocusActionEditorBorder.Visibility = Visibility.Visible;
        DeepCanvasEditorCard.Visibility = Visibility.Collapsed;
        CanvasTierSelector.Visibility = MappingsLinkSubActionsBtn.Visibility = FocusSubActionsBorder.Visibility = Visibility.Collapsed;
        FixedOpenCanvas.Visibility = Visibility.Collapsed;
        MappingsCanvasInstructionsText.Text = I18n.T(ConfigManager.CurrentConfig.EnableMultiTier ? "FixedGuide" : "FixedGuideDisabled");
        _fixedFilling = true;
        try
        {
            FixedLevelLabel.Text = I18n.T("FixedLevel");
            FixedCountLabel.Text = I18n.T("FixedCount");
            FixedLevel.ItemsSource = Enumerable.Range(3, layer.EffectiveMaxMenuDepth - 2);
            FixedLevel.SelectedItem = _fixedLevel;
            FixedCount.ItemsSource = Enumerable.Range(4, FixedRingMenu.MaximumCount(_fixedLevel) - 3);
            FixedCount.SelectedItem = count;
            FixedDisplayLabel.Text = I18n.T("FixedDisplay");
            FixedDisplay.ItemsSource = new[] { I18n.T("FixedAll"), I18n.T("FixedStep") };
            FixedDisplay.SelectedIndex = menu.AlwaysVisible ? 0 : 1;
            FixedBack.Content = I18n.T("FixedBack");
            FixedUndo.Content = I18n.T("FocusUndoSubActionsBtnText");
            FixedRedo.Content = I18n.T("FocusRedoSubActionsBtnText");
            FixedUndo.IsEnabled = _transactionHistory.CanUndo(profile, profile.ActiveLayerIndex);
            FixedRedo.IsEnabled = _transactionHistory.CanRedo(profile, profile.ActiveLayerIndex);
            RefreshFixedSlotSummaryControls(menu, _fixedLevel, index);
            var saved = menu.GetSlot(_fixedLevel, index);
            if (_fixedBindRequired || _boundFixedState is not { } bound ||
                !ReferenceEquals(bound.Menu, menu) || bound.Level != _fixedLevel || bound.Index != index ||
                !ReferenceEquals(bound.Slot, saved))
            {
                _fixedBindRequired = false;
                UpdateFocusEditorUi();
            }
        }
        finally { _fixedFilling = false; }
        DrawFixedWheel(profile, layer, menu);
        return true;
    }

    private void RefreshFixedSlotSummaryControls(FixedRingMenu menu, int level, int index)
    {
        int count = menu.GetCount(level);
        int used = Enumerable.Range(0, count).Count(i => menu.GetSlot(level, i) != null);
        if (FixedOccupancy != null)
        {
            FixedOccupancy.Text = I18n.TF("FixedSlotsSummary", used, count - used,
                FixedRingMenu.RecommendedCount(level), FixedRingMenu.MaximumCount(level));
        }
        if (FixedNext != null)
        {
            FixedNext.Content = I18n.T("FixedNext");
            FixedNext.IsEnabled = FixedRingSlotDraft.NextEmpty(menu, level, index) >= 0;
        }
        if (FixedClear != null)
        {
            FixedClear.Content = I18n.T("FixedClear");
            FixedClear.IsEnabled = menu.GetSlot(level, index) != null;
        }
        if (MappingsCurrentEditIndicator != null)
        {
            string? slotName = menu.GetSlot(level, index)?.Action?.Name;
            MappingsCurrentEditIndicator.Text = !string.IsNullOrWhiteSpace(slotName)
                ? slotName
                : I18n.TF("CanvasEditLevel", level, $"{index + 1:D2}");
        }
    }

    private ActionItem GetOrCreateTransientFixedEmptyItem(FixedRingMenu menu, int level, int index)
    {
        if (_fixedTransientSlot is { } existing && ReferenceEquals(existing.Menu, menu) &&
            existing.Level == level && existing.Index == index)
        {
            return existing.Item;
        }
        var fresh = new ActionItem { Name = "", Type = "Hotkey", Parameter = "" };
        _fixedTransientSlot = (menu, level, index, fresh);
        return fresh;
    }

    private ActionItem? GetFixedFocusActionItem(bool ensureLocalForEdit)
    {
        if (!EditingOuterFixedSlot || _fixedLayer?.ActiveFixedRings is not { } menu) return null;
        int level = _fixedLevel;
        int index = _fixedIndices[level];
        var saved = menu.GetSlot(level, index);
        if (!ensureLocalForEdit)
        {
            return saved?.Action ?? GetOrCreateTransientFixedEmptyItem(menu, level, index);
        }
        if (saved != null) return saved.Action;
        ActionItem item = (_fixedTransientSlot is { } existing && ReferenceEquals(existing.Menu, menu) &&
            existing.Level == level && existing.Index == index)
            ? existing.Item
            : new ActionItem { Name = "", Type = "Hotkey", Parameter = "" };
        _fixedTransientSlot = null;
        var created = new FixedRingSlot { Action = item, ParentIndex = null };
        menu.SetSlot(level, index, created);
        return created.Action;
    }

    private void CaptureFixedEditStart()
    {
        if (!EditingOuterFixedSlot || _fixedLayer?.ActiveFixedRings is not { } menu)
        {
            _fixedEditStart = null;
            return;
        }
        int level = _fixedLevel;
        int index = _fixedIndices[level];
        int tierCount = menu.Tiers.Count;
        var oldTier = menu.Tiers.ElementAtOrDefault(level - 3);
        int oldSlotsLength = oldTier?.Slots.Count ?? 0;
        _fixedEditStart = (menu, level, index, menu.GetSlot(level, index)?.Clone(), tierCount, oldTier == null, oldSlotsLength);
    }

    private void RecordFixedFocusPropertyChange(string description, bool coalesce)
    {
        if (!EditingOuterFixedSlot || _fixedProfile == null || _fixedLayer?.ActiveFixedRings is not { } menu) return;
        int level = _fixedLevel;
        int index = _fixedIndices[level];
        var current = menu.GetSlot(level, index);
        if (_fixedEditStart is not { } start || !ReferenceEquals(start.Menu, menu) || start.Level != level || start.Index != index)
        {
            CaptureFixedEditStart();
            return;
        }
        var before = start.Slot;
        var after = current?.Clone();
        if (AreFixedSlotsEquivalent(before, after)) return;

        var address = new ActionAddress(_fixedProfile.ProcessName, _fixedProfile.ActiveLayerIndex, -1, null,
            GetProfileInstanceId(_fixedProfile), _fixedLayer);
        var tx = new FixedSlotEditTransaction(address, description, menu, level, index,
            before?.Clone(), after?.Clone(), start.TierCount, start.OldTierWasNull, start.OldSlotsLength, coalesce);
        if (coalesce)
            _transactionHistory.PushOrCoalesce(tx);
        else
            _transactionHistory.Push(tx);

        _boundFixedState = (menu, level, index, current);
        int tierCount = menu.Tiers.Count;
        var tier = menu.Tiers.ElementAtOrDefault(level - 3);
        _fixedEditStart = (menu, level, index, after?.Clone(), tierCount, tier == null, tier?.Slots.Count ?? 0);

        UpdateUndoRedoButtonStates();
        RefreshFixedSlotSummaryControls(menu, level, index);
        RefreshStudioAppearance();
        RefreshStudioBranchTools(_fixedProfile);
        if (before == null && after != null)
        {
            RenderMappingsWheelPreview();
        }
    }

    private static bool AreFixedSlotsEquivalent(FixedRingSlot? a, FixedRingSlot? b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;
        return a.ParentIndex == b.ParentIndex && AreActionItemsEquivalent(a.Action, b.Action);
    }

    private static IEnumerable<(int Primary, int Child, ActionItem Root, ActionItem Action)> SecondaryParents(WheelProfile profile, bool includeVacant = false)
    {
        bool fan = ConfigManager.CurrentConfig.SubmenuStyle == "Fan";
        for (int primary = 0; primary < profile.SectorCount; primary++)
        {
            var root = FixedRingMenu.DisplayRoot(profile, primary);
            if (root?.InlineSubActions is not { } children) continue;
            int n = DeepMenuFrame.VisibleSlotCount(children.Count, fan);
            for (int child = 0; child < n; child++)
                if (children[child] is { } action && (includeVacant || WheelProfile.IsActionConfigured(action)))
                    yield return (primary, child, root, action);
        }
    }

    private static ActionItem? FixedAction(WheelProfile profile, FixedRingMenu menu, int level, int index)
    {
        if (level >= 3) return menu.GetSlot(level, index)?.Action;
        if (level == 2)
            return SecondaryParents(profile).FirstOrDefault(p => FixedRingMenu.SecondaryKey(p.Primary, p.Child) == index).Action;
        return GetCanvasRoot(profile, index);
    }

    private bool CanEditFixedControls => !_fixedFilling && _isUiInitialized && !_isUpdatingUi &&
        _fixedProfile != null && ReferenceEquals(_fixedProfile, GetSelectedProfile()) &&
        ReferenceEquals(GestureController.CaptureReleaseLayer(_fixedProfile), _fixedLayer) && _fixedLayer?.ActiveFixedRings != null;

    private void SelectFixedSlot(int level, int index)
    {
        ShowStudioActionInspector();
        if (!CanEditFixedControls) return;
        _fixedInnerLevel = null;
        _selectedMultiSlots.Clear();
        ExitBatchModeUi();
        _fixedLevel = level;
        _fixedIndices[level] = index;
        _boundFixedState = null;
        _fixedTransientSlot = null;
        RenderMappingsWheelPreview();
    }

    private void FixedLevel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (CanEditFixedControls && FixedLevel.SelectedItem is int level)
            SelectFixedSlot(level, _fixedIndices[level]);
    }

    private void FixedCount_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!CanEditFixedControls || _fixedLevel < 3 || FixedCount.SelectedItem is not int count) return;
        int level = _fixedLevel, before = _fixedLayer!.ActiveFixedRings!.GetCount(level);
        if (before == count) return;
        CommitFixedChange(_fixedProfile!, "FixedCount", l => l.FixedRings!.SetCount(level, before),
            l => l.FixedRings!.SetCount(level, count));
    }

    private void FixedDisplay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!CanEditFixedControls || FixedDisplay.SelectedIndex < 0) return;
        bool all = FixedDisplay.SelectedIndex == 0;
        if (_fixedLayer!.FixedRings!.AlwaysVisible == all) return;
        CommitFixedChange(_fixedProfile!, "FixedDisplay", l => l.FixedRings!.AlwaysVisible = !all, l => l.FixedRings!.AlwaysVisible = all);
    }

    private void FixedNext_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditFixedControls || !EditingOuterFixedSlot) return;
        int index = FixedRingSlotDraft.NextEmpty(_fixedLayer!.ActiveFixedRings!, _fixedLevel, _fixedIndices[_fixedLevel]);
        if (index >= 0) SelectFixedSlot(_fixedLevel, index);
    }

    private void FixedClear_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditFixedControls || !EditingOuterFixedSlot) return;
        WriteFixedSlot(null);
    }

    private void WriteFixedSlot(FixedRingSlot? slot)
    {
        int level = _fixedLevel, index = _fixedIndices[level];
        var menu = _fixedLayer!.ActiveFixedRings!;
        var before = menu.GetSlot(level, index);
        if (before?.ParentIndex == slot?.ParentIndex && AreActionItemsEquivalent(before?.Action, slot?.Action)) return;
        int tierCount = menu.Tiers.Count;
        var oldTier = menu.Tiers.ElementAtOrDefault(level - 3);
        int oldSlotsLength = oldTier?.Slots.Count ?? 0;
        var saved = before?.Clone();
        var next = slot?.Clone();
        var address = new ActionAddress(_fixedProfile!.ProcessName, _fixedProfile.ActiveLayerIndex, -1, null,
            GetProfileInstanceId(_fixedProfile), _fixedLayer);
        var tx = new FixedSlotEditTransaction(address, slot == null ? "FixedClear" : "FixedApply",
            menu, level, index, saved, next, tierCount, oldTier == null, oldSlotsLength);
        _transactionHistory.Push(tx);
        menu.SetSlot(level, index, next?.Clone());
        OnFixedSlotTransactionApplied(level, index);
    }
}
