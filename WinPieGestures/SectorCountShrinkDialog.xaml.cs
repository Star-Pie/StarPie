using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace WinPieGestures;

public partial class SectorCountShrinkDialog : Window
{
    public sealed class SectorChoiceItem : INotifyPropertyChanged
    {
        private bool _isSelected;

        public int Index { get; init; }
        public string IndexBadge => $"{Index + 1:D2}";
        public string DirectionLabel { get; init; } = "";
        public string ActionSummary { get; init; } = "";

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly int _oldCount;
    private readonly int _newCount;
    private readonly List<int> _defaultKeepIndices;
    private readonly List<SectorChoiceItem> _items;
    private readonly bool _hasSnapshot;

    public bool RestoreExistingSnapshot { get; private set; }
    public List<int> SelectedKeepIndices { get; private set; } = new();

    public SectorCountShrinkDialog(
        IReadOnlyList<ActionItem> currentActions,
        int oldSectorCount,
        int newSectorCount,
        IReadOnlyList<ActionItem>? existingSnapshot,
        Func<int, int, string> directionLabelFactory)
    {
        InitializeComponent();
        AppThemeManager.ApplyTheme(this, ConfigManager.CurrentConfig?.AppTheme ?? "System");

        _oldCount = oldSectorCount;
        _newCount = newSectorCount;
        _hasSnapshot = existingSnapshot != null && existingSnapshot.Count == newSectorCount;
        _defaultKeepIndices = WheelLayer.ComputeDefaultKeepIndicesForShrink(currentActions.ToList(), oldSectorCount, newSectorCount);
        var defaultSet = new HashSet<int>(_defaultKeepIndices);

        _items = new List<SectorChoiceItem>(oldSectorCount);
        for (int i = 0; i < oldSectorCount; i++)
        {
            ActionItem? action = i < currentActions.Count ? currentActions[i] : null;
            string name = string.IsNullOrWhiteSpace(action?.Name) ? I18n.T("ShrinkSectorEmpty") : action!.Name;
            string summary = action == null || string.IsNullOrWhiteSpace(action.Type)
                ? name
                : $"{name} ({action.Type})";
            _items.Add(new SectorChoiceItem
            {
                Index = i,
                DirectionLabel = directionLabelFactory(oldSectorCount, i),
                ActionSummary = summary,
                IsSelected = defaultSet.Contains(i)
            });
        }

        Title = I18n.TF("ShrinkSectorDialogTitle", oldSectorCount, newSectorCount);
        HeaderText.Text = I18n.TF("ShrinkSectorDialogHeader", oldSectorCount, newSectorCount);
        SubtitleText.Text = I18n.TF("ShrinkSectorDialogSubtitle", oldSectorCount, newSectorCount);
        ResetDefaultButton.Content = I18n.T("ShrinkSectorResetDefault");
        CancelButton.Content = I18n.T("ShrinkSectorCancel");
        ConfirmButton.Content = I18n.T("ShrinkSectorConfirm");

        if (_hasSnapshot)
        {
            ModePanel.Visibility = Visibility.Visible;
            KeepSelectedRadio.Content = I18n.TF("ShrinkSectorModeKeepSelected", oldSectorCount, newSectorCount);
            RestoreSnapshotRadio.Content = I18n.TF("ShrinkSectorModeRestoreSnapshot", newSectorCount);
            string preview = string.Join(" / ", existingSnapshot!.Take(8).Select(a => string.IsNullOrWhiteSpace(a?.Name) ? "-" : a!.Name));
            if (existingSnapshot!.Count > 8) preview += " ...";
            SnapshotSummaryText.Text = I18n.TF("ShrinkSectorSnapshotPreview", preview);
        }

        SectorItemsControl.ItemsSource = _items;
        UpdateUiState();
    }

    private void ModeRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (SectorListBorder == null) return;
        UpdateUiState();
    }

    private void SectorCheckBox_Click(object sender, RoutedEventArgs e)
    {
        UpdateUiState();
    }

    private void ResetDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        var defaultSet = new HashSet<int>(_defaultKeepIndices);
        foreach (var item in _items)
        {
            item.IsSelected = defaultSet.Contains(item.Index);
        }
        UpdateUiState();
    }

    private void UpdateUiState()
    {
        bool useSnapshot = _hasSnapshot && RestoreSnapshotRadio.IsChecked == true;
        SectorListBorder.IsEnabled = !useSnapshot;
        SectorListBorder.Opacity = useSnapshot ? 0.55 : 1.0;
        ResetDefaultButton.IsEnabled = !useSnapshot;

        int selectedCount = _items.Count(i => i.IsSelected);
        CountIndicatorText.Text = I18n.TF("ShrinkSectorSelectedCount", selectedCount, _newCount);
        ConfirmButton.IsEnabled = useSnapshot || selectedCount == _newCount;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        RestoreExistingSnapshot = _hasSnapshot && RestoreSnapshotRadio.IsChecked == true;
        if (!RestoreExistingSnapshot)
        {
            var picked = _items.Where(i => i.IsSelected).Select(i => i.Index).OrderBy(i => i).ToList();
            if (picked.Count != _newCount)
            {
                return;
            }
            SelectedKeepIndices = picked;
        }
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
