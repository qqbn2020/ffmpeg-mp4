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
    public QualityPreset Quality { get; set; } = QualityPreset.Balanced;
    public HardwareMode Hardware { get; set; } = HardwareMode.Auto;
    public ResolutionMode Resolution { get; set; } = ResolutionMode.Original;
    public int Concurrency { get; set; } = 2;
    public string OutputDirectory { get; set; } = string.Empty;
    public string FileNameTemplate { get; set; } = "{name}";
    public CollisionMode Collision { get; set; } = CollisionMode.AutoNumber;
    public bool HardwareFallback { get; set; } = true;
    public SubtitleOptions Subtitle { get; set; } = new();
    public TranslationSettings Translation { get; set; } = new();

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

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.Subtitle = Subtitle?.Clone() ?? new SubtitleOptions();
        copy.Translation = Translation?.Clone() ?? new TranslationSettings();
        return copy;
    }
}
