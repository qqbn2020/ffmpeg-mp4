using System.Text.Json;

namespace VideoSubtitleStudio.Models;

public enum OutputFormat
{
    Mp4H264,
    Mp4H265,
    MkvH264,
    MkvH265,
    Remux
}

public enum QualityPreset
{
    High,
    Balanced,
    Compact
}

/// <summary>画质模式：固定 CRF，或按目标体积算码率（软件编码两遍）</summary>
public enum QualityMode
{
    Crf,
    TargetSize
}

public enum EncoderPreset
{
    VeryFast,
    Fast,
    Medium,
    Slow
}

public enum AudioMode
{
    /// <summary>原样复制音轨（不重编码，容器不支持时自动转 AAC）</summary>
    Copy,
    Aac
}

public enum HardwareMode
{
    Auto,
    Nvenc,
    Amf,
    Software
}

public enum ResolutionMode
{
    Original,
    P1080,
    P720,
    P480
}

public enum CollisionMode
{
    AutoNumber,
    Overwrite,
    Skip
}

public sealed class AppSettings
{
    public OutputFormat OutputFormat { get; set; } = OutputFormat.Mp4H264;
    public QualityMode QualityMode { get; set; } = QualityMode.Crf;
    public QualityPreset Quality { get; set; } = QualityPreset.Balanced;
    /// <summary>目标体积（MB），仅 QualityMode = TargetSize 时生效</summary>
    public int TargetSizeMb { get; set; } = 300;
    public EncoderPreset Preset { get; set; } = EncoderPreset.Medium;
    public HardwareMode Hardware { get; set; } = HardwareMode.Auto;
    public ResolutionMode Resolution { get; set; } = ResolutionMode.Original;
    public int Concurrency { get; set; } = 2;
    public string OutputDirectory { get; set; } = string.Empty;
    public string FileNameTemplate { get; set; } = "{name}";
    public CollisionMode Collision { get; set; } = CollisionMode.AutoNumber;
    public bool HardwareFallback { get; set; } = true;

    // 音轨
    public AudioMode AudioMode { get; set; } = AudioMode.Aac;
    public int AudioBitrateKbps { get; set; } = 192;
    /// <summary>只保留这些语言的音轨（逗号分隔，如 chi,eng）；留空表示全部保留</summary>
    public string AudioLanguages { get; set; } = string.Empty;

    // 元数据与裁剪
    public bool KeepMetadata { get; set; } = true;
    /// <summary>裁剪起点（秒），0 表示从头</summary>
    public double TrimStartSeconds { get; set; }
    /// <summary>裁剪终点（秒），0 表示到结尾</summary>
    public double TrimEndSeconds { get; set; }

    public SubtitleOptions Subtitle { get; set; } = new();
    public TranslationSettings Translation { get; set; } = new();

    /// <summary>翻译缓存保留天数（0 表示不按时间清理）</summary>
    public int CacheRetentionDays { get; set; } = 90;

    /// <summary>翻译缓存最大条数（0 表示不限）</summary>
    public int CacheMaxEntries { get; set; } = 200000;

    // 完成后动作
    public bool OpenOutputFolderOnFinish { get; set; }
    public bool NotifyOnFinish { get; set; } = true;
    public bool WebhookEnabled { get; set; }
    public string WebhookUrl { get; set; } = string.Empty;
    /// <summary>单任务成功后直接在资源管理器中定位输出文件</summary>
    public bool RevealEachOutput { get; set; }

    /// <summary>自定义 FFmpeg 目录（留空使用内置引擎）；目录内需有 ffmpeg.exe 与 ffprobe.exe</summary>
    public string FfmpegDirectory { get; set; } = string.Empty;

    /// <summary>界面主题：Light / Dark</summary>
    public string Theme { get; set; } = "Light";

    /// <summary>关闭主窗口时最小化到系统托盘（而不是退出）</summary>
    public bool MinimizeToTray { get; set; }

    /// <summary>任务列表默认用表格（列表）视图，false 则用卡片视图</summary>
    public bool UseListView { get; set; } = true;

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VideoSubtitleStudio");

    private static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded is not null)
                {
                    loaded.Concurrency = Math.Clamp(loaded.Concurrency, 1, 4);
                    loaded.AudioBitrateKbps = Math.Clamp(loaded.AudioBitrateKbps, 64, 512);
                    loaded.TargetSizeMb = Math.Clamp(loaded.TargetSizeMb, 5, 100000);
                    loaded.CacheRetentionDays = Math.Clamp(loaded.CacheRetentionDays, 0, 3650);
                    loaded.CacheMaxEntries = Math.Clamp(loaded.CacheMaxEntries, 0, 5000000);
                    loaded.Subtitle ??= new SubtitleOptions();
                    loaded.Subtitle.Style ??= new SubtitleStyle();
                    loaded.Translation ??= new TranslationSettings();
                    loaded.Translation.Default ??= new TranslationOptions();
                    loaded.Translation.Providers ??= new TranslationSettings().Providers;
                    loaded.Translation.UnprotectKeys();
                    return loaded;
                }
            }
        }
        catch
        {
            // 配置损坏时使用默认值
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var copy = Clone();
            copy.Translation.ProtectKeys();
            var json = JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // 忽略配置写入失败，不影响任务执行
        }
    }

    /// <summary>把另一份设置的取值整体同步到当前实例（保持对象引用不变，调度器持有的引用才会生效）</summary>
    public void CopyFrom(AppSettings o)
    {
        OutputFormat = o.OutputFormat;
        QualityMode = o.QualityMode;
        Quality = o.Quality;
        TargetSizeMb = o.TargetSizeMb;
        Preset = o.Preset;
        Hardware = o.Hardware;
        Resolution = o.Resolution;
        Concurrency = o.Concurrency;
        OutputDirectory = o.OutputDirectory;
        FileNameTemplate = o.FileNameTemplate;
        Collision = o.Collision;
        HardwareFallback = o.HardwareFallback;
        AudioMode = o.AudioMode;
        AudioBitrateKbps = o.AudioBitrateKbps;
        AudioLanguages = o.AudioLanguages;
        KeepMetadata = o.KeepMetadata;
        TrimStartSeconds = o.TrimStartSeconds;
        TrimEndSeconds = o.TrimEndSeconds;
        Subtitle = o.Subtitle;
        Translation = o.Translation;
        CacheRetentionDays = o.CacheRetentionDays;
        CacheMaxEntries = o.CacheMaxEntries;
        OpenOutputFolderOnFinish = o.OpenOutputFolderOnFinish;
        NotifyOnFinish = o.NotifyOnFinish;
        WebhookEnabled = o.WebhookEnabled;
        WebhookUrl = o.WebhookUrl;
        RevealEachOutput = o.RevealEachOutput;
        FfmpegDirectory = o.FfmpegDirectory;
        Theme = o.Theme;
        MinimizeToTray = o.MinimizeToTray;
        UseListView = o.UseListView;
    }

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.Subtitle = Subtitle?.Clone() ?? new SubtitleOptions();
        copy.Translation = Translation?.Clone() ?? new TranslationSettings();
        return copy;
    }
}
