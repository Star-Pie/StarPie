using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfDataObject = System.Windows.DataObject;
using WpfDragDrop = System.Windows.DragDrop;
using WpfPoint = System.Windows.Point;
using WpfRadioButton = System.Windows.Controls.RadioButton;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace WinPieGestures;

public sealed class ActionCatalogEntryViewModel : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isAdded;

    public ActionCatalogItem Item { get; }
    public string Title => Item.Title;
    public string Subtitle => Item.Subtitle;
    public string Parameter => Item.Parameter;
    public string AddedText => I18n.T("SettingsUxCatAddedBadge");
    public string QuickAddToolTip => I18n.T("SettingsUxCatQuickAddTip");
    public string CheckToolTip => I18n.T("SettingsUxCatCheckTip");

    public BitmapSource? AppIconSource => Item.AppIconSource;
    public Visibility AppIconVisibility => Item.AppIconSource != null ? Visibility.Visible : Visibility.Collapsed;
    public Geometry? VectorIconGeometry { get; }
    public Visibility VectorIconVisibility => Item.AppIconSource == null ? Visibility.Visible : Visibility.Collapsed;

    private static readonly Geometry FallbackGeometry = BuildFallbackGeometry();

    private static Geometry BuildFallbackGeometry()
    {
        var g = Geometry.Parse("M12,2A10,10 0 1,0 22,12A10,10 0 0,0 12,2M11,7H13V13H11V7M11,15H13V17H11V15Z");
        g.Freeze();
        return g;
    }

    private static readonly Dictionary<string, Geometry> VectorCache = new(StringComparer.OrdinalIgnoreCase);

    private static Geometry ResolveVectorIcon(string? iconKey)
    {
        string key = string.IsNullOrWhiteSpace(iconKey) ? "Action" : iconKey;
        lock (VectorCache)
        {
            if (VectorCache.TryGetValue(key, out var cached)) return cached;
        }
        Geometry resolved = FallbackGeometry;
        try
        {
            string? pathData = IconHelper.GetSvgPathByKey(key);
            if (!string.IsNullOrWhiteSpace(pathData))
            {
                var parsed = Geometry.Parse(pathData);
                parsed.Freeze();
                resolved = parsed;
            }
        }
        catch { resolved = FallbackGeometry; }
        lock (VectorCache) VectorCache[key] = resolved;
        return resolved;
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public bool IsAdded
    {
        get => _isAdded;
        set
        {
            if (_isAdded != value)
            {
                _isAdded = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AddedVisibility));
            }
        }
    }

    public Visibility AddedVisibility => _isAdded ? Visibility.Visible : Visibility.Collapsed;

    public ActionCatalogEntryViewModel(ActionCatalogItem item, bool isAdded, bool isSelected)
    {
        Item = item;
        _isAdded = isAdded;
        _isSelected = isSelected;
        VectorIconGeometry = item.AppIconSource == null ? ResolveVectorIcon(item.IconKey) : null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class StudioActionCatalog : WpfUserControl
{
    public event Action<ActionCatalogItem>? QuickFillRequested;
    public event Action<IReadOnlyList<ActionCatalogItem>>? BatchFillRequested;
    public Func<ActionCatalogItem, bool>? IsItemAddedPredicate { get; set; }

    private readonly ObservableCollection<ActionCatalogEntryViewModel> _visibleEntries = new();
    private readonly Dictionary<string, ActionCatalogItem> _checkedItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _searchDebounce;
    private CancellationTokenSource? _appSearchCts;
    private ActionCatalogCategory _activeCategory = ActionCatalogCategory.Apps;
    private string _sourceFilter = "all";
    private bool _hasLoadedOnce;
    private bool _isLocalizing;
    private WpfPoint? _dragStartPoint;
    private ActionCatalogItem? _dragCandidateItem;

    public StudioActionCatalog()
    {
        InitializeComponent();
        CatalogListBox.ItemsSource = _visibleEntries;
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchDebounce.Tick += async (_, _) =>
        {
            _searchDebounce.Stop();
            await ReloadCurrentCategoryAsync();
        };
        Localize();
    }

    public async Task EnsureLoadedAsync()
    {
        if (_hasLoadedOnce)
        {
            RefreshAddedBadges();
            return;
        }
        _hasLoadedOnce = true;
        await ReloadCurrentCategoryAsync();
    }

    public void Localize()
    {
        _isLocalizing = true;
        try
        {
            CatAppsRadio.Content = I18n.T("SettingsUxCatApps");
            CatHotkeysRadio.Content = I18n.T("SettingsUxCatHotkeys");
            CatSystemRadio.Content = I18n.T("SettingsUxCatSystem");
            CatControlRadio.Content = I18n.T("SettingsUxCatControl");
            CatPluginsRadio.Content = I18n.T("SettingsUxCatPlugins");

            SrcAllRadio.Content = I18n.T("SettingsUxSrcAll");
            SrcDesktopRadio.Content = I18n.T("SettingsUxSrcDesktop");
            SrcStoreRadio.Content = I18n.T("SettingsUxSrcStore");
            SrcPortableRadio.Content = I18n.T("SettingsUxSrcPortable");

            SearchBox.ToolTip = I18n.T("SettingsUxCatSearchHint");
            SearchPlaceholderText.Text = I18n.T("SettingsUxCatSearchHint");
            SearchButton.ToolTip = I18n.T("SettingsUxCatSearchBtnTip");
            RescanButton.ToolTip = I18n.T("SettingsUxCatScanTip");
            CustomHotkeyTitleText.Text = I18n.T("SettingsUxCustomHkTitle");
            CustomHotkeyKeysBox.ToolTip = I18n.T("SettingsUxCustomHkKeysPh");
            CustomHotkeyNameBox.ToolTip = I18n.T("SettingsUxCustomHkNamePh");
            CustomHotkeyQuickAddBtn.ToolTip = I18n.T("SettingsUxCatQuickAddTip");
            BatchFillButton.Content = I18n.T("SettingsUxCatBatchFill");
            ClearSelectionButton.Content = I18n.T("SettingsUxCatClearSel");
            DragHintText.Text = I18n.T("SettingsUxCatDragHint");

            UpdateCustomHotkeyPreview();
            UpdateBatchBar();
            if (_hasLoadedOnce) _ = ReloadCurrentCategoryAsync();
        }
        finally { _isLocalizing = false; }
    }

    public void RefreshAddedBadges()
    {
        if (IsItemAddedPredicate == null) return;
        foreach (var vm in _visibleEntries)
            vm.IsAdded = IsItemAddedPredicate(vm.Item);
    }

    private async Task ReloadCurrentCategoryAsync(bool forceRescan = false)
    {
        CancelPendingAppSearch();
        string query = SearchBox?.Text ?? "";
        UpdateSearchPlaceholder();
        bool isApps = _activeCategory == ActionCatalogCategory.Apps;
        bool isHotkeys = _activeCategory == ActionCatalogCategory.Hotkeys;

        SourceFilterPanel.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;
        RescanButton.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;
        CustomHotkeyCard.Visibility = isHotkeys ? Visibility.Visible : Visibility.Collapsed;

        List<ActionCatalogItem> items;
        int totalLibraryCount = 0;
        if (isApps)
        {
            var cts = new CancellationTokenSource();
            _appSearchCts = cts;
            EmptyStateText.Text = I18n.T("SettingsUxCatScanning");
            EmptyStateText.Visibility = _visibleEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            try
            {
                var res = await ActionCatalogService.SearchAppsDetailedAsync(query, _sourceFilter, cts.Token, forceRescan);
                if (cts.IsCancellationRequested) return;
                items = res.Items;
                totalLibraryCount = res.TotalCount;
            }
            catch (OperationCanceledException) { return; }
            catch { items = []; }
        }
        else if (isHotkeys)
        {
            items = ActionCatalogService.FilterItems(ActionCatalogService.GetHotkeyPresets(), query);
        }
        else if (_activeCategory == ActionCatalogCategory.System)
        {
            items = ActionCatalogService.FilterItems(ActionCatalogService.GetSystemFunctionItems(), query);
        }
        else if (_activeCategory == ActionCatalogCategory.Control)
        {
            items = ActionCatalogService.FilterItems(ActionCatalogService.GetSystemControlItems(), query);
        }
        else
        {
            items = ActionCatalogService.FilterItems(ActionCatalogService.GetPluginActionItems(), query);
        }

        _visibleEntries.Clear();
        foreach (var item in items)
        {
            bool added = IsItemAddedPredicate?.Invoke(item) ?? false;
            bool checkedItem = _checkedItems.ContainsKey(item.Id);
            _visibleEntries.Add(new ActionCatalogEntryViewModel(item, added, checkedItem));
        }

        CatalogCountText.Text = isApps && !string.IsNullOrWhiteSpace(query)
            ? I18n.TF("SettingsUxCatCountFilteredFmt", items.Count, totalLibraryCount)
            : I18n.TF("SettingsUxCatCountFmt", isApps ? totalLibraryCount : items.Count);
        bool empty = items.Count == 0;
        EmptyStateText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            EmptyStateText.Text = I18n.T(_activeCategory == ActionCatalogCategory.Plugins
                ? "SettingsUxCatPluginsEmpty"
                : "SettingsUxCatEmpty");
        }
    }

    private void UpdateSearchPlaceholder()
    {
        if (SearchPlaceholderText != null && SearchBox != null)
            SearchPlaceholderText.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelPendingAppSearch()
    {
        if (_appSearchCts != null)
        {
            try { _appSearchCts.Cancel(); _appSearchCts.Dispose(); } catch { }
            _appSearchCts = null;
        }
    }

    private void CategoryRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isLocalizing || sender is not WpfRadioButton { Tag: string tag }) return;
        if (!Enum.TryParse<ActionCatalogCategory>(tag, out var cat)) return;
        _activeCategory = cat;
        if (_hasLoadedOnce) _ = ReloadCurrentCategoryAsync();
    }

    private void SourceRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isLocalizing || sender is not WpfRadioButton { Tag: string tag }) return;
        _sourceFilter = tag;
        if (_hasLoadedOnce && _activeCategory == ActionCatalogCategory.Apps) _ = ReloadCurrentCategoryAsync();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSearchPlaceholder();
        if (!_hasLoadedOnce || _isLocalizing) return;
        _searchDebounce.Stop();
        if (_activeCategory == ActionCatalogCategory.Apps) _searchDebounce.Start();
        else _ = ReloadCurrentCategoryAsync();
    }

    private void SearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _searchDebounce.Stop();
        _ = ReloadCurrentCategoryAsync();
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        _searchDebounce.Stop();
        SearchBox?.Focus();
        if (_hasLoadedOnce) _ = ReloadCurrentCategoryAsync();
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs e)
    {
        ActionCatalogService.RefreshAppsCache();
        await ReloadCurrentCategoryAsync(forceRescan: true);
    }

    private void CustomHotkeyInputs_Changed(object sender, TextChangedEventArgs e) => UpdateCustomHotkeyPreview();

    private void UpdateCustomHotkeyPreview()
    {
        if (CustomHotkeyPreviewTitle == null || CustomHotkeyPreviewKeys == null) return;
        string keys = (CustomHotkeyKeysBox?.Text ?? "").Trim();
        string name = (CustomHotkeyNameBox?.Text ?? "").Trim();
        CustomHotkeyPreviewTitle.Text = string.IsNullOrEmpty(name) ? (string.IsNullOrEmpty(keys) ? I18n.T("SettingsUxCustomHkEmpty") : keys) : name;
        CustomHotkeyPreviewKeys.Text = string.IsNullOrEmpty(keys) ? I18n.T("SettingsUxCustomHkKeysPh") : keys;
    }

    private void ModChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string mod }) return;
        string cur = CustomHotkeyKeysBox.Text ?? "";
        if (!cur.Contains(mod, StringComparison.OrdinalIgnoreCase))
            CustomHotkeyKeysBox.Text = mod + cur;
    }

    private void CustomHotkeyQuickAddBtn_Click(object sender, RoutedEventArgs e)
    {
        var item = ActionCatalogService.CreateCustomHotkey(CustomHotkeyNameBox.Text, CustomHotkeyKeysBox.Text);
        if (item != null) QuickFillRequested?.Invoke(item);
    }

    private void CustomHotkeyDragChip_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsButtonClick(e.OriginalSource as DependencyObject)) return;
        _dragStartPoint = e.GetPosition(this);
        _dragCandidateItem = ActionCatalogService.CreateCustomHotkey(CustomHotkeyNameBox.Text, CustomHotkeyKeysBox.Text);
    }

    private void CustomHotkeyDragChip_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e) =>
        TryStartDrag(e);

    private void CatalogListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsButtonClick(e.OriginalSource as DependencyObject) || IsCheckBoxClick(e.OriginalSource as DependencyObject))
        {
            _dragStartPoint = null;
            _dragCandidateItem = null;
            return;
        }
        var source = e.OriginalSource as DependencyObject;
        if (source != null && ItemsControl.ContainerFromElement(CatalogListBox, source) is ListBoxItem { DataContext: ActionCatalogEntryViewModel vm })
        {
            _dragStartPoint = e.GetPosition(this);
            _dragCandidateItem = vm.Item;
        }
        else
        {
            _dragStartPoint = null;
            _dragCandidateItem = null;
        }
    }

    private void CatalogListBox_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e) =>
        TryStartDrag(e);

    private void TryStartDrag(System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStartPoint is not { } start || _dragCandidateItem is not { } item) return;
        WpfPoint pos = e.GetPosition(this);
        if (Math.Abs(pos.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _dragStartPoint = null;
        _dragCandidateItem = null;
        try
        {
            var data = new WpfDataObject(ActionCatalogItem.DragDataFormat, item);
            WpfDragDrop.DoDragDrop(this, data, System.Windows.DragDropEffects.Copy);
        }
        catch { /* ignore cancelled/unavailable drag loop */ }
    }

    private void ItemCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfCheckBox { DataContext: ActionCatalogEntryViewModel vm }) return;
        if (vm.IsSelected) _checkedItems[vm.Item.Id] = vm.Item;
        else _checkedItems.Remove(vm.Item.Id);
        UpdateBatchBar();
    }

    private void QuickAddButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: ActionCatalogEntryViewModel vm }) return;
        QuickFillRequested?.Invoke(vm.Item);
    }

    private void BatchFillButton_Click(object sender, RoutedEventArgs e)
    {
        if (_checkedItems.Count == 0) return;
        var batch = _checkedItems.Values.ToList();
        BatchFillRequested?.Invoke(batch);
        ClearChecked();
    }

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e) => ClearChecked();

    private void ClearChecked()
    {
        _checkedItems.Clear();
        foreach (var vm in _visibleEntries) vm.IsSelected = false;
        UpdateBatchBar();
    }

    private void UpdateBatchBar()
    {
        int count = _checkedItems.Count;
        BatchActionBar.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DragHintText.Visibility = count > 0 ? Visibility.Collapsed : Visibility.Visible;
        SelectedCountText.Text = I18n.TF("SettingsUxCatSelectedFmt", count);
    }

    private static bool IsButtonClick(DependencyObject? obj)
    {
        for (var cur = obj; cur != null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is WpfButtonBase) return true;
        return false;
    }

    private static bool IsCheckBoxClick(DependencyObject? obj)
    {
        for (var cur = obj; cur != null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is WpfCheckBox) return true;
        return false;
    }
}
