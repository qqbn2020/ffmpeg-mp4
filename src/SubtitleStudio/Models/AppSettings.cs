using System.Text.Json.Serialization;
using SubtitleStudio.Mvvm;

namespace SubtitleStudio.Models;

/// <summary>
/// 全局默认参数，同时是可绑定的设置模型：
/// 顶部工具栏与设置窗口都绑到这里，任务入队时把值拷到 JobItem 上供单条覆盖。
/// </summary>
public sealed class AppSettings : ObservableObject
{
    // ---------------- 外部工具 ----------------
    private string _ffmpegPath = "";
    public string FfmpegPath { get => _ffmpegPath; set => Set(ref _ffmpegPath, value); }

    private string _ffprobePath = "";
    public string FfprobePath { get => _ffprobePath; set => Set(ref _ffprobePath, value); }

    private string _openccPath = "";
    public string OpenccPath { get => _openccPath; set => Set(ref _openccPath, value); }

    private string _openccConfig = "";
    public string OpenccConfig { get => _openccConfig; set => Set(ref _openccConfig, value); }

    // ---------------- 输入 / 输出 ----------------
    private string _outputDir = "";
    public string OutputDir { get => _outputDir; set => Set(ref _outputDir, value); }

    private bool _includeSubDirs = true;
    public bool IncludeSubDirs { get => _includeSubDirs; set => Set(ref _includeSubDirs, value); }

    private bool _skipExisting = true;
    public bool SkipExisting { get => _skipExisting; set => Set(ref _skipExisting, value); }

    private bool _deleteTempSubtitles = true;
    public bool DeleteTempSubtitles { get => _deleteTempSubtitles; set => Set(ref _deleteTempSubtitles, value); }

    private string _targetFormat = "mp4";
    public string TargetFormat { get => _targetFormat; set => Set(ref _targetFormat, value); }

    // ---------------- 视频编码 ----------------
    private string _videoCodec = "libx264";
    public string VideoCodec { get => _videoCodec; set => Set(ref _videoCodec, value); }

    private string _encodePreset = "medium";
    public string EncodePreset { get => _encodePreset; set => Set(ref _encodePreset, value); }

    private int _crf = 20;
    public int Crf { get => _crf; set { if (Set(ref _crf, value)) Raise(nameof(CrfText)); } }
    public string CrfText => Crf.ToString();

    private bool _limitResolution = true;
    public bool LimitResolution { get => _limitResolution; set => Set(ref _limitResolution, value); }

    /// <summary>输出分辨率预设：source 原画 / 2160 / 1440 / 1080（默认）/ 720 / 480。</summary>
    private string _resolutionPreset = ResolutionPresets.Default;
    public string ResolutionPreset { get => _resolutionPreset; set => Set(ref _resolutionPreset, value); }

    private int _maxWidth = 1920;
    public int MaxWidth { get => _maxWidth; set => Set(ref _maxWidth, value); }

    private int _maxHeight = 1080;
    public int MaxHeight { get => _maxHeight; set => Set(ref _maxHeight, value); }

    private string _targetSizeMB = "";
    public string TargetSizeMB { get => _targetSizeMB; set => Set(ref _targetSizeMB, value); }

    private bool _twoPass = true;
    public bool TwoPass { get => _twoPass; set => Set(ref _twoPass, value); }

    private int _threads = 0;
    public int Threads { get => _threads; set => Set(ref _threads, value); }

    // ---------------- 音频 ----------------
    private string _audioMode = "aac";
    public string AudioMode { get => _audioMode; set => Set(ref _audioMode, value); }

    private int _audioBitrateK = 192;
    public int AudioBitrateK { get => _audioBitrateK; set => Set(ref _audioBitrateK, value); }

    // ---------------- 容器 ----------------
    private bool _faststart = true;
    public bool Faststart { get => _faststart; set => Set(ref _faststart, value); }

    private bool _keepMetadata = true;
    public bool KeepMetadata { get => _keepMetadata; set => Set(ref _keepMetadata, value); }

    private bool _keepChapters = false;
    public bool KeepChapters { get => _keepChapters; set => Set(ref _keepChapters, value); }

    // ---------------- 字幕 ----------------
    private bool _burnSubtitle = true;
    public bool BurnSubtitle { get => _burnSubtitle; set => Set(ref _burnSubtitle, value); }

    private bool _translateSubtitle = true;
    public bool TranslateSubtitle { get => _translateSubtitle; set => Set(ref _translateSubtitle, value); }

    /// <summary>最终字幕语言：zh-Hans / zh-Hant / en / ja …（见 LanguageCatalog）。源字幕已是该语言时自动跳过翻译。</summary>
    private string _targetLanguage = LanguageCatalog.Default;
    public string TargetLanguage { get => _targetLanguage; set => Set(ref _targetLanguage, value); }

