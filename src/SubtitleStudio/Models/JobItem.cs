using SubtitleStudio.Mvvm;

namespace SubtitleStudio.Models;

public enum JobStatus
{
    Waiting,
    Probing,
    Extracting,
    Translating,
    Encoding,
    Done,
    Failed,
    Skipped,
    Canceled,
}

/// <summary>
/// 队列里的一条视频。所有转码/字幕/翻译参数都在这条记录上独立可改，
/// 初始值来自全局默认，用户改过则打上 IsCustom 标记。
/// </summary>
public sealed class JobItem : ObservableObject
{
    private readonly AppSettings _defaults;

    public JobItem(AppSettings defaults, string path, string rootDir)
    {
        _defaults = defaults;
        FilePath = path;
        FileName = System.IO.Path.GetFileName(path);
        SourceDir = System.IO.Path.GetDirectoryName(path) ?? "";
        RootDir = rootDir;

        long len = 0;
        try { len = new FileInfo(path).Length; } catch { }
        SizeBytes = len;

        ApplyDefaults(defaults);
    }

    // ---------------- 标识 ----------------
    public string FilePath { get; }
    public string FileName { get; }
    public string SourceDir { get; }
    public string RootDir { get; set; }
    public long SizeBytes { get; }

    public string RelDir
    {
        get
        {
            if (string.IsNullOrEmpty(RootDir)) return "";
            string rel = SourceDir.StartsWith(RootDir, StringComparison.OrdinalIgnoreCase)
                ? SourceDir.Substring(RootDir.Length).TrimStart('\\', '/')
                : "";
            return rel;
        }
    }

    // ---------------- 探测信息 ----------------
    private bool _probed;
    public bool Probed { get => _probed; set => Set(ref _probed, value); }

    private double _durationSec;
    public double DurationSec { get => _durationSec; set { if (Set(ref _durationSec, value)) Raise(nameof(DurationText)); } }

    public string DurationText => MediaInfo.FormatDuration(DurationSec);

    private string _resolution = "—";
    public string Resolution { get => _resolution; set => Set(ref _resolution, value); }

    private string _thumbPath = "";
    public string ThumbPath { get => _thumbPath; set => Set(ref _thumbPath, value); }

    private string _sourceCodec = "";
    public string SourceCodec { get => _sourceCodec; set => Set(ref _sourceCodec, value); }

    private List<SubtitleTrack> _subtitleTracks = new();
    public List<SubtitleTrack> SubtitleTracks { get => _subtitleTracks; set => Set(ref _subtitleTracks, value); }

    private List<AudioTrack> _audioTracks = new();
    public List<AudioTrack> AudioTracks { get => _audioTracks; set => Set(ref _audioTracks, value); }

    public string SizeText => MediaInfo.FormatSize(SizeBytes);

    public void RaiseMeta()
    {
        Raise(nameof(SizeText));
        Raise(nameof(MetaLine));
        Raise(nameof(DurationText));
    }

    public string MetaLine
    {
        get
        {
            if (!Probed) return $"{SizeText} · 未探测";
            int s = SubtitleTracks.Count;
            return $"{DurationText} · {Resolution} · {SizeText} · 字幕 {s} 轨";
        }
    }

    /// <summary>自动匹配到的源字幕描述，显示在卡片与抽屉上。</summary>
    private string _subHint = "";
    public string SubHint { get => _subHint; set { if (Set(ref _subHint, value)) { Raise(nameof(HasSubHint)); Raise(nameof(SubHintVisible)); } } }

    public bool HasSubHint => !string.IsNullOrEmpty(SubHint);
    public System.Windows.Visibility SubHintVisible => HasSubHint ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    // ---------------- 单条独立参数（初值=全局默认） ----------------
    private string _targetFormat = "mp4";
    public string TargetFormat { get => _targetFormat; set => Set(ref _targetFormat, value); }

    private string _videoCodec = "libx264";
    public string VideoCodec { get => _videoCodec; set => Set(ref _videoCodec, value); }

    private string _preset = "medium";
    public string Preset { get => _preset; set => Set(ref _preset, value); }

    private int _crf = 20;
    public int Crf { get => _crf; set { if (Set(ref _crf, value)) Raise(nameof(CrfText)); } }
    public string CrfText => Crf.ToString();

