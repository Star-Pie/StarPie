using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;
using WpfDragDropEffects = System.Windows.DragDropEffects;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfPoint = System.Windows.Point;
using WpfRadioButton = System.Windows.Controls.RadioButton;

namespace WinPieGestures;

public partial class SettingsWindow
{
    private bool _actionCatalogInitialized;

    private void InitializeActionCatalog()
    {
        if (_actionCatalogInitialized || StudioActionCatalog == null) return;
        _actionCatalogInitialized = true;
        StudioActionCatalog.IsItemAddedPredicate = item =>
            GetSelectedProfile() is { } profile &&
            ActionCatalogService.IsPresentInLayer(profile, profile.GetActiveLayer(), item);
        StudioActionCatalog.QuickFillRequested += QuickFillCatalogItem;
        StudioActionCatalog.BatchFillRequested += items => BatchFillCatalogItems(items);
        LocalizeActionCatalogUi();
    }

    private void LocalizeActionCatalogUi()
    {
        if (StudioRailTabProfiles != null) StudioRailTabProfiles.Content = I18n.T("SettingsUxRailProfiles");
        if (StudioRailTabCatalog != null) StudioRailTabCatalog.Content = I18n.T("SettingsUxRailCatalog");
        if (StudioActionCatalogToggle != null) StudioActionCatalogToggle.Content = I18n.T("SettingsUxOpenCatalogBtn");
        StudioActionCatalog?.Localize();
    }

