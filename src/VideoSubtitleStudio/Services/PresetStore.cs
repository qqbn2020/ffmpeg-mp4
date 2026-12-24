using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

/// <summary>命名的转换预设：一键套用常见场景（B站 1080p / 手机 720p / 归档重封装…）。</summary>
public sealed class ConversionPreset
{
    public string Name { get; set; } = string.Empty;
    public AppSettings Settings { get; set; } = new();
    public bool BuiltIn { get; set; }
}

public static class PresetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static string FilePath => Path.Combine(AppSettings.SettingsDirectory, "presets.json");

    public static List<ConversionPreset> Load()
    {
        var list = new List<ConversionPreset>();
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<List<ConversionPreset>>(json, JsonOptions);
                if (loaded is not null) list.AddRange(loaded);
            }
        }
        catch
        {
            // 预设文件损坏时回落到内置预设
        }

        // 内置预设永远排在最前，用户预设同名时以用户为准
        var builtIn = BuiltInPresets();
        var names = new HashSet<string>(list.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        list.InsertRange(0, builtIn.Where(p => !names.Contains(p.Name)));
        return list;
    }

    public static void Save(IEnumerable<ConversionPreset> presets)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.SettingsDirectory);
            var userOnly = presets.Where(p => !p.BuiltIn).ToList();
            File.WriteAllText(FilePath, JsonSerializer.Serialize(userOnly, JsonOptions));
        }
        catch
        {
            // 写预设失败不影响主流程
        }
    }

    public static void AddOrReplace(string name, AppSettings settings, out List<ConversionPreset> all)
    {
        all = Load();
        var trimmed = name.Trim();
        var existing = all.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Settings = settings.Clone();
            existing.BuiltIn = false;
        }
        else
        {
            all.Add(new ConversionPreset { Name = trimmed, Settings = settings.Clone() });
        }
        Save(all);
        all = Load();
    }

    public static void Remove(string name, out List<ConversionPreset> all)
    {
        all = Load().Where(p => !string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        Save(all);
        all = Load();
    }

    private static IEnumerable<ConversionPreset> BuiltInPresets()
    {
        yield return Make("B站 1080p · 8Mbps 目标", s =>
        {
            s.OutputFormat = OutputFormat.Mp4H264;
            s.Resolution = ResolutionMode.P1080;
            s.QualityMode = QualityMode.TargetSize;
            s.TargetSizeMb = 200;
            s.Preset = EncoderPreset.Medium;
            s.AudioMode = AudioMode.Aac;
            s.AudioBitrateKbps = 192;
        });
        yield return Make("手机 720p · 小体积", s =>
        {
            s.OutputFormat = OutputFormat.Mp4H264;
            s.Resolution = ResolutionMode.P720;
            s.QualityMode = QualityMode.Crf;
            s.Quality = QualityPreset.Compact;
            s.Preset = EncoderPreset.Fast;
            s.AudioMode = AudioMode.Aac;
            s.AudioBitrateKbps = 128;
        });
        yield return Make("高画质收藏 · CRF20", s =>
        {
            s.OutputFormat = OutputFormat.Mp4H264;
            s.Resolution = ResolutionMode.Original;
            s.QualityMode = QualityMode.Crf;
            s.Quality = QualityPreset.High;
            s.Preset = EncoderPreset.Slow;
            s.AudioMode = AudioMode.Copy;
        });
        yield return Make("归档 · 无损重封装", s =>
        {
            s.OutputFormat = OutputFormat.Remux;
            s.QualityMode = QualityMode.Crf;
            s.AudioMode = AudioMode.Copy;
            s.KeepMetadata = true;
        });
    }

    private static ConversionPreset Make(string name, Action<AppSettings> configure)
    {
        var settings = new AppSettings();
        configure(settings);
        return new ConversionPreset { Name = name, Settings = settings, BuiltIn = true };
    }
}
