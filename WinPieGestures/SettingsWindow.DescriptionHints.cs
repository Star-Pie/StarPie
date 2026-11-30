using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace WinPieGestures;

public partial class SettingsWindow
{
    private bool _descriptionHintsInitialized;
    private readonly List<(TextBlock Desc, Border Badge)> _descriptionHintPairs = new();

    private static readonly (string TitleName, string DescName)[] DescriptionHintTargets =
    [
        // 页头副标题
        ("TriggerPageHeader", "TriggerPageSubheader"),
        ("AppearancePageHeader", "AppearancePageSubheader"),
        ("GesturesPageHeader", "GesturesPageSubheader"),
        ("PluginsPageHeader", "PluginsPageSubheader"),
        ("Tab4_AboutTitleText", "Tab4_AboutDescText"),
        // 触发设置页
        ("TriggerRecorderTitleText", "TriggerRecorderDescText"),
        ("TriggerInvocationTitle", "TriggerInvocationHint"),
        ("Tab0_TriggerThresholdTitleText", "Tab0_TriggerThresholdDescText"),
        ("PinnedNavKeysTitleText", "PinnedNavKeysDescText"),
        ("IsolationModeTitleText", "ProcessListDescText"),
        ("Tab0_ProcessCustomTriggerCardTitle", "Tab0_ProcessCustomTriggerCardDesc"),
        ("SceneIsolationTitleText", "SceneIsolationDescText"),
        ("FullScreenOptionTitleText", "FullScreenOptionDescText"),
        ("SensitivityTitleText", "SensitivityDescText"),
        ("Tab0_CoreDeadzoneTitleText", "Tab0_CoreDeadzoneDescText"),
        ("MouseReleaseDebounceTitleText", "MouseReleaseDebounceDescText"),
        ("MouseReleaseDebounceValueLabel", "MouseReleaseDebounceValueDescText"),
        ("EnableMultiTierCheckBox", "Tab0_MultiTierDescText"),
        ("Tab0_SubmenuStyleTitleText", "SubmenuStyleDescTextBlock"),
        ("AutoExpandSubRingsCheckBox", "AutoExpandSubRingsDescText"),
        ("LockParentSectorOnSubmenuCheckBox", "LockParentSectorOnSubmenuDescText"),
        ("SubWheelTriggerDistLabel", "SubWheelTriggerDistDesc"),
        ("GestureTitleText", "GestureDescText"),
        ("GestureEnableText", "GestureEnableDescText"),
        ("OuterEscapeTitleText", "OuterEscapeDescText"),
        ("OuterEscapeCheckboxTitleText", "OuterEscapeCheckboxDescText"),
        ("OuterEscapeDistanceTitleText", "OuterEscapeDistanceDescText"),
        ("CancelActionTitleText", "CancelActionDescText"),
        ("EdgeOverflowTitleText", "EdgeOverflowDescText"),
        ("Tab0_EdgeOverflowStrategyLabel", "Tab0_EdgeOverflowStrategyDesc"),
        ("Tab0_EdgeOverflowMarginXLabel", "Tab0_EdgeOverflowMarginXDesc"),
        ("Tab0_EdgeOverflowMarginYLabel", "Tab0_EdgeOverflowMarginYDesc"),
        ("AnimSpeedTitleText", "AnimSpeedDescText"),
        ("VolumeDragTitleText", "VolumeDragDescText"),
        ("VolumeCancelRatioLabel", "VolumeCancelRatioDesc"),
        ("VolumeFlickFarLabel", "VolumeFlickFarDesc"),
        ("VolumeFlickJumpLabel", "VolumeFlickJumpDesc"),
        ("TriggerSimulatorTitle", "TriggerSimulatorHint"),
        // 外观样式页
        ("CustomColorsExpanderTitleText", "CustomColorsExpanderDescText"),
        ("SubCustomColorsExpanderTitleText", "SubCustomColorsExpanderDescText"),
        ("ShowCoreCircleCheckBox", "ShowCoreCircleDescText"),
        ("LayerIndicatorSectionTitle", "LayerIndicatorSectionDesc"),
        ("PortalAppearanceTitleText", "PortalAppearanceDescText"),
        ("PortalFadeOpacityValueText", "PortalFadeHighlightHintText"),
        // 手势动作页
        ("FocusLaunchAsUserTitleText", "FocusLaunchAsUserSubtitleText"),
        ("TileGlobalTitleText", "TileGlobalDescText"),
        ("TileMinimizeText", "TileExcludeMinimizedHintText"),
        // 系统设置与关于页
        ("LanguageTitleText", "LanguageDescText"),
        ("UiFontTitle", "UiFontHint"),
        ("OcrCardTitleText", "OcrCardDescText"),
        ("StartInTrayTitle", "StartInTrayHint"),
        ("StartupTitleText", "StartupDescText"),
        ("AutoStartAsAdminTitleText", "AutoStartAsAdminDescText"),
        ("ElevateTitleText", "ElevateDescText"),
        ("MemoryOptTitleText", "MemoryOptDescText"),
        ("BackupTitleText", "BackupDescText"),
        ("LogsTitleText", "LogsDescText"),
        ("UpdateSilentCheckTitleText", "UpdateSilentCheckDescText"),
        ("UpdateChannelTitleText", "UpdateChannelDescText"),
        ("UpdateSourceTitleText", "UpdateSourceDescText"),
        ("UpdateProxyTitleText", "UpdateProxyDescText"),
        ("RollbackSectionTitleText", "RollbackSectionDescText"),
    ];

