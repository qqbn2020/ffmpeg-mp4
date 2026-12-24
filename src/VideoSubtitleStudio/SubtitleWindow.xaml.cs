using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;
using WinForms = System.Windows.Forms;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace VideoSubtitleStudio;

public partial class SubtitleWindow : Window
{
    private readonly RuntimePaths _paths;
    private readonly string? _videoPath;
    private readonly SubtitleOptions? _globalDefault;
    private readonly TranslationSettings? _translationSettings;
    private MediaInfo? _mediaInfo;

    public SubtitleOptions Result { get; private set; }
    public TranslationOptions? ResultTranslationOverride { get; private set; }

    public SubtitleWindow(
        SubtitleOptions initial, RuntimePaths paths, string? videoPath = null,
        MediaInfo? mediaInfo = null, SubtitleOptions? globalDefault = null,
        TranslationSettings? translationSettings = null, TranslationOptions? jobTranslationOverride = null)
    {
        InitializeComponent();
        Result = initial.Clone();
        _paths = paths;
        _videoPath = videoPath;
        _mediaInfo = mediaInfo;
        _globalDefault = globalDefault;
        _translationSettings = translationSettings;

        if (videoPath is not null)
        {
            TitleText.Text = $"单任务字幕设置 · {Path.GetFileName(videoPath)}";
            ResetButton.Visibility = Visibility.Visible;
        }

        var modeRadio = initial.Mode switch
        {
            SubtitleMode.EmbeddedBurn => ModeEmbeddedBurn,
            SubtitleMode.ExternalBurn => ModeExternalBurn,
            SubtitleMode.ExternalSoft => ModeExternalSoft,
            SubtitleMode.ExtractEmbedded => ModeExtract,
            _ => ModeNone
        };
        modeRadio.IsChecked = true;

        var tracks = mediaInfo?.SubtitleTracks;
        if (tracks is { Count: > 0 })
        {
            for (var i = 0; i < tracks.Count; i++)
            {
                var t = tracks[i];
                TrackCombo.Items.Add(new ComboBoxItem
                {
                    Content = $"#{i + 1} · {t.LanguageOrTitle}{(t.IsText ? "文本" : "位图字幕")}{(t.IsForced ? " [强制]" : "")}",
                    Tag = i
                });
            }
        }
        else
        {
            for (var i = 0; i < 4; i++)
                TrackCombo.Items.Add(new ComboBoxItem { Content = $"第 {i + 1} 条内嵌字幕轨", Tag = i });
        }
        TrackCombo.SelectedIndex = Math.Clamp(initial.EmbeddedTrackIndex, 0, TrackCombo.Items.Count - 1);

        ExternalBox.Text = initial.ExternalPath;
        LangBox.Text = string.IsNullOrWhiteSpace(initial.LanguageTag) ? "chi" : initial.LanguageTag;
        ExtractCombo.SelectedIndex = initial.ExtractFormat.Equals("ass", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        OffsetBox.Text = initial.OffsetSeconds.ToString("0.###", CultureInfo.InvariantCulture);

        AlignCombo.ItemsSource = new[]
        {
            "左下（1）", "中下（2）", "右下（3）",
            "左中（4）", "正中（5）", "右中（6）",
            "左上（7）", "中上（8）", "右上（9）"
        };
        AlignCombo.SelectedIndex = Math.Clamp(initial.Style.Alignment - 1, 0, 8);

        FontBox.Text = initial.Style.FontName;
        SizeBox.Text = initial.Style.FontSize.ToString(CultureInfo.InvariantCulture);
        ColorBox.Text = initial.Style.PrimaryColor;
        OutlineColorBox.Text = initial.Style.OutlineColor;
        OutlineBox.Text = initial.Style.Outline.ToString(CultureInfo.InvariantCulture);
        ShadowBox.Text = initial.Style.Shadow.ToString(CultureInfo.InvariantCulture);
        MarginBox.Text = initial.Style.MarginV.ToString(CultureInfo.InvariantCulture);
        BoldCheck.IsChecked = initial.Style.Bold;

        if (_translationSettings is not null)
        {
            JobProviderCombo.ItemsSource = _translationSettings.Providers;
            JobTargetLangCombo.ItemsSource = new[] { "zh-Hans", "zh-Hant", "en", "ja", "ko", "fr", "de", "es", "ru" };
            var active = _translationSettings.FindProvider(jobTranslationOverride?.ProviderId ?? _translationSettings.Default.ProviderId)
                         ?? _translationSettings.Providers.FirstOrDefault();
            JobProviderCombo.SelectedItem = active;
            var target = jobTranslationOverride?.TargetLanguage ?? _translationSettings.Default.TargetLanguage;
            JobTargetLangCombo.SelectedItem = JobTargetLangCombo.ItemsSource.Cast<string>().Contains(target) ? target : "zh-Hans";
            JobTranslationEnableCombo.SelectedIndex = (jobTranslationOverride?.Enabled ?? _translationSettings.Default.Enabled) ? 0 : 1;
            JobBilingualCheck.IsChecked = jobTranslationOverride?.Bilingual ?? _translationSettings.Default.Bilingual;
            OverrideTranslationCheck.IsChecked = jobTranslationOverride is not null;
        }
        else
        {
            OverrideTranslationCheck.Visibility = Visibility.Collapsed;
        }
        OverrideTranslation_Changed(null, new RoutedEventArgs());
    }

    private void OverrideTranslation_Changed(object? sender, RoutedEventArgs e)
    {
        var enabled = OverrideTranslationCheck.IsChecked == true;
        JobTranslationEnableCombo.IsEnabled = enabled;
        JobProviderCombo.IsEnabled = enabled;
        JobTargetLangCombo.IsEnabled = enabled;
        JobBilingualCheck.IsEnabled = enabled;
    }

    private TranslationOptions? CollectTranslationOverride()
    {
        if (_translationSettings is null || OverrideTranslationCheck.IsChecked != true) return null;
        var opt = _translationSettings.Default.Clone();
        opt.Enabled = JobTranslationEnableCombo.SelectedIndex == 0;
        opt.ProviderId = (JobProviderCombo.SelectedItem as TranslationProviderConfig)?.Id ?? opt.ProviderId;
        opt.TargetLanguage = JobTargetLangCombo.SelectedItem?.ToString() ?? opt.TargetLanguage;
        opt.Bilingual = JobBilingualCheck.IsChecked == true;
        return opt;
    }

    private SubtitleOptions CollectOptions()
    {
        var mode = ModeEmbeddedBurn.IsChecked == true ? SubtitleMode.EmbeddedBurn
            : ModeExternalBurn.IsChecked == true ? SubtitleMode.ExternalBurn
            : ModeExternalSoft.IsChecked == true ? SubtitleMode.ExternalSoft
            : ModeExtract.IsChecked == true ? SubtitleMode.ExtractEmbedded
            : SubtitleMode.None;

        return new SubtitleOptions
        {
            Mode = mode,
            EmbeddedTrackIndex = TrackCombo.SelectedIndex >= 0 ? TrackCombo.SelectedIndex : 0,
            ExternalPath = ExternalBox.Text.Trim(),
            LanguageTag = string.IsNullOrWhiteSpace(LangBox.Text) ? "chi" : LangBox.Text.Trim(),
            ExtractFormat = ExtractCombo.SelectedIndex == 1 ? "ass" : "srt",
            OffsetSeconds = ParseDouble(OffsetBox.Text, 0),
            Style = new SubtitleStyle
            {
                FontName = string.IsNullOrWhiteSpace(FontBox.Text) ? "Microsoft YaHei" : FontBox.Text.Trim(),
                FontSize = ParseInt(SizeBox.Text, 24, 8, 120),
                PrimaryColor = ColorBox.Text.Trim(),
                OutlineColor = OutlineColorBox.Text.Trim(),
                Outline = ParseInt(OutlineBox.Text, 2, 0, 10),
                Shadow = ParseInt(ShadowBox.Text, 1, 0, 10),
                Alignment = AlignCombo.SelectedIndex + 1,
                MarginV = ParseInt(MarginBox.Text, 20, 0, 200),
                Bold = BoldCheck.IsChecked == true
            }
        };
    }

    private static int ParseInt(string text, int fallback, int min, int max) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, min, max) : fallback;

