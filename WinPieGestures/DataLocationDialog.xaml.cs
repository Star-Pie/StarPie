using System;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace WinPieGestures;

public partial class DataLocationDialog : Window
{
    public bool RequestRestart { get; private set; }

    public DataLocationDialog()
    {
        InitializeComponent();
        AppThemeManager.ApplyTheme(this, ConfigManager.CurrentConfig?.AppTheme ?? "System");

        Title = I18n.T("DataLocationDialogTitle");
        HeaderText.Text = I18n.T("DataLocationDialogHeader");
        CurrentPathText.Text = I18n.TF("DataLocationDialogCurrent", ApplicationDataPaths.Root);

        ModeDefaultRadio.Content = I18n.T("DataLocationModeDefault");
        ModeDefaultDescText.Text = I18n.TF("DataLocationModeDefaultDesc", Path.Combine(ApplicationDataPaths.LocalAppData, "StarPie"));

        ModePortableRadio.Content = I18n.T("DataLocationModePortable");
        ModePortableDescText.Text = I18n.TF("DataLocationModePortableDesc", Path.Combine(AppContext.BaseDirectory, ApplicationDataPaths.PortableDataDirectory));

        ModeCustomRadio.Content = I18n.T("DataLocationModeCustom");
        ModeCustomDescText.Text = I18n.T("DataLocationModeCustomDesc");

        BrowseCustomPathButton.Content = I18n.T("DataLocationBrowse");
        CopyCurrentDataCheckBox.Content = I18n.T("DataLocationCopyExisting");
        RestartNoteText.Text = I18n.T("DataLocationRestartNote");
        CancelButton.Content = I18n.T("ShrinkSectorCancel");
        SaveButton.Content = I18n.T("DataLocationSave");

        string mode = ApplicationDataPaths.DescribeCurrentMode();
        if (mode == "Custom")
        {
            ModeCustomRadio.IsChecked = true;
            CustomPathTextBox.Text = ApplicationDataPaths.Root;
        }
        else if (mode == "Portable")
        {
            ModePortableRadio.IsChecked = true;
        }
        else
        {
            ModeDefaultRadio.IsChecked = true;
        }
        UpdateCustomPathEnabled();
    }

    private void ModeRadio_Changed(object sender, RoutedEventArgs e)
    {
        UpdateCustomPathEnabled();
    }

    private void UpdateCustomPathEnabled()
    {
        if (CustomPathPanel == null) return;
        bool custom = ModeCustomRadio.IsChecked == true;
        CustomPathPanel.IsEnabled = custom;
        CustomPathPanel.Opacity = custom ? 1.0 : 0.5;
    }

    private void BrowseCustomPathButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog
        {
            Title = I18n.T("DataLocationModeCustom")
        };
        if (Directory.Exists(CustomPathTextBox.Text))
        {
            picker.InitialDirectory = CustomPathTextBox.Text;
        }
        if (picker.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(picker.FolderName))
        {
            CustomPathTextBox.Text = picker.FolderName;
            ModeCustomRadio.IsChecked = true;
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        string mode = ModeCustomRadio.IsChecked == true
            ? "Custom"
            : ModePortableRadio.IsChecked == true
                ? "Portable"
                : "Default";
        string customPath = CustomPathTextBox.Text.Trim();
        bool copyData = CopyCurrentDataCheckBox.IsChecked == true;

        try
        {
            ApplicationDataPaths.ApplyDataLocationPreference(mode, customPath, copyData);
            var answer = MessageBox.Show(
                this,
                I18n.T("DataLocationSavedRestartPrompt"),
                I18n.T("DataLocationDialogTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            RequestRestart = answer == MessageBoxResult.Yes;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            ErrorText.Text = I18n.TF("DataLocationApplyFailed", ex.Message);
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