    private void InitializeDescriptionHints()
    {
        if (_descriptionHintsInitialized) return;
        _descriptionHintsInitialized = true;

        foreach (var (titleName, descName) in DescriptionHintTargets)
        {
            if (FindName(titleName) is not FrameworkElement title ||
                FindName(descName) is not TextBlock desc)
            {
                continue;
            }

            var badge = CreateDescriptionHelpBadge(desc);
            if (AttachBadgeBesideTitle(title, badge))
            {
                _descriptionHintPairs.Add((desc, badge));
            }
        }

        LocalizeDescriptionHintsToggle();
        ApplyDescriptionHintsState();
    }

    private Border CreateDescriptionHelpBadge(TextBlock desc)
    {
        var glyph = new TextBlock
        {
            Text = "?",
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var badge = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Help,
            Child = glyph
        };
        badge.SetResourceReference(Border.BackgroundProperty, "SubtleCardBrush");
        badge.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

        var tipText = new TextBlock
        {
            MaxWidth = 360,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            LineHeight = 18
        };
        tipText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        tipText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = desc });

        badge.ToolTip = new System.Windows.Controls.ToolTip
        {
            Content = tipText,
            Padding = new Thickness(10, 7, 10, 7)
        };
        ToolTipService.SetInitialShowDelay(badge, 120);
        ToolTipService.SetShowDuration(badge, 30000);
        ToolTipService.SetBetweenShowDelay(badge, 80);
        badge.SetBinding(AutomationProperties.HelpTextProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = desc });

        badge.MouseEnter += (_, _) =>
        {
            badge.SetResourceReference(Border.BackgroundProperty, "NavTabActiveBgBrush");
            badge.SetResourceReference(Border.BorderBrushProperty, "AccentPrimaryBrush");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentPrimaryBrush");
        };
        badge.MouseLeave += (_, _) =>
        {
            badge.SetResourceReference(Border.BackgroundProperty, "SubtleCardBrush");
            badge.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        };
        badge.PreviewMouseLeftButtonDown += (_, e) => e.Handled = true;
        return badge;
    }

    private static bool AttachBadgeBesideTitle(FrameworkElement title, Border badge)
    {
        var logicalParent = LogicalTreeHelper.GetParent(title);
        if (logicalParent is Expander expander && ReferenceEquals(expander.Header, title))
        {
            expander.Header = null;
            var host = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            host.Children.Add(title);
            host.Children.Add(badge);
            expander.Header = host;
            return true;
        }

        if (logicalParent is not Panel panel) return false;
        int index = panel.Children.IndexOf(title);
        if (index < 0) return false;

        if (panel is WrapPanel || (panel is StackPanel sp && sp.Orientation == Orientation.Horizontal))
        {
            panel.Children.Insert(index + 1, badge);
            return true;
        }

        int row = Grid.GetRow(title);
        int col = Grid.GetColumn(title);
        int rowSpan = Grid.GetRowSpan(title);
        int colSpan = Grid.GetColumnSpan(title);
        HorizontalAlignment hAlign = title.HorizontalAlignment;
        VerticalAlignment vAlign = title.VerticalAlignment;
        Thickness margin = title.Margin;

        panel.Children.RemoveAt(index);
        title.Margin = new Thickness(0);
        if (title is CheckBox) title.HorizontalAlignment = HorizontalAlignment.Left;

        var wrapper = new Grid
        {
            Margin = margin,
            VerticalAlignment = vAlign,
            HorizontalAlignment = hAlign == HorizontalAlignment.Stretch ? HorizontalAlignment.Left : hAlign
        };
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetRow(title, 0);
        Grid.SetColumn(title, 0);
        Grid.SetRowSpan(title, 1);
        Grid.SetColumnSpan(title, 1);
        Grid.SetColumn(badge, 1);

        wrapper.Children.Add(title);
        wrapper.Children.Add(badge);

        if (panel is Grid)
        {
            Grid.SetRow(wrapper, row);
            Grid.SetColumn(wrapper, col);
            Grid.SetRowSpan(wrapper, rowSpan);
            Grid.SetColumnSpan(wrapper, colSpan);
        }

        panel.Children.Insert(index, wrapper);
        return true;
    }

    private void ApplyDescriptionHintsState()
    {
        if (!_descriptionHintsInitialized) return;
        bool showInline = ConfigManager.CurrentConfig?.ShowInlineDescriptions == true;
        foreach (var (desc, badge) in _descriptionHintPairs)
        {
            desc.Visibility = showInline ? Visibility.Visible : Visibility.Collapsed;
            badge.Visibility = showInline ? Visibility.Collapsed : Visibility.Visible;
        }
        LocalizeDescriptionHintsToggle();
    }

    private void LocalizeDescriptionHintsToggle()
    {
        if (InlineDescriptionsToggleBtn == null) return;
        bool showInline = ConfigManager.CurrentConfig?.ShowInlineDescriptions == true;
        InlineDescriptionsToggleBtn.Content = I18n.T(showInline ? "InlineDescToggleHide" : "InlineDescToggleShow");
        InlineDescriptionsToggleBtn.ToolTip = I18n.T(showInline ? "InlineDescToggleHideTip" : "InlineDescToggleShowTip");
    }

    private void InlineDescriptionsToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || !_isUiInitialized || ConfigManager.CurrentConfig is not { } config) return;
        config.ShowInlineDescriptions = !config.ShowInlineDescriptions;
        ApplyDescriptionHintsState();
        ConfigManager.MarkConfigurationChanged();
        ScheduleAutoSave();
    }
}
