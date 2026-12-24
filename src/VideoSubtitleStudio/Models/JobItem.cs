using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;

namespace VideoSubtitleStudio.Models;

public enum JobStage
{
    Imported,
    Probing,
    Subtitles,
    Translating,
    Encoding,
    Completed,
    Failed,
    Cancelled
}

public sealed class SubtitleTrack
{
    public int Index { get; set; }
    public string Codec { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public bool IsText { get; set; }
    public bool IsForced { get; set; }
    public bool IsDefault { get; set; }
    public string LanguageOrTitle
    {
        get
        {
            var lang = string.IsNullOrWhiteSpace(Language) ? "未知语言" : Language;
            return string.IsNullOrWhiteSpace(Title) ? $"{lang} " : $"{lang}/{Title} ";
        }
    }
}

public sealed class AudioTrack
{
    public int Index { get; set; }
    public string Codec { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int Channels { get; set; }
    public long BitRate { get; set; }
    public bool IsDefault { get; set; }

    public string LanguageOrTitle
    {
        get
        {
            var lang = string.IsNullOrWhiteSpace(Language) ? "未知语言" : Language;
            return string.IsNullOrWhiteSpace(Title) ? $"{lang} " : $"{lang}/{Title} ";
        }
    }

    public string Summary => $"#{Index} {LanguageOrTitle.Trim()} {Codec}" + (Channels > 0 ? $" {Channels}ch" : "");
}

public sealed class MediaInfo
{
    public double DurationSeconds { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public List<AudioTrack> AudioTracks { get; set; } = new();
    public List<SubtitleTrack> SubtitleTracks { get; set; } = new();
}

public sealed class JobItem : INotifyPropertyChanged
{
    private JobStage _stage = JobStage.Imported;
    private double _progress;
    private string _speed = string.Empty;
    private string _eta = string.Empty;
    private string _errorMessage = string.Empty;
    private string _stageNote = string.Empty;
    private string _outputPath = string.Empty;
    private MediaInfo? _mediaInfo;

    public int Id { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string FileName => Path.GetFileName(FilePath);
    public string FileSizeText => FormatSize(_mediaInfo?.FileSizeBytes ?? new FileInfo(FilePath).Length);
    public string ResolutionText => _mediaInfo is { Width: > 0, Height: > 0 }
        ? $"{_mediaInfo.Width}×{_mediaInfo.Height}"
        : "待探测";
    public string DurationText => _mediaInfo is { DurationSeconds: > 0 }
        ? FormatDuration(_mediaInfo.DurationSeconds)
        : "--:--";
    public string SubtitleSummary => _mediaInfo is null
        ? "待探测"
        : _mediaInfo.SubtitleTracks.Count == 0
            ? "无内嵌字幕"
            : string.Join(" · ", _mediaInfo.SubtitleTracks.Select((t, i) =>
                $"#{i + 1} {t.LanguageOrTitle}{(t.IsText ? "文本" : "位图")}"));

    public string AudioSummary => _mediaInfo is null
        ? "待探测"
        : _mediaInfo.AudioTracks.Count == 0
            ? "无音轨"
            : string.Join(" · ", _mediaInfo.AudioTracks.Select(t => t.Summary));

    public MediaInfo? MediaInfo
    {
        get => _mediaInfo;
        set
        {
            _mediaInfo = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ResolutionText));
            OnPropertyChanged(nameof(DurationText));
            OnPropertyChanged(nameof(FileSizeText));
            OnPropertyChanged(nameof(SubtitleSummary));
            OnPropertyChanged(nameof(AudioSummary));
        }
    }