    /// <summary>双语字幕：同时输出目标语言与原文（或第二语言），上下顺序由 BilingualTop 决定。</summary>
    private bool _bilingual;
    public bool Bilingual { get => _bilingual; set => Set(ref _bilingual, value); }

    /// <summary>primary = 目标语言在上；secondary = 原文在上。</summary>
    private string _bilingualTop = "primary";
    public string BilingualTop { get => _bilingualTop; set => Set(ref _bilingualTop, value); }

    /// <summary>可选：手动指定本地字幕文件（srt / ass / ssa / vtt）。留空则用视频内封字幕。</summary>
    private string _externalSubtitlePath = "";
    public string ExternalSubtitlePath { get => _externalSubtitlePath; set => Set(ref _externalSubtitlePath, value); }

    private string _subFont = "KaiTi";
    public string SubFont { get => _subFont; set => Set(ref _subFont, value); }

    private int _subFontSize = 20;
    public int SubFontSize { get => _subFontSize; set => Set(ref _subFontSize, value); }

    /// <summary>译文/主字幕颜色（#RRGGBB）。</summary>
    private string _subPrimaryColor = "#FFFFFF";
    public string SubPrimaryColor { get => _subPrimaryColor; set => Set(ref _subPrimaryColor, value); }

    /// <summary>双语字幕里原文那一行的颜色。</summary>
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

    private double _subOffsetSec = 0;
    public double SubOffsetSec { get => _subOffsetSec; set => Set(ref _subOffsetSec, value); }

    /// <summary>繁体转简体方式：builtin 内置词典（默认，零依赖）/ opencc 外部 OpenCC / ai 大模型</summary>
    private string _zhMode = "builtin";
    public string ZhMode { get => _zhMode; set => Set(ref _zhMode, value); }

    // ---------------- AI 翻译 ----------------
    /// <summary>ollama / openai / off</summary>
    private string _translateEngine = "ollama";
    public string TranslateEngine { get => _translateEngine; set => Set(ref _translateEngine, value); }

    private string _aiEndpoint = "http://localhost:11434/api/generate";
    public string AiEndpoint { get => _aiEndpoint; set => Set(ref _aiEndpoint, value); }

    private string _aiModel = "hy-mt3:7b-q4_K_M";
    public string AiModel { get => _aiModel; set => Set(ref _aiModel, value); }

    private string _aiApiKey = "";
    public string AiApiKey { get => _aiApiKey; set => Set(ref _aiApiKey, value); }

    private int _contextLines = 3;
    public int ContextLines { get => _contextLines; set => Set(ref _contextLines, value); }

    private int _batchSize = 2000;
    public int BatchSize { get => _batchSize; set => Set(ref _batchSize, value); }

    /// <summary>在线 API 单次请求的原文 + 编号字符预算；Ollama 始终逐行，不使用此值。</summary>
    private int _maxBatchChars = 60000;
    public int MaxBatchChars { get => _maxBatchChars; set => Set(ref _maxBatchChars, value); }

    private double _temperature = 0.7;
    public double Temperature { get => _temperature; set => Set(ref _temperature, value); }

    private int _timeoutSec = 120;
    public int TimeoutSec { get => _timeoutSec; set => Set(ref _timeoutSec, value); }

    private bool _fallbackOriginal = true;
    public bool FallbackOriginal { get => _fallbackOriginal; set => Set(ref _fallbackOriginal, value); }

    private string _backupEndpoint = "";
    public string BackupEndpoint { get => _backupEndpoint; set => Set(ref _backupEndpoint, value); }

    private string _backupModel = "";
    public string BackupModel { get => _backupModel; set => Set(ref _backupModel, value); }

    // ---------------- 运行 ----------------
    private int _maxParallel = 1;
    public int MaxParallel { get => _maxParallel; set => Set(ref _maxParallel, value); }

    /// <summary>none / toast / openFolder / exit / shutdown</summary>
    private string _afterDone = "toast";
    public string AfterDone { get => _afterDone; set => Set(ref _afterDone, value); }

    // ---------------- 界面 ----------------
    private bool _darkTheme;
    public bool DarkTheme { get => _darkTheme; set => Set(ref _darkTheme, value); }

    private bool _showLogPanel = true;
    public bool ShowLogPanel { get => _showLogPanel; set => Set(ref _showLogPanel, value); }

    public List<string> RecentFolders { get; set; } = new();

    // ---------------- 持久化 ----------------
    [JsonIgnore]
    public string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SubtitleStudio");

    public static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SubtitleStudio", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(StorePath))
            {
                var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(StorePath), JsonOpt);
                if (s != null) return s;
            }
        }
        catch { /* 损坏则回退默认值 */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(StorePath, System.Text.Json.JsonSerializer.Serialize(this, JsonOpt));
        }
        catch { /* 写设置失败不影响运行 */ }
    }

    private static readonly System.Text.Json.JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };
}
