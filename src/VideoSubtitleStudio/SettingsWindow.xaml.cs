using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using VideoSubtitleStudio.Models;
using WinForms = System.Windows.Forms;

namespace VideoSubtitleStudio;

public partial class SettingsWindow : Window
{
    public AppSettings Result { get; private set; }

    /// <summary>用户在「单任务」模式下选择恢复为全局设置</summary>
    public bool UseGlobalRequested { get; private set; }

    /// <summary>单任务模式下勾选了「同时应用到所有未开始的任务」</summary>
    public bool ApplyToAll { get; private set; }

    private readonly bool _jobMode;

    public SettingsWindow(AppSettings initial, string? title = null, bool jobMode = false)
    {
        InitializeComponent();
        Result = initial;
        _jobMode = jobMode;
        if (!string.IsNullOrWhiteSpace(title)) Title = title;
        if (jobMode)
        {
            HeaderText.Text = "单任务转换设置";
            JobModeHint.Visibility = Visibility.Visible;
            UseGlobalButton.Visibility = Visibility.Visible;
            ApplyToAllCheck.Visibility = Visibility.Visible;
        }
        FormatCombo.ItemsSource = new[]
        {
            "MP4 · H.264 + AAC", "MP4 · H.265 + AAC", "MKV · H.264 + AAC",
            "MKV · H.265 + AAC", "仅无损重封装（保持原容器）"
        };
        QualityModeCombo.ItemsSource = new[] { "固定 CRF 质量（快）", "按目标体积（两遍编码，慢）" };
        QualityCombo.ItemsSource = new[] { "高质量 CRF 20", "均衡 CRF 23", "小体积 CRF 26" };
        PresetCombo.ItemsSource = new[] { "极速 veryfast", "较快 fast", "标准 medium", "较慢 slow（压缩率最高）" };
        HardwareCombo.ItemsSource = new[] { "自动（优先 GPU，失败回退）", "NVIDIA NVENC", "AMD AMF", "仅软件编码" };
        ResolutionCombo.ItemsSource = new[] { "保持原分辨率", "最高 1080p", "最高 720p", "最高 480p" };
        AudioModeCombo.ItemsSource = new[] { "复制原音轨（不重编码）", "转 AAC（可选码率）" };
        AudioBitrateCombo.ItemsSource = new[] { "96 kbps", "128 kbps", "192 kbps", "256 kbps", "320 kbps" };
        ConcurrencyCombo.ItemsSource = new[] { "1 路", "2 路", "3 路", "4 路" };
        CollisionCombo.ItemsSource = new[] { "自动编号", "覆盖同名", "跳过同名" };

        FormatCombo.SelectedIndex = (int)initial.OutputFormat;
        QualityModeCombo.SelectedIndex = (int)initial.QualityMode;
        QualityCombo.SelectedIndex = (int)initial.Quality;
        PresetCombo.SelectedIndex = (int)initial.Preset;
        HardwareCombo.SelectedIndex = (int)initial.Hardware;
        ResolutionCombo.SelectedIndex = (int)initial.Resolution;
        AudioModeCombo.SelectedIndex = (int)initial.AudioMode;
        AudioBitrateCombo.SelectedIndex = BitrateToIndex(initial.AudioBitrateKbps);
        AudioLangBox.Text = initial.AudioLanguages;
        ConcurrencyCombo.SelectedIndex = Math.Clamp(initial.Concurrency, 1, 4) - 1;
        CollisionCombo.SelectedIndex = (int)initial.Collision;
        FallbackCheck.IsChecked = initial.HardwareFallback;
        KeepMetaCheck.IsChecked = initial.KeepMetadata;
        TargetSizeBox.Text = initial.TargetSizeMb.ToString(CultureInfo.InvariantCulture);
        TrimStartBox.Text = initial.TrimStartSeconds > 0 ? initial.TrimStartSeconds.ToString("0.###", CultureInfo.InvariantCulture) : "";
        TrimEndBox.Text = initial.TrimEndSeconds > 0 ? initial.TrimEndSeconds.ToString("0.###", CultureInfo.InvariantCulture) : "";
        OutputDirBox.Text = initial.OutputDirectory;
        TemplateBox.Text = initial.FileNameTemplate;
        NotifyOnFinishCheck.IsChecked = initial.NotifyOnFinish;
        OpenFolderOnFinishCheck.IsChecked = initial.OpenOutputFolderOnFinish;
        RevealEachOutputCheck.IsChecked = initial.RevealEachOutput;
        WebhookCheck.IsChecked = initial.WebhookEnabled;
        WebhookBox.Text = initial.WebhookUrl;

        UpdateQualityEnableState();
        UpdateAudioEnableState();
        UpdateWebhookState();
    }

