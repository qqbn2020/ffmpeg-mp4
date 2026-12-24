using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;

namespace VideoSubtitleStudio;

/// <summary>
/// 画质对比：同一时间点分别取「原始帧」和「按当前任务设置真实编码后的帧」，左右并排看差异。
/// 参考 HandBrake / Shutter Encoder 的预览对比思路。
/// </summary>
public partial class CompareWindow : Window
{
    private readonly JobItem _job;
    private readonly AppSettings _settings;
    private readonly RuntimePaths _paths;
    private readonly string _tempDir;
    private readonly double _duration;
    private CancellationTokenSource? _cts;

    public CompareWindow(JobItem job, AppSettings settings, RuntimePaths paths)
    {
        InitializeComponent();
        _job = job;
        _settings = settings;
        _paths = paths;
        _tempDir = Path.Combine(Path.GetTempPath(), "vss-cmp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _duration = job.MediaInfo?.DurationSeconds ?? 0;

        TitleText.Text = $"画质对比 · {job.FileName}";
        var summary = settings.OutputFormat switch
        {
            OutputFormat.Mp4H264 => "MP4/H.264",
            OutputFormat.Mp4H265 => "MP4/H.265",
            OutputFormat.MkvH264 => "MKV/H.264",
            OutputFormat.MkvH265 => "MKV/H.265",
            _ => "无损重封装"
        };
        var crfValue = settings.Quality switch
        {
            QualityPreset.High => 20,
            QualityPreset.Compact => 26,
            _ => 23
        };
        var quality = settings.QualityMode == QualityMode.TargetSize ? $"目标 {settings.TargetSizeMb}MB" : $"CRF {crfValue}";
        var resolution = settings.Resolution switch
        {
            ResolutionMode.P1080 => "1080p",
            ResolutionMode.P720 => "720p",
            ResolutionMode.P480 => "480p",
            _ => "原分辨率"
        };
        HintText.Text = $"按该任务当前设置编码一小段再取帧：{summary} · {quality} · {resolution}（不会改动队列里的任务）";
        TargetLabel.Text = $"压制后画面（{summary} · {quality} · {resolution}）";

        TimeSlider.ValueChanged += (_, _) => UpdateTimeText();
        UpdateTimeText();
        Closed += (_, _) =>
        {
            _cts?.Cancel();
            try { Directory.Delete(_tempDir, true); } catch { }
        };
    }

    private double CurrentSeconds => Math.Max(0, Math.Min(_duration * 0.98, _duration * TimeSlider.Value / 100.0));

    private void UpdateTimeText()
    {
        var t = CurrentSeconds;
        TimeText.Text = TimeSpan.FromSeconds(t).ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (_duration <= 0.5)
        {
            StatusText.Text = "视频时长太短，无法取样。";
            return;
        }

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var runner = new FfmpegRunner(_paths.FfmpegPath);
        var at = CurrentSeconds;
        var sourcePng = Path.Combine(_tempDir, "source.png");
        var targetPng = Path.Combine(_tempDir, "target.png");
        var clipExt = _settings.OutputFormat is OutputFormat.MkvH264 or OutputFormat.MkvH265 ? ".mkv" : ".mp4";
        var clipPath = Path.Combine(_tempDir, "sample" + clipExt);

        try
        {
            StatusText.Text = "正在抽取原始帧…";
            SourceImage.Source = null;
            TargetImage.Source = null;

            var grabSource = await runner.RunAsync(new[]
            {
                "-ss", at.ToString("0.###", CultureInfo.InvariantCulture),
                "-i", _job.FilePath,
                "-frames:v", "1", "-an", "-sn", sourcePng
            }, 0, null, ct, _tempDir);
            if (!grabSource.Success)
                throw new InvalidOperationException(MediaProbeService.ClassifyError(grabSource.ErrorText, "抽取原始帧失败"));

            StatusText.Text = "正在按当前设置编码 2 秒样本…";
            var args = ConversionService.BuildArguments(_job, _settings, clipPath, _ => { },
                sampleStartSeconds: at, sampleDurationSeconds: 2);
            var encode = await runner.RunAsync(args, 2, null, ct, _tempDir);
            if (!encode.Success)
                throw new InvalidOperationException(MediaProbeService.ClassifyError(encode.ErrorText, "样本编码失败"));

            var grabTarget = await runner.RunAsync(new[]
            {
                "-ss", "0.6", "-i", clipPath,
                "-frames:v", "1", "-an", "-sn", targetPng
            }, 0, null, ct, _tempDir);
            if (!grabTarget.Success)
                throw new InvalidOperationException(MediaProbeService.ClassifyError(grabTarget.ErrorText, "抽取压制后帧失败"));

            SourceImage.Source = LoadImage(sourcePng);
            TargetImage.Source = LoadImage(targetPng);
            var srcInfo = new FileInfo(sourcePng).Length;
            var tgtInfo = new FileInfo(targetPng).Length;
            var clipBytes = new FileInfo(clipPath).Length;
            var clipInfo = await new MediaProbeService(_paths.FfprobePath).ProbeAsync(clipPath, ct);
            StatusText.Text = $"完成：样本 2.0s 编码后 {clipBytes / 1024.0:F0} KB · {clipInfo.Width}×{clipInfo.Height} · " +
                              $"帧图 {srcInfo / 1024.0:F0} KB / {tgtInfo / 1024.0:F0} KB（原始/压制后）";


        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "已取消。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "对比失败：" + ex.Message;
        }
    }

    private static System.Windows.Media.ImageSource LoadImage(string path)
    {
        var bmp = new System.Windows.Media.Imaging.BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}