    private bool _limitRes = true;
    public bool LimitResolution { get => _limitRes; set => Set(ref _limitRes, value); }

    private string _resolutionPreset = ResolutionPresets.Default;
    public string ResolutionPreset { get => _resolutionPreset; set => Set(ref _resolutionPreset, value); }

    private int _maxWidth = 1920;
    public int MaxWidth { get => _maxWidth; set => Set(ref _maxWidth, value); }

    private int _maxHeight = 1080;
    public int MaxHeight { get => _maxHeight; set => Set(ref _maxHeight, value); }

    private string _targetSize = "";
    public string TargetSize { get => _targetSize; set => Set(ref _targetSize, value); }

    private string _audioMode = "aac";
    public string AudioMode { get => _audioMode; set => Set(ref _audioMode, value); }

    private int _audioBitrate = 192;
    public int AudioBitrateK { get => _audioBitrate; set => Set(ref _audioBitrate, value); }

    private bool _twoPass = true;
    public bool TwoPassEnabled { get => _twoPass; set => Set(ref _twoPass, value); }

    private bool _faststart = true;
    public bool FaststartEnabled { get => _faststart; set => Set(ref _faststart, value); }

    private bool _keepMetadata = true;
    public bool KeepMetadata { get => _keepMetadata; set => Set(ref _keepMetadata, value); }

    private bool _keepChapters;
    public bool KeepChapters { get => _keepChapters; set => Set(ref _keepChapters, value); }

    private int _threads;
    public int Threads { get => _threads; set => Set(ref _threads, value); }

    private bool _burn = true;
    public bool BurnSubtitle { get => _burn; set => Set(ref _burn, value); }

    private bool _translate = true;
    public bool TranslateSubtitle { get => _translate; set => Set(ref _translate, value); }

    private string _targetLanguage = LanguageCatalog.Default;
    public string TargetLanguage { get => _targetLanguage; set => Set(ref _targetLanguage, value); }

    private bool _bilingual;
    public bool Bilingual { get => _bilingual; set => Set(ref _bilingual, value); }

    private string _bilingualTop = "primary";
    public string BilingualTop { get => _bilingualTop; set => Set(ref _bilingualTop, value); }

    private string _externalSubtitlePath = "";
    public string ExternalSubtitlePath { get => _externalSubtitlePath; set => Set(ref _externalSubtitlePath, value); }

    public bool HasExternalSubtitle => !string.IsNullOrWhiteSpace(_externalSubtitlePath);

    private string _subFont = "KaiTi";
    public string SubFont { get => _subFont; set => Set(ref _subFont, value); }

    private int _subFontSize = 20;
    public int SubFontSize { get => _subFontSize; set => Set(ref _subFontSize, value); }

    private string _subPrimaryColor = "#FFFFFF";
    public string SubPrimaryColor { get => _subPrimaryColor; set => Set(ref _subPrimaryColor, value); }

    private string _subSecondaryColor = "#FFE066";
    public string SubSecondaryColor { get => _subSecondaryColor; set => Set(ref _subSecondaryColor, value); }

    private string _subOutlineColor = "#000000";
    public string SubOutlineColor { get => _subOutlineColor; set => Set(ref _subOutlineColor, value); }

    private int _subOutlineWidth = 2;
    public int SubOutlineWidth { get => _subOutlineWidth; set => Set(ref _subOutlineWidth, value); }

    private int _subMarginV = 28;
    public int SubMarginV { get => _subMarginV; set => Set(ref _subMarginV, value); }

    private int _wrapWidth = 50;
    public int WrapWidth { get => _wrapWidth; set => Set(ref _wrapWidth, value); }

    private double _subOffset;
    public double SubOffsetSec { get => _subOffset; set => Set(ref _subOffset, value); }

    // 翻译批量/上下文：null = 跟随全局默认，填了就是这条视频单独生效
    private int? _batchSize;
    public int? BatchSize { get => _batchSize; set => Set(ref _batchSize, ClampBatch(value)); }

    private int? _contextLines;
    public int? ContextLines { get => _contextLines; set => Set(ref _contextLines, ClampCtx(value)); }

