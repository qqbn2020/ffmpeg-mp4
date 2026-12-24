using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio;

public sealed partial class PreviewWindow : Window
{
    private readonly JobItem _job;
    private readonly DispatcherTimer _timer;
    private bool _seeking;
    private bool _muted;
    private bool _showOutput;

    public PreviewWindow(JobItem job, bool preferOutput = true)
    {
        InitializeComponent();
        _job = job;
        TitleText.Text = job.FileName;
        _showOutput = preferOutput && !string.IsNullOrWhiteSpace(job.OutputPath) && File.Exists(job.OutputPath);
        OutputBadge.Visibility = File.Exists(job.OutputPath) ? Visibility.Visible : Visibility.Collapsed;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => UpdatePosition();

        LoadCurrentSource();
    }

    private string CurrentPath => _showOutput && !string.IsNullOrWhiteSpace(_job.OutputPath) && File.Exists(_job.OutputPath)
        ? _job.OutputPath
        : _job.FilePath;

    private void LoadCurrentSource()
    {
        var path = CurrentPath;
        Player.Stop();
        _timer.Stop();
        SourceBadgeText.Text = _showOutput ? "输出结果" : "源视频";
        SourceBadge.Background = (System.Windows.Media.Brush)FindResource(_showOutput ? "SuccessBg" : "AccentBg");
        HintText.Visibility = Visibility.Visible;
        HintText.Text = "正在加载视频...";
        StatusText.Text = string.Empty;
        PlayButton.Content = "播放";
        SeekSlider.Value = 0;
        TimeText.Text = "00:00 / 00:00";
        Player.Source = new Uri(path, UriKind.Absolute);
        Player.Play();
        PlayButton.Content = "暂停";
        _timer.Start();
    }

    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        HintText.Visibility = Visibility.Collapsed;
        StatusText.Text = Player.NaturalVideoWidth > 0
            ? $"{Player.NaturalVideoWidth}×{Player.NaturalVideoHeight}"
            : string.Empty;
        UpdatePosition();
    }

    private void Player_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        HintText.Visibility = Visibility.Visible;
        HintText.Text = "当前解码器无法播放此格式，可点击右上角「用系统播放器打开」";
        StatusText.Text = "格式不受支持";
        _timer.Stop();
        PlayButton.Content = "播放";
    }

    private void UpdatePosition()
    {
        if (_seeking || !Player.NaturalDuration.HasTimeSpan) return;
        var total = Player.NaturalDuration.TimeSpan;
        if (total.TotalSeconds <= 0) return;
        var pos = Player.Position;
        _seeking = true;
        SeekSlider.Value = Math.Clamp(pos.TotalSeconds / total.TotalSeconds * 1000, 0, 1000);
        _seeking = false;
        TimeText.Text = $"{Format(pos)} / {Format(total)}";
    }

    private static string Format(TimeSpan t) =>
        $"{(int)t.TotalHours:D2}:{t.Minutes:D2}:{t.Seconds:D2}";

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (Player.CanPause && Player.Position < Player.NaturalDuration.TimeSpan && PlayButton.Content?.ToString() == "暂停")
        {
            Player.Pause();
            PlayButton.Content = "播放";
        }
        else
        {
            if (!Player.NaturalDuration.HasTimeSpan ||
                Player.Position >= Player.NaturalDuration.TimeSpan - TimeSpan.FromMilliseconds(200))
                Player.Position = TimeSpan.Zero;
            Player.Play();
            PlayButton.Content = "暂停";
            _timer.Start();
        }
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_seeking || !Player.NaturalDuration.HasTimeSpan) return;
        var total = Player.NaturalDuration.TimeSpan;
        _seeking = true;
        Player.Position = TimeSpan.FromSeconds(total.TotalSeconds * e.NewValue / 1000.0);
        _seeking = false;
        TimeText.Text = $"{Format(Player.Position)} / {Format(total)}";
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        _muted = !_muted;
        Player.IsMuted = _muted;
        MuteButton.Content = _muted ? "取消静音" : "静音";
    }

    private void SourceBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_showOutput) { _showOutput = false; LoadCurrentSource(); }
        else if (File.Exists(_job.OutputPath)) { _showOutput = true; LoadCurrentSource(); }
    }

    private void OutputBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (File.Exists(_job.OutputPath)) { _showOutput = true; LoadCurrentSource(); }
    }

    private void OpenExternal_Click(object sender, RoutedEventArgs e)
    {
        var path = CurrentPath;
        if (!File.Exists(path)) return;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _timer.Stop();
        Player.Stop();
        Player.Close();
    }
}