    private static double ParseDouble(string text, double fallback) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, -600, 600) : fallback;

    private void BrowseSubtitle_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择外挂字幕文件",
            Filter = "字幕文件|*.srt;*.ass;*.ssa;*.vtt|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true) ExternalBox.Text = dlg.FileName;
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_videoPath) || !File.Exists(_videoPath))
        {
            PreviewStatus.Text = "请先从任务列表中选中一个视频，再生成压制预览。";
            return;
        }
        var options = CollectOptions();
        if (options.Mode == SubtitleMode.None)
        {
            PreviewStatus.Text = "当前为「不处理字幕」，请选择一种字幕方案。";
            return;
        }
        if (options.Mode is SubtitleMode.ExternalBurn or SubtitleMode.ExternalSoft &&
            string.IsNullOrWhiteSpace(SubtitleService.ResolveEffectiveExternalPath(options)))
        {
            PreviewStatus.Text = "请先选择外挂字幕文件。";
            return;
        }

        PreviewStatus.Text = "正在生成预览帧...";
        PreviewButton.IsEnabled = false;
        try
        {
            _mediaInfo ??= await new MediaProbeService(_paths.FfprobePath).ProbeAsync(_videoPath, CancellationToken.None);
            var seek = double.TryParse(SeekBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? Math.Max(0, s) : 2;
            var runner = new FfmpegRunner(_paths.FfmpegPath);
            var service = new SubtitleService(runner);
            var png = await service.CapturePreviewAsync(_videoPath, _mediaInfo, options, seek, runner, CancellationToken.None);
            if (png is null || png.Length == 0)
            {
                PreviewStatus.Text = "预览生成失败，请检查字幕文件编码/格式或编码设置。";
                return;
            }
            var image = new BitmapImage();
            using (var ms = new MemoryStream(png))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = ms;
                image.EndInit();
                image.Freeze();
            }
            PreviewImage.Source = image;
            PreviewHint.Visibility = Visibility.Collapsed;
            PreviewStatus.Text = $"已生成 {seek:0.##}s 处压制效果（字体：{options.Style.FontName}，字号：{options.Style.FontSize}）";
        }
        catch (Exception ex)
        {
            PreviewStatus.Text = "预览失败：" + ex.Message;
        }
        finally
        {
            PreviewButton.IsEnabled = true;
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_globalDefault is null) return;
        ApplyPreset(_globalDefault);
        PreviewStatus.Text = "已恢复全局默认字幕方案";
    }

    private void ApplyPreset(SubtitleOptions preset)
    {
        (preset.Mode switch
        {
            SubtitleMode.EmbeddedBurn => ModeEmbeddedBurn,
            SubtitleMode.ExternalBurn => ModeExternalBurn,
            SubtitleMode.ExternalSoft => ModeExternalSoft,
            SubtitleMode.ExtractEmbedded => ModeExtract,
            _ => ModeNone
        }).IsChecked = true;
        TrackCombo.SelectedIndex = Math.Clamp(preset.EmbeddedTrackIndex, 0, TrackCombo.Items.Count - 1);
        ExternalBox.Text = preset.ExternalPath;
        LangBox.Text = preset.LanguageTag;
        ExtractCombo.SelectedIndex = preset.ExtractFormat.Equals("ass", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        OffsetBox.Text = preset.OffsetSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        FontBox.Text = preset.Style.FontName;
        SizeBox.Text = preset.Style.FontSize.ToString(CultureInfo.InvariantCulture);
        ColorBox.Text = preset.Style.PrimaryColor;
        OutlineColorBox.Text = preset.Style.OutlineColor;
        OutlineBox.Text = preset.Style.Outline.ToString(CultureInfo.InvariantCulture);
        ShadowBox.Text = preset.Style.Shadow.ToString(CultureInfo.InvariantCulture);
        MarginBox.Text = preset.Style.MarginV.ToString(CultureInfo.InvariantCulture);
        BoldCheck.IsChecked = preset.Style.Bold;
        AlignCombo.SelectedIndex = Math.Clamp(preset.Style.Alignment - 1, 0, 8);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Result = CollectOptions();
        ResultTranslationOverride = CollectTranslationOverride();
        DialogResult = true;
        Close();
    }
}