    public int EffBatch(AppSettings s) => _batchSize is > 0 ? _batchSize.Value : (s.BatchSize > 0 ? s.BatchSize : 2000);
    public int EffContext(AppSettings s) => _contextLines is >= 0 ? _contextLines.Value : Math.Max(0, s.ContextLines);

    /// <summary>最终字幕语言（规范代码，空则回退简体中文）。</summary>
    public string EffTargetLanguage => LanguageCatalog.Normalize(_targetLanguage) is { Length: > 0 } c ? c : LanguageCatalog.Default;

    /// <summary>生效的输出分辨率：关掉限制或选「原画」时返回 (0,0)。</summary>
    public (int W, int H) EffResolution()
    {
        if (!_limitRes) return (0, 0);
        var preset = ResolutionPresets.Normalize(_resolutionPreset);
        if (preset == "source") return (0, 0);
        var size = ResolutionPresets.Size(preset);
        if (size.W > 0) return size;
        return _maxWidth > 0 && _maxHeight > 0 ? (_maxWidth, _maxHeight) : (0, 0);
    }

    private static int? ClampBatch(int? v) => v is null or <= 0 ? v : (v > 2000 ? 2000 : v);
    private static int? ClampCtx(int? v) => v is null || v < 0 ? v : (v > 20 ? 20 : v);

    private int _videoTrackIndex = -1;
    public int VideoTrackIndex { get => _videoTrackIndex; set => Set(ref _videoTrackIndex, value); }

    private int _audioTrackIndex = -1;
    public int AudioTrackIndex { get => _audioTrackIndex; set => Set(ref _audioTrackIndex, value); }

    private int _subTrackIndex = -1;
    public int SubTrackIndex { get => _subTrackIndex; set => Set(ref _subTrackIndex, value); }

    private string _clipStart = "";
    public string ClipStart { get => _clipStart; set => Set(ref _clipStart, value); }

    private string _clipDuration = "";
    public string ClipDuration { get => _clipDuration; set => Set(ref _clipDuration, value); }

    private string _extraArgs = "";
    public string ExtraArgs { get => _extraArgs; set => Set(ref _extraArgs, value); }

    private string _outputOverride = "";
    public string OutputOverride { get => _outputOverride; set => Set(ref _outputOverride, value); }

    /// <summary>用户在这条任务上动过参数（抽屉标题显示「已自定义」）。</summary>
    private bool _isCustom;
    public bool IsCustom { get => _isCustom; set { if (Set(ref _isCustom, value)) { Raise(nameof(CustomVisible)); Raise(nameof(InheritVisible)); } } }

    public System.Windows.Visibility CustomVisible => IsCustom ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility InheritVisible => IsCustom ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    public void ApplyDefaults(AppSettings s)
    {
        _targetFormat = s.TargetFormat;
        _videoCodec = s.VideoCodec;
        _preset = s.EncodePreset;
        _crf = s.Crf;
        _limitRes = s.LimitResolution;
        _resolutionPreset = s.ResolutionPreset;
        _maxWidth = s.MaxWidth;
        _maxHeight = s.MaxHeight;
        _targetSize = s.TargetSizeMB?.ToString() ?? "";
        _audioMode = s.AudioMode;
        _audioBitrate = s.AudioBitrateK;
        _twoPass = s.TwoPass;
        _faststart = s.Faststart;
        _keepMetadata = s.KeepMetadata;
        _keepChapters = s.KeepChapters;
        _threads = s.Threads;
        _burn = s.BurnSubtitle;
        _translate = s.TranslateSubtitle;
        _targetLanguage = s.TargetLanguage;
        _bilingual = s.Bilingual;
        _bilingualTop = s.BilingualTop;
        _externalSubtitlePath = s.ExternalSubtitlePath;
        _subFont = s.SubFont;
        _subFontSize = s.SubFontSize;
        _subPrimaryColor = s.SubPrimaryColor;
        _subSecondaryColor = s.SubSecondaryColor;
        _subOutlineColor = s.SubOutlineColor;
        _subOutlineWidth = s.SubOutlineWidth;
        _subMarginV = s.SubMarginV;
        _wrapWidth = s.WrapWidth;
        _subOffset = s.SubOffsetSec;
        _batchSize = null;
        _contextLines = null;
        _videoTrackIndex = -1;
        _audioTrackIndex = -1;
        _subTrackIndex = -1;
        _clipStart = "";
        _clipDuration = "";
        _extraArgs = "";
        _outputOverride = "";
        _isCustom = false;
        RaiseAll();
    }

