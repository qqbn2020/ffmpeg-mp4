using System.Windows;
using VideoSubtitleStudio.Models;
using WinForms = System.Windows.Forms;

namespace VideoSubtitleStudio;

public partial class SettingsWindow : Window
{
    public AppSettings Result { get; private set; }

    public SettingsWindow(AppSettings initial)
    {
        InitializeComponent();
        Result = initial;
        FormatCombo.ItemsSource = new[]
        {
            "MP4 · H.264 + AAC", "MP4 · H.265 + AAC", "MKV · H.264 + AAC",
            "MKV · H.265 + AAC", "仅无损重封装（保持原容器）"
        };
        QualityCombo.ItemsSource = new[] { "高质量 CRF 20", "均衡 CRF 23", "小体积 CRF 26" };
        HardwareCombo.ItemsSource = new[] { "自动（优先 GPU，失败回退）", "NVIDIA NVENC", "AMD AMF", "仅软件编码" };
        ResolutionCombo.ItemsSource = new[] { "保持原分辨率", "最高 1080p", "最高 720p", "最高 480p" };
        ConcurrencyCombo.ItemsSource = new[] { "1 路", "2 路", "3 路", "4 路" };
        CollisionCombo.ItemsSource = new[] { "自动编号", "覆盖同名", "跳过同名" };

        FormatCombo.SelectedIndex = (int)initial.OutputFormat;
        QualityCombo.SelectedIndex = (int)initial.Quality;
        HardwareCombo.SelectedIndex = (int)initial.Hardware;
        ResolutionCombo.SelectedIndex = (int)initial.Resolution;
        ConcurrencyCombo.SelectedIndex = Math.Clamp(initial.Concurrency, 1, 4) - 1;
        CollisionCombo.SelectedIndex = (int)initial.Collision;
        FallbackCheck.IsChecked = initial.HardwareFallback;
        OutputDirBox.Text = initial.OutputDirectory;
        TemplateBox.Text = initial.FileNameTemplate;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new WinForms.FolderBrowserDialog { Description = "选择默认输出目录" };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
            OutputDirBox.Text = dlg.SelectedPath;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Result.OutputFormat = (OutputFormat)FormatCombo.SelectedIndex;
        Result.Quality = (QualityPreset)QualityCombo.SelectedIndex;
        Result.Hardware = (HardwareMode)HardwareCombo.SelectedIndex;
        Result.Resolution = (ResolutionMode)ResolutionCombo.SelectedIndex;
        Result.Concurrency = ConcurrencyCombo.SelectedIndex + 1;
        Result.Collision = (CollisionMode)CollisionCombo.SelectedIndex;
        Result.HardwareFallback = FallbackCheck.IsChecked == true;
        Result.OutputDirectory = OutputDirBox.Text.Trim();
        Result.FileNameTemplate = string.IsNullOrWhiteSpace(TemplateBox.Text) ? "{name}" : TemplateBox.Text.Trim();
        DialogResult = true;
        Close();
    }
}