    private void Webhook_Changed(object sender, RoutedEventArgs e) => UpdateWebhookState();

    private void UpdateWebhookState()
    {
        if (WebhookBox is null || WebhookCheck is null) return;
        WebhookBox.IsEnabled = WebhookCheck.IsChecked == true;
    }

    private static readonly int[] Bitrates = { 96, 128, 192, 256, 320 };

    private static int BitrateToIndex(int kbps)
    {
        var index = Array.IndexOf(Bitrates, kbps);
        if (index >= 0) return index;
        var nearest = 2;
        var best = int.MaxValue;
        for (var i = 0; i < Bitrates.Length; i++)
        {
            var diff = Math.Abs(Bitrates[i] - kbps);
            if (diff >= best) continue;
            best = diff;
            nearest = i;
        }
        return nearest;
    }

    private void QualityMode_Changed(object sender, SelectionChangedEventArgs e) => UpdateQualityEnableState();

    private void UpdateQualityEnableState()
    {
        if (QualityModeCombo is null || QualityCombo is null || TargetSizeBox is null) return;
        var bySize = QualityModeCombo.SelectedIndex == (int)QualityMode.TargetSize;
        QualityCombo.IsEnabled = !bySize;
        TargetSizeBox.IsEnabled = bySize;
    }

    private void AudioMode_Changed(object sender, SelectionChangedEventArgs e) => UpdateAudioEnableState();

    private void UpdateAudioEnableState()
    {
        if (AudioModeCombo is null || AudioBitrateCombo is null) return;
        AudioBitrateCombo.IsEnabled = AudioModeCombo.SelectedIndex == (int)AudioMode.Aac;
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

    private void UseGlobal_Click(object sender, RoutedEventArgs e)
    {
        UseGlobalRequested = true;
        ApplyToAll = ApplyToAllCheck.IsChecked == true;
        DialogResult = true;
        Close();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Result.OutputFormat = (OutputFormat)FormatCombo.SelectedIndex;
        Result.QualityMode = (QualityMode)Math.Max(0, QualityModeCombo.SelectedIndex);
        Result.Quality = (QualityPreset)Math.Max(0, QualityCombo.SelectedIndex);
        Result.Preset = (EncoderPreset)Math.Max(0, PresetCombo.SelectedIndex);
        Result.Hardware = (HardwareMode)HardwareCombo.SelectedIndex;
        Result.Resolution = (ResolutionMode)ResolutionCombo.SelectedIndex;
        Result.AudioMode = (AudioMode)Math.Max(0, AudioModeCombo.SelectedIndex);
        Result.AudioBitrateKbps = Bitrates[Math.Clamp(AudioBitrateCombo.SelectedIndex, 0, Bitrates.Length - 1)];
        Result.AudioLanguages = AudioLangBox.Text.Trim();
        Result.KeepMetadata = KeepMetaCheck.IsChecked == true;
        Result.TargetSizeMb = int.TryParse(TargetSizeBox.Text.Trim(), out var size)
            ? Math.Clamp(size, 5, 100000)
            : 300;
        Result.TrimStartSeconds = ParseSeconds(TrimStartBox.Text);
        Result.TrimEndSeconds = ParseSeconds(TrimEndBox.Text);
        if (Result.TrimEndSeconds > 0 && Result.TrimEndSeconds <= Result.TrimStartSeconds)
            Result.TrimEndSeconds = 0;
        Result.Concurrency = ConcurrencyCombo.SelectedIndex + 1;
        Result.Collision = (CollisionMode)CollisionCombo.SelectedIndex;
        Result.HardwareFallback = FallbackCheck.IsChecked == true;
        Result.OutputDirectory = OutputDirBox.Text.Trim();
        Result.FileNameTemplate = string.IsNullOrWhiteSpace(TemplateBox.Text) ? "{name}" : TemplateBox.Text.Trim();
        Result.NotifyOnFinish = NotifyOnFinishCheck.IsChecked == true;
        Result.OpenOutputFolderOnFinish = OpenFolderOnFinishCheck.IsChecked == true;
        Result.RevealEachOutput = RevealEachOutputCheck.IsChecked == true;
        Result.WebhookEnabled = WebhookCheck.IsChecked == true;
        Result.WebhookUrl = WebhookBox.Text.Trim();
        ApplyToAll = ApplyToAllCheck.IsChecked == true;
        DialogResult = true;
        Close();
    }

    private static double ParseSeconds(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : 0;
    }
}