    private void RaiseAll()
    {
        foreach (var n in new[]
        {
            nameof(TargetFormat), nameof(VideoCodec), nameof(Preset), nameof(Crf), nameof(CrfText),
            nameof(LimitResolution), nameof(ResolutionPreset), nameof(MaxWidth), nameof(MaxHeight), nameof(TargetSize),
            nameof(AudioMode), nameof(AudioBitrateK), nameof(BurnSubtitle), nameof(TranslateSubtitle),
            nameof(TargetLanguage), nameof(Bilingual), nameof(BilingualTop), nameof(ExternalSubtitlePath), nameof(HasExternalSubtitle),
            nameof(TwoPassEnabled), nameof(FaststartEnabled), nameof(KeepMetadata), nameof(KeepChapters),
            nameof(SubFont), nameof(SubFontSize), nameof(SubPrimaryColor), nameof(SubSecondaryColor),
            nameof(SubOutlineColor), nameof(SubOutlineWidth), nameof(SubMarginV),
            nameof(WrapWidth), nameof(SubOffsetSec),
            nameof(BatchSize), nameof(ContextLines),
            nameof(VideoTrackIndex), nameof(AudioTrackIndex), nameof(SubTrackIndex),
            nameof(ClipStart), nameof(ClipDuration), nameof(ExtraArgs), nameof(OutputOverride), nameof(IsCustom),
        }) Raise(n);
    }

    // ---------------- 运行状态 ----------------
    private JobStatus _status = JobStatus.Waiting;
    public JobStatus Status { get => _status; set { if (Set(ref _status, value)) { Raise(nameof(StatusText)); Raise(nameof(StatusBrushKey)); Raise(nameof(IsBusy)); Raise(nameof(IsFinished)); Raise(nameof(CanStart)); } } }

    public string StatusText => Status switch
    {
        JobStatus.Waiting => "待处理",
        JobStatus.Probing => "探测中",
        JobStatus.Extracting => "提取字幕",
        JobStatus.Translating => "翻译中",
        JobStatus.Encoding => "压制中",
        JobStatus.Done => "已完成",
        JobStatus.Failed => "失败",
        JobStatus.Skipped => "已跳过",
        JobStatus.Canceled => "已取消",
        _ => "",
    };

    public string StatusBrushKey => Status switch
    {
        JobStatus.Done => "OkBrush",
        JobStatus.Failed => "ErrBrush",
        JobStatus.Skipped => "Text3Brush",
        JobStatus.Waiting => "Text3Brush",
        JobStatus.Canceled => "WarnBrush",
        _ => "AccentBrush",
    };

    public bool IsBusy => Status is JobStatus.Probing or JobStatus.Extracting or JobStatus.Translating or JobStatus.Encoding;
    public bool IsFinished => Status is JobStatus.Done or JobStatus.Failed or JobStatus.Skipped or JobStatus.Canceled;
    public bool CanStart => Status is JobStatus.Waiting or JobStatus.Done or JobStatus.Failed or JobStatus.Skipped or JobStatus.Canceled;

    private double _progress;
    public double Progress { get => _progress; set => Set(ref _progress, value); }

    private double _subProgress;
    /// <summary>翻译阶段的行级进度，卡片上用细条显示。</summary>
    public double SubProgress { get => _subProgress; set => Set(ref _subProgress, value); }

    private bool _showSubProgress;
    public bool ShowSubProgress { get => _showSubProgress; set => Set(ref _showSubProgress, value); }

    private string _speed = "";
    public string SpeedText { get => _speed; set => Set(ref _speed, value); }

    private string _eta = "";
    public string EtaText { get => _eta; set => Set(ref _eta, value); }

    private string _message = "";
    public string Message { get => _message; set => Set(ref _message, value); }

    private string _outputPath = "";
    public string OutputPath { get => _outputPath; set => Set(ref _outputPath, value); }

    public TimeSpan Elapsed { get; set; }

    // 运行期取消
    public CancellationTokenSource? Cts { get; set; }

    public string MarkCustom()
    {
        IsCustom = true;
        return "";
    }
}
