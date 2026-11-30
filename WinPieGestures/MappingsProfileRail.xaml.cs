using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinPieGestures;

internal enum StudioRailAction
{
    Select, Copy, Delete, Export, Import, AddFromProgram, AddFromWindow, AddFromFile, AddCustom,
    SelectLayer, AddLayer, AddChildLayer, AutoGroupLayers, RenameLayer, CopyLayer, DeleteLayer
}

public partial class MappingsProfileRail : UserControl
{
    private const string LayerDragFormat = "StarPie.LayerRow";
    private AppConfig? _config;
    private WheelProfile? _selection;
    private string? _tag;
    private CardRow[] _visibleCards = Array.Empty<CardRow>();
    private LanguageCode? _displayLanguage;
    private readonly HashSet<string> _collapsedLayerIds = new(StringComparer.OrdinalIgnoreCase);
    private WheelLayer? _autoExpandedForLayer;
    private Point? _dragStartPoint;
    private LayerRow? _dragSourceRow;
    private sealed record CardRow(WheelProfile Profile, bool Selected, bool ShowLayers, string Glyph,
        string Summary, string TagCaption, string IconKey, LayerRow[] Layers)
    {
        public bool CanDelete => !string.Equals(Profile.ProcessName, "Global", StringComparison.OrdinalIgnoreCase);
        public bool HasTags => TagCaption.Length > 0;
        public string Export => I18n.T("StudioRailExport");
        public string Copy => I18n.T("StudioRailCopy");
        public string Delete => I18n.T("StudioRailDelete");
        public string AddLayer => I18n.T("AddLayer");
    }
    private sealed record LayerRow(WheelProfile Profile, WheelLayer Layer, bool Selected, string Caption, string Tooltip,
        int Depth, bool HasChildren, bool IsCollapsed)
    {
        public string Actions => I18n.T("StudioRailLayerMenu");
        public bool IsNested => Depth > 0;
        public Thickness IndentMargin => new(Math.Min(Depth, 4) * 14, 0, 0, 0);
        public string ExpandGlyph => IsCollapsed ? "▸" : "▾";
        public string ExpandToolTip => I18n.T("LayerGroupExpandCollapse");
    }
    internal event Action<StudioRailAction, WheelProfile?, WheelLayer?>? Requested;
    internal event Action<WheelProfile, WheelLayer, WheelLayer?>? LayerParentChangeRequested;
    internal Func<WheelProfile,Task<BitmapSource?>>? LoadIcon { get; set; }

    public MappingsProfileRail() => InitializeComponent();

    internal void EnsureExpanded(WheelLayer? layer)
    {
        if (layer != null && !string.IsNullOrWhiteSpace(layer.LayerId))
        {
            _collapsedLayerIds.Remove(layer.LayerId);
        }
    }

    internal static string GlyphFor(WheelProfile p) =>
        string.Equals(p.ProcessName, "Global", StringComparison.OrdinalIgnoreCase) ? "◎" : p.UseApplicationContext ? "▣" : "◈";

    internal void Refresh(AppConfig config, WheelProfile? selected)
    {
        _config = config;
        _selection = selected;
        Title.Text = I18n.T("StudioRailLibrary");
        Search.ToolTip = Hint.Text = I18n.T("StudioRailSearch");
        AutomationProperties.SetName(Search, Hint.Text);
        AutomationProperties.SetName(Filter, I18n.T("StudioRailTagFilter"));
        Add.Content = I18n.T("AddProfileShort");
        Import.Content = I18n.T("StudioRailImport");
        NoMatch.Text = I18n.T("StudioRailNoMatch");
        if (_tag != null && !AllTags().Contains(_tag, StringComparer.OrdinalIgnoreCase)) _tag = null;
        RenderCards();
    }