    public JobStage Stage
    {
        get => _stage;
        set
        {
            _stage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StageText));
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsFinished));
            OnPropertyChanged(nameof(IsFailed));
            OnPropertyChanged(nameof(CanStartSingle));
            OnPropertyChanged(nameof(CanHold));
        }
    }

    public double Progress
    {
        get => _progress;
        set { _progress = Math.Clamp(value, 0, 100); OnPropertyChanged(); }
    }

    public string Speed
    {
        get => _speed;
        set { _speed = value; OnPropertyChanged(); }
    }

    public string Eta
    {
        get => _eta;
        set { _eta = value; OnPropertyChanged(); }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set { _errorMessage = value; OnPropertyChanged(); }
    }

    public string StageNote
    {
        get => _stageNote;
        set { _stageNote = value; OnPropertyChanged(); }
    }

    public string OutputPath
    {
        get => _outputPath;
        set { _outputPath = value; OnPropertyChanged(); }
    }

    public StringBuilder Log { get; } = new();

    private bool _isSelected;
    /// <summary>列表/卡片上的勾选状态，供「对选中」批量操作使用</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); }
    }

    private bool _isHeld;
    /// <summary>已挂起：排队中但不参与派发（单任务暂停）</summary>
    public bool IsHeld
    {
        get => _isHeld;
        set
        {
            if (_isHeld == value) return;
            _isHeld = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HoldLabel));
        }
    }

    public string HoldLabel => _isHeld ? "恢复" : "挂起";

    /// <summary>可单独开始：未开始、未挂起、未完成</summary>
    public bool CanStartSingle => Stage == JobStage.Imported && !_isHeld;

    /// <summary>可挂起/恢复（只对还在排队的任务有意义）</summary>
    public bool CanHold => Stage == JobStage.Imported;
    private AppSettings? _settingsOverride;
    public AppSettings? SettingsOverride
    {
        get => _settingsOverride;
        set
        {
            _settingsOverride = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasOwnSettings));
            OnPropertyChanged(nameof(SettingsSummary));
            OnPropertyChanged(nameof(SettingsDetail));
        }
    }

    /// <summary>该任务是否有独立的转换设置（否则跟随全局）</summary>
    public bool HasOwnSettings => _settingsOverride is not null;

    /// <summary>任务卡片上的短摘要（芯片用，过长会撑破卡片，详情见 SettingsDetail）</summary>
    public string SettingsSummary
    {
        get
        {
            var s = _settingsOverride;
            if (s is null) return "转换：全局";
            var format = s.OutputFormat switch
            {
                OutputFormat.Mp4H264 => "MP4",
                OutputFormat.Mp4H265 => "MP4/265",
                OutputFormat.MkvH264 => "MKV",
                OutputFormat.MkvH265 => "MKV/265",
                _ => "重封装"
            };
            var quality = s.QualityMode == QualityMode.TargetSize ? $"{s.TargetSizeMb}MB" : s.Quality switch
            {
                QualityPreset.High => "CRF20",
                QualityPreset.Compact => "CRF26",
                _ => "CRF23"
            };
            var resolution = s.Resolution switch
            {
                ResolutionMode.P1080 => "1080p",
                ResolutionMode.P720 => "720p",
                ResolutionMode.P480 => "480p",
                _ => "原尺寸"
            };
            var extra = s.TrimStartSeconds > 0 || s.TrimEndSeconds > 0 ? " · 裁剪"
                : string.IsNullOrWhiteSpace(s.AudioLanguages) ? "" : " · 选轨";
            return $"转换：{format} · {resolution} · {quality}{extra}";
        }
    }

    /// <summary>任务卡片 ToolTip 用的完整转换参数说明</summary>
    public string SettingsDetail
    {
        get
        {
            var s = _settingsOverride;
            if (s is null) return "转换设置：跟随全局配置";
            var format = s.OutputFormat switch
            {
                OutputFormat.Mp4H264 => "MP4/H.264",
                OutputFormat.Mp4H265 => "MP4/H.265",
                OutputFormat.MkvH264 => "MKV/H.264",
                OutputFormat.MkvH265 => "MKV/H.265",
                _ => "无损重封装"
            };
            var quality = s.QualityMode == QualityMode.TargetSize
                ? $"目标体积 {s.TargetSizeMb}MB"
                : s.Quality switch
                {
                    QualityPreset.High => "CRF20（高）",
                    QualityPreset.Compact => "CRF26（紧凑）",
                    _ => "CRF23（均衡）"
                };
            var resolution = s.Resolution switch
            {
                ResolutionMode.P1080 => "1080p",
                ResolutionMode.P720 => "720p",
                ResolutionMode.P480 => "480p",
                _ => "原分辨率"
            };
            var audio = s.AudioMode == AudioMode.Copy ? "音轨复制" : $"AAC {s.AudioBitrateKbps}k";
            var lang = string.IsNullOrWhiteSpace(s.AudioLanguages) ? "全部音轨" : $"仅 {s.AudioLanguages}";
            var trim = s.TrimStartSeconds > 0 || s.TrimEndSeconds > 0
                ? $"\n裁剪 {s.TrimStartSeconds:0.#}s - {(s.TrimEndSeconds > 0 ? s.TrimEndSeconds.ToString("0.#") + "s" : "结尾")}"
                : "";
            var output = string.IsNullOrWhiteSpace(s.OutputDirectory) ? "与原文件同目录" : s.OutputDirectory;
            return $"该任务独立转换设置\n格式 {format} · {quality}\n分辨率 {resolution}\n音频 {audio} · {lang}{trim}\n输出 {output} · 命名 {s.FileNameTemplate}";
        }
    }
    private SubtitleOptions? _subtitleOverride;
    public SubtitleOptions? SubtitleOverride
    {
        get => _subtitleOverride;
        set
        {
            _subtitleOverride = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSubtitleOverride));
            OnPropertyChanged(nameof(SubtitleLabel));
        }
    }
    public bool HasSubtitleOverride => _subtitleOverride is not null;
    public TranslationOptions? TranslationOverride { get; set; }
    /// <summary>人工校对后的译文覆盖（key 为 0-based 字幕序号）</summary>
    public Dictionary<int, string> ManualTranslations { get; set; } = new();
    private TranslationResult? _translationResult;
    public TranslationResult? TranslationResult
    {
        get => _translationResult;
        set
        {
            _translationResult = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleLabel));
            OnPropertyChanged(nameof(HasTranslation));
        }
    }
    public bool HasTranslation => _translationResult is not null;

    public string SubtitleLabel
    {
        get
        {
            var baseLabel = (_subtitleOverride?.Mode ?? SubtitleMode.None) switch
            {
                SubtitleMode.EmbeddedBurn => "内嵌字幕直压",
                SubtitleMode.ExternalBurn => "外挂字幕硬压",
                SubtitleMode.ExternalSoft => "外挂字幕软封装",
                SubtitleMode.ExtractEmbedded => "仅提取字幕",
                _ => "格式转换"
            };
            if (TranslationResult is not null)
                return baseLabel + " · 已翻译" + (TranslationResult.Warnings.Count > 0 ? $"({TranslationResult.Warnings.Count}警告)" : "");
            var tr = TranslationOverride;
            return tr is { Enabled: true } ? baseLabel + " · 待翻译" : baseLabel;
        }
    }
    public CancellationTokenSource? Cts { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    public bool IsActive => Stage is JobStage.Probing or JobStage.Subtitles or JobStage.Translating or JobStage.Encoding;
    public bool IsFinished => Stage is JobStage.Completed or JobStage.Failed or JobStage.Cancelled;
    public bool IsFailed => Stage == JobStage.Failed;

    public string StageText => Stage switch
    {
        JobStage.Imported => "待处理",
        JobStage.Probing => "探测中",
        JobStage.Subtitles => "字幕处理",
        JobStage.Translating => "字幕翻译",
        JobStage.Encoding => "压制中",
        JobStage.Completed => "已完成",
        JobStage.Failed => "失败",
        JobStage.Cancelled => "已取消",
        _ => "待处理"
    };

    public void AppendLog(string line)
    {
        lock (Log)
        {
            Log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
        }
    }

    public string GetLogText()
    {
        lock (Log) return Log.ToString();
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }

    private static string FormatDuration(double seconds)
    {
        var total = (int)Math.Round(seconds);
        return $"{total / 3600:D2}:{total / 60 % 60:D2}:{total % 60:D2}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
