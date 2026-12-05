using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace SymplySum;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private int _bigArgb;
    private int _smallArgb;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _bigArgb = settings.BigColorArgb;
        _smallArgb = settings.SmallColorArgb;

        ThresholdText.Text = settings.ThresholdPercent.ToString("0.#");
        UpdatePreviews();
        SelectUnit(settings.Unit);
        SortCombo.SelectedIndex = settings.SortBySize ? 0 : 1;
        BasisRootRadio.IsChecked = !settings.PercentBasisDriveUsed;
        BasisDriveRadio.IsChecked = settings.PercentBasisDriveUsed;
        CompressionCheck.IsChecked = settings.ConsiderCompression;
        ShowFilesCheck.IsChecked = settings.ShowFiles;
        AutoStartCheck.IsChecked = settings.AutoStart;
    }

    private void SelectUnit(string unit)
    {
        for (int i = 0; i < UnitCombo.Items.Count; i++)
        {
            if (UnitCombo.Items[i] is ComboBoxItem item && item.Content?.ToString() == unit)
            {
                UnitCombo.SelectedIndex = i;
                return;
            }
        }
        UnitCombo.SelectedIndex = 0;
    }

    private void UpdatePreviews()
    {
        BigColorPreview.Background = new SolidColorBrush(Color.FromArgb(
            (byte)(_bigArgb >> 24), (byte)(_bigArgb >> 16), (byte)(_bigArgb >> 8), (byte)_bigArgb));
        SmallColorPreview.Background = new SolidColorBrush(Color.FromArgb(
            (byte)(_smallArgb >> 24), (byte)(_smallArgb >> 16), (byte)(_smallArgb >> 8), (byte)_smallArgb));
    }

    private static bool PickColor(ref int argb)
    {
        using var dialog = new Forms.ColorDialog
        {
            Color = System.Drawing.Color.FromArgb(argb),
            FullOpen = true,
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return false;
        argb = dialog.Color.ToArgb();
        return true;
    }

    private void BigColor_Click(object sender, RoutedEventArgs e)
    {
        if (PickColor(ref _bigArgb)) UpdatePreviews();
    }

    private void SmallColor_Click(object sender, RoutedEventArgs e)
    {
        if (PickColor(ref _smallArgb)) UpdatePreviews();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(ThresholdText.Text, out double threshold) || threshold < 0 || threshold > 100)
        {
            MessageBox.Show(this, "しきい値は 0〜100 (%) で指定してください。",
                "SymplySum", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _settings.ThresholdPercent = threshold;
        _settings.BigColorArgb = _bigArgb;
        _settings.SmallColorArgb = _smallArgb;
        _settings.Unit = (UnitCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Bytes";
        _settings.SortBySize = SortCombo.SelectedIndex == 0;
        _settings.PercentBasisDriveUsed = BasisDriveRadio.IsChecked == true;
        _settings.ConsiderCompression = CompressionCheck.IsChecked == true;
        _settings.ShowFiles = ShowFilesCheck.IsChecked == true;
        _settings.AutoStart = AutoStartCheck.IsChecked == true;
        _settings.Save();
        DialogResult = true;
        Close();
    }
}
