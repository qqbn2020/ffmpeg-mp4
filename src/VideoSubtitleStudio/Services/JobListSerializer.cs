using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

public sealed class JobManifestEntry
{
    public string FilePath { get; set; } = string.Empty;
    public AppSettings? SettingsOverride { get; set; }
    public SubtitleOptions? SubtitleOverride { get; set; }
    public TranslationOptions? TranslationOverride { get; set; }
    public Dictionary<int, string>? ManualTranslations { get; set; }
}

public sealed class JobManifest
{
    public int Version { get; set; } = 1;
    public DateTime ExportedAt { get; set; } = DateTime.Now;
    public List<JobManifestEntry> Items { get; set; } = new();
}

public static class JobListSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void ExportManifest(IEnumerable<JobItem> jobs, string path)
    {
        var manifest = new JobManifest
        {
            Items = jobs.Select(j => new JobManifestEntry
            {
                FilePath = j.FilePath,
                SettingsOverride = j.SettingsOverride,
                SubtitleOverride = j.SubtitleOverride,
                TranslationOverride = j.TranslationOverride,
                ManualTranslations = j.ManualTranslations.Count > 0 ? j.ManualTranslations : null
            }).ToList()
        };
        File.WriteAllText(path, JsonSerializer.Serialize(manifest, JsonOptions), new UTF8Encoding(false));
    }

    public static List<JobManifestEntry> ImportManifest(string path)
    {
        var json = File.ReadAllText(path);
        var manifest = JsonSerializer.Deserialize<JobManifest>(json, JsonOptions);
        if (manifest is null) throw new InvalidDataException("任务清单内容为空或格式不正确");
        return manifest.Items.Where(i => !string.IsNullOrWhiteSpace(i.FilePath) && File.Exists(i.FilePath)).ToList();
    }

    public static void ExportReport(IEnumerable<JobItem> jobs, string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("文件名,状态,阶段,输入路径,输出路径,分辨率,时长(秒),输入大小(字节),字幕方案,错误原因,创建时间,完成时间,耗时(秒)");
        foreach (var job in jobs)
        {
            var elapsed = job.FinishedAt.HasValue
                ? (job.FinishedAt.Value - job.CreatedAt).TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)
                : string.Empty;
            var fields = new[]
            {
                job.FileName,
                job.StageText,
                job.StageNote,
                job.FilePath,
                job.OutputPath,
                job.ResolutionText,
                job.MediaInfo?.DurationSeconds.ToString("F2", CultureInfo.InvariantCulture) ?? string.Empty,
                job.MediaInfo?.FileSizeBytes.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                job.SubtitleLabel,
                job.ErrorMessage,
                job.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                job.FinishedAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty,
                elapsed
            };
            sb.AppendLine(string.Join(",", fields.Select(Csv)));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    private static string Csv(string? value)
    {
        value ??= string.Empty;
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }
}