    private IEnumerable<string> AllTags() =>
        _config?.Profiles.SelectMany(p => p.Tags).Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase) ?? Enumerable.Empty<string>();

    private void RenderCards()
    {
        if (_config == null) return;
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Filter.ToolTip = _tag == null ? I18n.T("StudioRailTagFilter") : "#" + _tag;
        Filter.FontWeight = _tag == null ? FontWeights.Normal : FontWeights.Bold;
        Filter.Content = _tag == null ? "#" : "# ✓";
        bool advanced = string.Equals(_config.ConfigMode, "Pro", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(_config.ConfigMode, "Advanced", StringComparison.OrdinalIgnoreCase);
        var graph = advanced ? new PortalReferenceAnalyzer(_config.Profiles) : null;
        var rows = _config.Profiles.Where(p => StudioProfileLibrary.Matches(p, Search.Text, _tag))
            .Select(p => CreateCard(p, advanced, graph)).ToArray();
        if (_displayLanguage != I18n.CurrentLanguage || !SameRows(_visibleCards, rows))
        {
            _visibleCards = rows;
            _displayLanguage = I18n.CurrentLanguage;
            Cards.ItemsSource = rows;
        }
        NoMatch.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool SameRows(CardRow[] old, CardRow[] next)
    {
        if (old.Length != next.Length) return false;
        for (int i = 0; i < next.Length; i++)
        {
            var row = old[i];
            var updated = next[i];
            if ((row with { Layers = updated.Layers }) != updated || !row.Layers.SequenceEqual(updated.Layers)) return false;
        }
        return true;
    }

    private CardRow CreateCard(WheelProfile profile, bool advanced, PortalReferenceAnalyzer? graph)
    {
        bool selected = ReferenceEquals(_selection, profile);
        bool showLayers = selected && advanced;
        var layers = profile.Layers;
        int count = layers?.Count ?? 0;
        int index = count == 0 ? -1 : Math.Clamp(profile.ActiveLayerIndex, 0, count - 1);
        var trigger = index < 0 ? null : ProfileTriggerRouter.GetLayerTrigger(profile, layers![index]);
        string mode = string.Equals(profile.ProcessName, "Global", StringComparison.OrdinalIgnoreCase)
            ? I18n.T("StudioRailGlobal") : I18n.T(profile.UseApplicationContext ? "StudioRailApp" : "ParallelProfileMode");
        var summary = (trigger == null ? mode : SettingsWindow.FormatTriggerDisplay(trigger)) + " · " +
            I18n.TF("StudioRailLayers", Math.Max(1, count));
        if (showLayers && layers != null && index >= 0 && !ReferenceEquals(_autoExpandedForLayer, layers[index]))
        {
            _autoExpandedForLayer = layers[index];
            foreach (string ancestorId in LayerHierarchyHelper.CollectAncestorIds(profile, layers[index]))
                _collapsedLayerIds.Remove(ancestorId);
        }
        var layerRows = !showLayers || layers == null ? Array.Empty<LayerRow>() :
            LayerHierarchyHelper.BuildDisplayOrder(profile, _collapsedLayerIds).Select(node => {
                var l = node.Layer;
                string badge = ProfilePresentation.GetLayerTriggerPresentation(_config, profile, l, false).BadgeText;
                string caption = badge + " · " + I18n.TF("StudioRailDepth", l.EffectiveMaxMenuDepth);
                var incoming = graph!.FindIncomingReferences(profile, l).ToArray();
                if (incoming.Length == 0)
                    return new LayerRow(profile, l, node.Index == index, caption, caption, node.Depth, node.HasChildren, node.IsCollapsed);
                string tooltip = I18n.TF("PortalReferences", incoming.Length) + "\n" + string.Join("\n", incoming.Select(reference =>
                    reference.Source.Profile.FriendlyName + " › " + reference.Source.Layer.DisplayName + " › " + reference.Action.Name));
                return new LayerRow(profile, l, node.Index == index, caption + " · ◎" + incoming.Length, tooltip, node.Depth, node.HasChildren, node.IsCollapsed);
            }).ToArray();
        return new(profile, selected, showLayers, GlyphFor(profile), summary,
            string.Join("  ", profile.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => "#" + t)), profile.IconKey + "|" + profile.ApplicationIconPath + "|" + profile.BoundProcesses, layerRows);
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => RenderCards();
    private void FilterClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        void Option(string? tag)
        {
            var item = new MenuItem { Header = tag == null ? I18n.T("StudioRailAllTags") : "#" + tag,
                IsCheckable = true, IsChecked = string.Equals(tag, _tag, StringComparison.OrdinalIgnoreCase) };
            item.Click += (_, _) => { _tag = tag; RenderCards(); };
            menu.Items.Add(item);
        }
        Option(null);
        foreach (var tag in AllTags()) Option(tag);
        OpenMenu(Filter, menu);
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        AddMenu(menu, "AddProfileFromProgram", StudioRailAction.AddFromProgram);
        AddMenu(menu, "AddProfileCaptureWindow", StudioRailAction.AddFromWindow);
        AddMenu(menu, "AddProfileBrowseExe", StudioRailAction.AddFromFile);
        AddMenu(menu, "AddProfileCustom", StudioRailAction.AddCustom);
        OpenMenu(Add, menu);
    }

    private static void OpenMenu(Button button, ContextMenu menu)
    {
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void AddMenu(ContextMenu menu, string key, StudioRailAction action, LayerRow? row = null, bool enabled = true)
    {
        var item = new MenuItem { Header = I18n.T(key), IsEnabled = enabled };
        item.Click += (_, _) => Requested?.Invoke(action, row?.Profile, row?.Layer);
        menu.Items.Add(item);
    }

    private void LayerRightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        LayerMenuClick(sender, e);
        e.Handled = true;
    }

    private void LayerMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LayerRow row } button) return;
        var menu = new ContextMenu();
        AddMenu(menu, "AddLayer", StudioRailAction.AddLayer, row);
        AddMenu(menu, "LayerGroupAddChild", StudioRailAction.AddChildLayer, row);
        AddMenu(menu, "RenameLayerBtnText", StudioRailAction.RenameLayer, row);
        AddMenu(menu, "CopyLayerBtnText", StudioRailAction.CopyLayer, row);
        AddMenu(menu, "DeleteLayerBtnText", StudioRailAction.DeleteLayer, row, row.Profile.Layers.Count > 1);
        if (row.Profile.Layers.Count >= 2)
        {
            menu.Items.Add(new Separator());
            var groupSubmenu = new MenuItem { Header = I18n.T("LayerGroupMoveUnder") };
            bool hasParent = !string.IsNullOrWhiteSpace(row.Layer.ParentLayerId);
            if (hasParent)
            {
                var rootItem = new MenuItem { Header = I18n.T("LayerGroupMoveToRoot") };
                rootItem.Click += (_, _) => LayerParentChangeRequested?.Invoke(row.Profile, row.Layer, null);
                groupSubmenu.Items.Add(rootItem);
                groupSubmenu.Items.Add(new Separator());
            }

            int addedTargets = 0;
            foreach (var node in LayerHierarchyHelper.BuildDisplayOrder(row.Profile, null))
            {
                if (!LayerHierarchyHelper.CanSetParent(row.Profile, row.Layer, node.Layer)) continue;
                string prefix = node.Depth > 0 ? new string('　', Math.Min(node.Depth, 4)) + "└ " : "";
                bool isCurrentParent = !string.IsNullOrWhiteSpace(node.Layer.LayerId) &&
                    string.Equals(row.Layer.ParentLayerId, node.Layer.LayerId, StringComparison.OrdinalIgnoreCase);
                var targetItem = new MenuItem
                {
                    Header = prefix + node.Layer.DisplayName,
                    IsCheckable = true,
                    IsChecked = isCurrentParent
                };
                WheelLayer targetLayer = node.Layer;
                targetItem.Click += (_, _) => LayerParentChangeRequested?.Invoke(row.Profile, row.Layer, targetLayer);
                groupSubmenu.Items.Add(targetItem);
                addedTargets++;
            }

            if (addedTargets == 0 && !hasParent)
            {
                groupSubmenu.Items.Add(new MenuItem { Header = I18n.T("LayerGroupNoTargets"), IsEnabled = false });
            }
            menu.Items.Add(groupSubmenu);
            AddMenu(menu, "LayerGroupAutoByPortal", StudioRailAction.AutoGroupLayers, row);
        }
        OpenMenu(button, menu);
    }

    private void LayerExpandClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LayerRow row } || string.IsNullOrWhiteSpace(row.Layer.LayerId)) return;
        if (!_collapsedLayerIds.Add(row.Layer.LayerId))
            _collapsedLayerIds.Remove(row.Layer.LayerId);
        RenderCards();
        e.Handled = true;
    }

    private void LayerRowMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = null;
        _dragSourceRow = null;
        if (e.ChangedButton != MouseButton.Left || sender is not Border { DataContext: LayerRow row }) return;
        if (row.Profile.Layers.Count < 2) return;
        _dragStartPoint = e.GetPosition(this);
        _dragSourceRow = row;
    }

    private void LayerRowMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragStartPoint is not { } start || _dragSourceRow is not { } source) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragStartPoint = null;
            _dragSourceRow = null;
            return;
        }
        Point pos = e.GetPosition(this);
        if (Math.Abs(pos.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }
        _dragStartPoint = null;
        _dragSourceRow = null;
        if (sender is DependencyObject dragSource)
        {
            var data = new System.Windows.DataObject(LayerDragFormat, source);
            System.Windows.DragDrop.DoDragDrop(dragSource, data, System.Windows.DragDropEffects.Move);
        }
    }

    private static LayerRow? ExtractDraggedLayerRow(System.Windows.DragEventArgs e) =>
        e.Data.GetDataPresent(LayerDragFormat) ? e.Data.GetData(LayerDragFormat) as LayerRow : null;

    private void LayerRowDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is Border { DataContext: LayerRow target } border &&
            ExtractDraggedLayerRow(e) is { } dragged &&
            ReferenceEquals(dragged.Profile, target.Profile) &&
            LayerHierarchyHelper.CanSetParent(target.Profile, dragged.Layer, target.Layer))
        {
            e.Effects = System.Windows.DragDropEffects.Move;
            border.BorderBrush = TryFindResource("AccentPrimaryBrush") as Brush ?? Brushes.DeepSkyBlue;
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void LayerRowDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is Border border)
            border.BorderBrush = Brushes.Transparent;
    }

    private void LayerRowDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is not Border border) return;
        border.BorderBrush = Brushes.Transparent;
        if (border.DataContext is LayerRow target &&
            ExtractDraggedLayerRow(e) is { } dragged &&
            ReferenceEquals(dragged.Profile, target.Profile) &&
            LayerHierarchyHelper.CanSetParent(target.Profile, dragged.Layer, target.Layer))
        {
            LayerParentChangeRequested?.Invoke(target.Profile, dragged.Layer, target.Layer);
        }
        e.Handled = true;
    }

    private void ProfileHeaderDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CardRow card } &&
            ExtractDraggedLayerRow(e) is { } dragged &&
            ReferenceEquals(dragged.Profile, card.Profile) &&
            !string.IsNullOrWhiteSpace(dragged.Layer.ParentLayerId))
        {
            e.Effects = System.Windows.DragDropEffects.Move;
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void ProfileHeaderDragLeave(object sender, System.Windows.DragEventArgs e) { }

    private void ProfileHeaderDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CardRow card } &&
            ExtractDraggedLayerRow(e) is { } dragged &&
            ReferenceEquals(dragged.Profile, card.Profile) &&
            !string.IsNullOrWhiteSpace(dragged.Layer.ParentLayerId))
        {
            LayerParentChangeRequested?.Invoke(card.Profile, dragged.Layer, null);
        }
        e.Handled = true;
    }

    private void LayerClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LayerRow row })
            Requested?.Invoke(StudioRailAction.SelectLayer, row.Profile, row.Layer);
    }
    private void CardAction(object sender, StudioRailAction action)
    {
        if (sender is Button { Tag: WheelProfile profile }) Requested?.Invoke(action, profile, null);
    }
    private void SelectClick(object sender, RoutedEventArgs e) => CardAction(sender, StudioRailAction.Select);
    private void CopyClick(object sender, RoutedEventArgs e) => CardAction(sender, StudioRailAction.Copy);
    private void DeleteClick(object sender, RoutedEventArgs e) => CardAction(sender, StudioRailAction.Delete);
    private void ExportClick(object sender, RoutedEventArgs e) => CardAction(sender, StudioRailAction.Export);
    private void AddLayerClick(object sender, RoutedEventArgs e) => CardAction(sender, StudioRailAction.AddLayer);
    private void ImportClick(object sender, RoutedEventArgs e) => Requested?.Invoke(StudioRailAction.Import, null, null);
    private async void ImageLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Image { Tag: WheelProfile profile, Parent: Grid grid } image) return;
        var fallback = (TextBlock)grid.Children[0];
        image.Source = null;
        if (ProfileIconPresentation.TrySetVector(image, profile.IconKey))
        {
            fallback.Visibility = Visibility.Collapsed;
            return;
        }

        fallback.Visibility = Visibility.Visible;
        if (LoadIcon == null) return;
        var icon = await LoadIcon(profile);
        if (image.IsLoaded && ReferenceEquals(profile, image.Tag))
        {
            image.Source = icon;
            fallback.Visibility = icon == null ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