    private void StudioRailMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!_actionCatalogInitialized || _resourcesReleased || sender is not WpfRadioButton { Tag: string mode }) return;
        SwitchStudioRailMode(mode == "catalog");
    }

    private void StudioActionCatalogToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!_actionCatalogInitialized) return;
        bool openCatalog = StudioActionCatalog.Visibility != Visibility.Visible;
        if (MappingsViewModeCanvasRadio.IsChecked != true) MappingsViewModeCanvasRadio.IsChecked = true;
        _studioHideRail = false;
        _studioRailDrawer = true;
        UpdateStudioLayout();
        SwitchStudioRailMode(openCatalog);
    }

    private void SwitchStudioRailMode(bool showCatalog)
    {
        if (StudioProfileRail == null || StudioActionCatalog == null) return;
        bool oldUpdating = _isUpdatingUi;
        _isUpdatingUi = true;
        try
        {
            if (StudioRailTabProfiles != null) StudioRailTabProfiles.IsChecked = !showCatalog;
            if (StudioRailTabCatalog != null) StudioRailTabCatalog.IsChecked = showCatalog;
        }
        finally { _isUpdatingUi = oldUpdating; }

        StudioProfileRail.Visibility = showCatalog ? Visibility.Collapsed : Visibility.Visible;
        StudioActionCatalog.Visibility = showCatalog ? Visibility.Visible : Visibility.Collapsed;
        if (showCatalog) _ = StudioActionCatalog.EnsureLoadedAsync();
        else RefreshStudioRail();
    }

    private void RefreshActionCatalogBadges()
    {
        if (_actionCatalogInitialized && StudioActionCatalog?.Visibility == Visibility.Visible)
            StudioActionCatalog.RefreshAddedBadges();
    }

    // ==================== WPF DRAG & DROP ON CANVAS ====================

    private void MappingsPreviewViewport_PreviewDragOver(object sender, WpfDragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ActionCatalogItem.DragDataFormat) ||
            e.Data.GetData(ActionCatalogItem.DragDataFormat) is not ActionCatalogItem item ||
            GetSelectedProfile() == null)
        {
            return;
        }

        e.Handled = true;
        WpfPoint pt = e.GetPosition(MappingsWheelPreviewCanvas);
        CanvasHitItem? hit = HitTestCatalogDropPoint(pt);
        bool appendChild = hit != null && !hit.IsCenter && !hit.IsSubAction && hit.FixedLevel is null or 1 &&
                           (e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) || hit.IsDropOnly);

        if (hit == null)
        {
            e.Effects = WpfDragDropEffects.None;
            HideCanvasDragOverlays();
            return;
        }

        e.Effects = WpfDragDropEffects.Copy;
        ShowCanvasDropHighlight(hit, appendChild);
        if (MappingsCurrentEditIndicator != null)
        {
            string targetLabel = DescribeCatalogTarget(hit);
            MappingsCurrentEditIndicator.Text = I18n.TF(appendChild ? "SettingsUxDropAppendChild" : "SettingsUxDropReplace",
                item.Title, targetLabel);
            MappingsCurrentEditIndicator.Foreground = new SolidColorBrush(appendChild
                ? WpfColor.FromRgb(56, 189, 248)
                : WpfColor.FromRgb(16, 185, 129));
        }
    }

    private void MappingsPreviewViewport_PreviewDragLeave(object sender, WpfDragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ActionCatalogItem.DragDataFormat)) return;
        HideCanvasDragOverlays();
    }

    private void MappingsPreviewViewport_PreviewDrop(object sender, WpfDragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ActionCatalogItem.DragDataFormat) ||
            e.Data.GetData(ActionCatalogItem.DragDataFormat) is not ActionCatalogItem item ||
            GetSelectedProfile() is not { } profile)
        {
            return;
        }

        e.Handled = true;
        WpfPoint pt = e.GetPosition(MappingsWheelPreviewCanvas);
        CanvasHitItem? hit = HitTestCatalogDropPoint(pt);
        HideCanvasDragOverlays();
        if (hit == null) return;

        bool appendChild = !hit.IsCenter && !hit.IsSubAction && hit.FixedLevel is null or 1 &&
                           (e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) || hit.IsDropOnly);
        ApplyCatalogItemToHitTarget(profile, hit, item, appendChild);
    }

    private CanvasHitItem? HitTestCatalogDropPoint(WpfPoint pt)
    {
        for (int i = _canvasHitItems.Count - 1; i >= 0; i--)
        {
            var item = _canvasHitItems[i];
            if (item.IsSubAction && !item.IsDropOnly && item.Geometry.FillContains(pt)) return item;
        }
        for (int i = _canvasHitItems.Count - 1; i >= 0; i--)
        {
            var item = _canvasHitItems[i];
            if (!item.IsSubAction && item.Geometry.FillContains(pt)) return item;
        }
        return _canvasHitItems.LastOrDefault(item => item.IsDropOnly && item.Geometry.FillContains(pt));
    }

    private static string DescribeCatalogTarget(CanvasHitItem hit)
    {
        if (hit.FixedLevel is >= 3)
            return I18n.TF("CanvasEditLevel", hit.FixedLevel, (hit.SlotIndex + 1).ToString("00"));
        if (hit.IsCenter)
            return I18n.T("CenterCoreTitle");
        if (hit.IsSubAction && hit.SubIndex.HasValue)
            return I18n.TF("EditSubActionTarget", hit.SlotIndex + 1, hit.SubIndex.Value + 1);
        return I18n.TF("EditSectorNumber", hit.SlotIndex + 1);
    }

    // ==================== UNDOABLE TRANSACTION WRITERS ====================

    internal bool ApplyCatalogItemToHitTarget(WheelProfile profile, CanvasHitItem target, ActionCatalogItem item, bool appendAsChild)
    {
        if (profile == null || target == null || item == null) return false;
        var layer = profile.GetActiveLayer();
        var incoming = item.ToActionItem();

        if (target.FixedLevel is >= 3 && layer.ActiveFixedRings is { } menu)
        {
            int level = target.FixedLevel.Value;
            int index = target.SlotIndex;
            var oldSlot = menu.GetSlot(level, index)?.Clone();
            int oldTierCount = menu.Tiers.Count;
            bool oldTierWasNull = menu.Tiers.ElementAtOrDefault(level - 3) == null;
            int oldSlotsLen = menu.Tiers.ElementAtOrDefault(level - 3)?.Slots?.Count ?? 0;
            var afterSlot = new FixedRingSlot { Action = incoming, ParentIndex = oldSlot?.ParentIndex };
            var addr = new ActionAddress(profile.ProcessName, profile.ActiveLayerIndex, index, null, GetProfileInstanceId(profile), layer);
            var tx = new FixedSlotEditTransaction(addr, "SettingsUxTxCatalogDrop", menu, level, index, oldSlot, afterSlot, oldTierCount, oldTierWasNull, oldSlotsLen);
            _transactionHistory.Push(tx);
            tx.Redo(this);
            NotifyCatalogAssigned(item.Title, DescribeCatalogTarget(target));
            return true;
        }

        if (target.IsCenter)
        {
            var before = new ActionSnapshot(profile.CenterAction);
            var after = new ActionSnapshot(incoming);
            var addr = new ActionAddress(profile.ProcessName, profile.ActiveLayerIndex, -1, null, GetProfileInstanceId(profile), layer);
            var tx = new SingleSectorTransaction("SettingsUxTxCatalogDrop", addr, before, after);
            _transactionHistory.Push(tx);
            tx.Redo(this);
            SelectCenterCore();
            NotifyCatalogAssigned(item.Title, I18n.T("CenterCoreTitle"));
            return true;
        }

        if (profile.Actions == null || (uint)target.SlotIndex >= (uint)profile.Actions.Count) return false;
        int slotIdx = target.SlotIndex;
        var root = profile.Actions[slotIdx];
        var beforeRoot = new ActionSnapshot(root, root.IsInherited);

        if (appendAsChild)
        {
            int limit = ConfigManager.CurrentConfig.SubmenuStyle == "Fan" ? RadialWindow.FanSubmenuSlotCount : 4;
            root.SubActions ??= [];
            if (root.SubActions.Count >= limit)
            {
                if (MappingsCurrentEditIndicator != null) MappingsCurrentEditIndicator.Text = I18n.T("SettingsUxRingFullSub");
                return false;
            }
            var newRoot = root.Clone();
            newRoot.IsInherited = false;
            newRoot.SubActions ??= [];
            newRoot.SubActions.Add(incoming);
            int newSubIdx = newRoot.SubActions.Count - 1;
            var afterRoot = new ActionSnapshot(newRoot, false);
            var addr = new ActionAddress(profile.ProcessName, profile.ActiveLayerIndex, slotIdx, null, GetProfileInstanceId(profile), layer);
            var tx = new SingleSectorTransaction("SettingsUxTxCatalogDrop", addr, beforeRoot, afterRoot);
            _transactionHistory.Push(tx);
            tx.Redo(this);
            SelectSubAction(slotIdx, newSubIdx);
            NotifyCatalogAssigned(item.Title, I18n.TF("EditSubActionTarget", slotIdx + 1, newSubIdx + 1));
            return true;
        }

        if (target.IsSubAction && target.SubIndex is { } subIdx)
        {
            var newRoot = root.Clone();
            newRoot.IsInherited = false;
            newRoot.SubActions ??= [];
            if (subIdx < newRoot.SubActions.Count) newRoot.SubActions[subIdx] = incoming;
            else newRoot.SubActions.Add(incoming);
            int actualSub = Math.Min(subIdx, newRoot.SubActions.Count - 1);
            var addr = new ActionAddress(profile.ProcessName, profile.ActiveLayerIndex, slotIdx, null, GetProfileInstanceId(profile), layer);
            var tx = new SingleSectorTransaction("SettingsUxTxCatalogDrop", addr, beforeRoot, new ActionSnapshot(newRoot, false));
            _transactionHistory.Push(tx);
            tx.Redo(this);
            SelectSubAction(slotIdx, actualSub);
            NotifyCatalogAssigned(item.Title, I18n.TF("EditSubActionTarget", slotIdx + 1, actualSub + 1));
            return true;
        }

        // Replace primary Ring 1 action while preserving existing SubActions
        var replaced = incoming.CloneWithoutSubActions();
        replaced.IsInherited = false;
        replaced.SubActions = root.SubActions?.Select(s => s.Clone()).ToList() ?? [];
        var primaryAddr = new ActionAddress(profile.ProcessName, profile.ActiveLayerIndex, slotIdx, null, GetProfileInstanceId(profile), layer);
        var primaryTx = new SingleSectorTransaction("SettingsUxTxCatalogDrop", primaryAddr, beforeRoot, new ActionSnapshot(replaced, false));
        _transactionHistory.Push(primaryTx);
        primaryTx.Redo(this);
        SelectPrimarySlot(slotIdx);
        NotifyCatalogAssigned(item.Title, I18n.TF("EditSectorNumber", slotIdx + 1));
        return true;
    }

    internal void QuickFillCatalogItem(ActionCatalogItem item)
    {
        if (GetSelectedProfile() is not { } profile) return;
        var layer = profile.GetActiveLayer();

        if (EditingOuterFixedSlot && layer.ActiveFixedRings is { } menu)
        {
            int level = Math.Clamp(_fixedLevel, 3, layer.EffectiveMaxMenuDepth);
            int count = menu.GetCount(level);
            int idx = Math.Clamp(_fixedIndices[level], 0, count - 1);
            var hit = new CanvasHitItem { Geometry = Geometry.Empty, SlotIndex = idx, FixedLevel = level, FixedMenu = menu };
            ApplyCatalogItemToHitTarget(profile, hit, item, appendAsChild: false);
            _fixedIndices[level] = (idx + 1) % count;
            RenderMappingsWheelPreview();
            return;
        }

        if (_selectedSlotIndex < 0)
        {
            var centerHit = new CanvasHitItem { Geometry = Geometry.Empty, IsCenter = true, SlotIndex = -1 };
            ApplyCatalogItemToHitTarget(profile, centerHit, item, appendAsChild: false);
            return;
        }

        int slotIdx = Math.Clamp(_selectedSlotIndex, 0, Math.Max(0, profile.Actions.Count - 1));
        if (_selectedSubActionIndex is { } subIdx)
        {
            var subHit = new CanvasHitItem { Geometry = Geometry.Empty, IsSubAction = true, SlotIndex = slotIdx, SubIndex = subIdx };
            ApplyCatalogItemToHitTarget(profile, subHit, item, appendAsChild: false);
            return;
        }

        var primaryHit = new CanvasHitItem { Geometry = Geometry.Empty, SlotIndex = slotIdx };
        if (ApplyCatalogItemToHitTarget(profile, primaryHit, item, appendAsChild: false) && profile.Actions.Count > 0)
        {
            int nextIdx = (slotIdx + 1) % profile.Actions.Count;
            SelectPrimarySlot(nextIdx);
        }
    }

    internal int BatchFillCatalogItems(IReadOnlyList<ActionCatalogItem> items)
    {
        if (items == null || items.Count == 0 || GetSelectedProfile() is not { } profile) return 0;
        var layer = profile.GetActiveLayer();

        if (EditingOuterFixedSlot && layer.ActiveFixedRings is { } menu)
        {
            int level = Math.Clamp(_fixedLevel, 3, layer.EffectiveMaxMenuDepth);
            int count = menu.GetCount(level);
            int start = Math.Clamp(_fixedIndices[level], 0, count - 1);
            var targets = new List<int>(count);
            for (int k = 0; k < count; k++)
            {
                int i = (start + k) % count;
                if (menu.GetSlot(level, i) == null) targets.Add(i);
            }
            for (int k = 0; k < count; k++)
            {
                int i = (start + k) % count;
                if (!targets.Contains(i)) targets.Add(i);
            }

            int fillCount = Math.Min(items.Count, targets.Count);
            var beforeSlots = new List<(int Idx, FixedRingSlot? Slot)>(fillCount);
            var afterSlots = new List<(int Idx, FixedRingSlot Slot)>(fillCount);
            for (int k = 0; k < fillCount; k++)
            {
                int i = targets[k];
                var old = menu.GetSlot(level, i)?.Clone();
                beforeSlots.Add((i, old));
                afterSlots.Add((i, new FixedRingSlot { Action = items[k].ToActionItem(), ParentIndex = old?.ParentIndex }));
            }

            CommitFixedChange(profile, "SettingsUxTxCatalogBatch",
                _ => { foreach (var b in beforeSlots) menu.SetSlot(level, b.Idx, b.Slot?.Clone()); },
                _ => { foreach (var a in afterSlots) menu.SetSlot(level, a.Idx, a.Slot.Clone()); },
                fillCount);
            RefreshActionCatalogBadges();
            NotifyCatalogBatch(fillCount, I18n.TF("SettingsUxRingLabel", level));
            return fillCount;
        }

        if (profile.Actions == null || profile.Actions.Count == 0) return 0;
        int total = profile.Actions.Count;
        int primaryStart = _selectedSlotIndex >= 0 ? _selectedSlotIndex % total : 0;
        var primaryTargets = new List<int>(total);
        for (int k = 0; k < total; k++)
        {
            int i = (primaryStart + k) % total;
            if (!WheelProfile.IsActionConfigured(profile.Actions[i])) primaryTargets.Add(i);
        }
        for (int k = 0; k < total; k++)
        {
            int i = (primaryStart + k) % total;
            if (!primaryTargets.Contains(i)) primaryTargets.Add(i);
        }

        int n = Math.Min(items.Count, primaryTargets.Count);
        var beforeActions = profile.Actions.Select(a => a.Clone()).ToList();
        var afterActions = beforeActions.Select(a => a.Clone()).ToList();
        for (int k = 0; k < n; k++)
        {
            int i = primaryTargets[k];
            var incoming = items[k].ToActionItem().CloneWithoutSubActions();
            incoming.IsInherited = false;
            incoming.SubActions = afterActions[i].SubActions?.Select(s => s.Clone()).ToList() ?? [];
            afterActions[i] = incoming;
        }

        var addr = new ActionAddress(profile.ProcessName, profile.ActiveLayerIndex, -1, null, GetProfileInstanceId(profile), layer);
        _transactionHistory.Push(new RingEdit(addr, "SettingsUxTxCatalogBatch",
            _ =>
            {
                for (int i = 0; i < beforeActions.Count && i < profile.Actions.Count; i++)
                    profile.Actions[i] = beforeActions[i].Clone();
                ResetFocusEditSnapshot();
                RefreshSlots();
                UpdateFocusEditorUi();
            },
            _ =>
            {
                for (int i = 0; i < afterActions.Count && i < profile.Actions.Count; i++)
                    profile.Actions[i] = afterActions[i].Clone();
                ResetFocusEditSnapshot();
                RefreshSlots();
                UpdateFocusEditorUi();
            }, n));
        for (int i = 0; i < afterActions.Count && i < profile.Actions.Count; i++)
            profile.Actions[i] = afterActions[i].Clone();
        ResetFocusEditSnapshot();
        RefreshSlots();
        UpdateFocusEditorUi();
        RenderMappingsWheelPreview();
        UpdateUndoRedoButtonStates();
        ScheduleAutoSave();
        RefreshActionCatalogBadges();
        NotifyCatalogBatch(n, I18n.TF("SettingsUxRingLabel", 1));
        return n;
    }

    private void NotifyCatalogAssigned(string itemTitle, string targetLabel)
    {
        RefreshActionCatalogBadges();
        if (MappingsCurrentEditIndicator != null)
        {
            MappingsCurrentEditIndicator.Text = I18n.TF("SettingsUxDropDone", itemTitle, targetLabel);
            MappingsCurrentEditIndicator.Foreground = new SolidColorBrush(WpfColor.FromRgb(16, 185, 129));
        }
        UpdateUndoRedoButtonStates();
        ScheduleAutoSave();
    }

    private void NotifyCatalogBatch(int count, string ringLabel)
    {
        if (MappingsCurrentEditIndicator != null)
        {
            MappingsCurrentEditIndicator.Text = I18n.TF("SettingsUxBatchDone", count, ringLabel);
            MappingsCurrentEditIndicator.Foreground = new SolidColorBrush(WpfColor.FromRgb(16, 185, 129));
        }
    }
}
