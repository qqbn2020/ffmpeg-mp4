global using System.IO;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SubtitleStudio.Models;
using SubtitleStudio.Services;

// 真实 AI 翻译压测。密钥只从环境变量读取，不写文件、不打印。
// 示例（PowerShell）：
// $env:MS_API_KEY="..."; dotnet run --project tests\AiProbe -c Release -- `
//   --engine openai --endpoint https://api-inference.modelscope.cn/v1 --model ZhipuAI/GLM-4.7-Flash `
//   --api-key-env MS_API_KEY --lines 240 --batch 500 --batch-chars 20000 --out tests\results\ms.json

static Dictionary<string, string> Args(string[] args)
{
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--")) continue;
        var key = args[i][2..];
        d[key] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
    }
    return d;
}

var a = Args(args);
string engine = a.GetValueOrDefault("engine", "openai");
string endpoint = a.GetValueOrDefault("endpoint", engine == "ollama" ? "http://127.0.0.1:11434/api/generate" : "https://api-inference.modelscope.cn/v1");
string model = a.GetValueOrDefault("model", engine == "ollama" ? "kaelri/hy-mt2:7b-q4_K_M" : "ZhipuAI/GLM-4.7-Flash");
int linesCount = int.Parse(a.GetValueOrDefault("lines", a.ContainsKey("srt") ? "0" : "24"));
int batch = int.Parse(a.GetValueOrDefault("batch", "500"));
int chars = int.Parse(a.GetValueOrDefault("batch-chars", "20000"));
int context = int.Parse(a.GetValueOrDefault("context", "0"));
string outFile = a.GetValueOrDefault("out", Path.Combine("tests", "results", $"{engine}-probe.json"));
string apiKey = "";
if (a.TryGetValue("api-key-env", out var envName)) apiKey = Environment.GetEnvironmentVariable(envName) ?? "";

var sentences = new[]
{
    "The station was almost empty when the last train arrived",
    "She opened the letter and read the first sentence twice",
    "We need to leave before the storm reaches the coast",
    "He promised to call his brother as soon as he got home",
    "The old bridge has been closed for repairs since Monday",
    "Please keep every subtitle on its own numbered line",
    "They found a small notebook under the wooden table",
    "Nobody knew why the lights suddenly went out",
    "The children were waiting outside the museum entrance",
    "I thought you had already spoken to the manager",
    "This is the only way to cross the river tonight",
    "The doctor asked her to stay in bed for two days",
};
List<string> lines;
bool realSrt = a.TryGetValue("srt", out var srtPath);
if (realSrt)
{
    var entries = SrtService.Parse(srtPath!);
    // 与 JobRunner 完全一致：解析后的每一条 Lines 都送译，不在探针里额外清洗。
    lines = entries.SelectMany(e => e.Lines).ToList();
    if (linesCount > 0) lines = lines.Take(linesCount).ToList();
    linesCount = lines.Count;
    if (a.TryGetValue("source-out", out var sourceOut)) SrtService.Write(sourceOut, entries);
    Console.WriteLine($"SRT={srtPath} ENTRIES={entries.Count} RAW_LINES={entries.Sum(e => e.Lines.Count)} FLAT_LINES={linesCount}");
}
else
{
    lines = Enumerable.Range(0, linesCount)
        .Select(i => $"Scene {i / 12 + 1}, subtitle {i + 1}: {sentences[i % sentences.Length]}; reference marker R{(i + 1):0000}.")
        .ToList();
}

var cfg = new AppSettings
{
    TranslateEngine = engine,
    AiEndpoint = endpoint,
    AiModel = model,
    AiApiKey = apiKey,
    BatchSize = batch,
    MaxBatchChars = chars,
    ContextLines = context,
    TimeoutSec = int.Parse(a.GetValueOrDefault("timeout", "300")),
    Temperature = 0.1,
    FallbackOriginal = true,
    BackupEndpoint = "",
};

Console.WriteLine($"ENGINE={engine} MODEL={model} LINES={linesCount} CHARS={lines.Sum(x => x.Length)} BATCH={batch} BATCH_CHARS={chars}");
Console.WriteLine("KEY=" + (string.IsNullOrEmpty(apiKey) ? "(none)" : "(loaded from environment, hidden)"));

var sw = Stopwatch.StartNew();
var translator = new TranslationService();
List<string> translated;
try
{
    translated = await translator.TranslateLinesAsync(lines, cfg, null, new Progress<(int done, int total)>(p =>
        Console.WriteLine($"PROGRESS {p.done}/{p.total}")), CancellationToken.None);
}
catch (Exception ex)
{
    Console.WriteLine("FATAL=" + ex.Message);
    return 2;
}
sw.Stop();
translator.SaveCache();

int fallback = translated.Select((v, i) => (v, i)).Count(x => string.Equals(x.v.Trim(), lines[x.i], StringComparison.Ordinal));
int chinese = translated.Count(v => Regex.IsMatch(v, "[\\u4e00-\\u9fff]"));
int missingMarkers = realSrt ? 0 : translated.Select((v, i) => (v, i)).Count(x => !x.v.Contains($"R{(x.i + 1):0000}", StringComparison.OrdinalIgnoreCase));
if (realSrt && a.TryGetValue("srt-out", out var srtOut))
{
    var outputEntries = SrtService.Parse(srtPath!);
    int p = 0;
    foreach (var entry in outputEntries)
        for (int i = 0; i < entry.Lines.Count; i++)
        {
            if (p >= translated.Count) throw new InvalidOperationException("译文行数不足，未写出 SRT");
            entry.Lines[i] = translated[p++];
        }
    if (p != translated.Count) throw new InvalidOperationException($"译文行数不一致：已映射 {p}，实际 {translated.Count}");
    SrtService.Write(srtOut, outputEntries);
}

var report = new
{
    engine,
    model,
    endpoint = new Uri(endpoint.Contains("/api/generate") || endpoint.Contains("/chat/completions") ? endpoint : endpoint.TrimEnd('/') + "/").GetLeftPart(UriPartial.Authority),
    requestedLines = linesCount,
    requestedCharacters = lines.Sum(x => x.Length),
    configuredBatch = batch,
    configuredBatchCharacters = chars,
    ollamaForcedSingleLine = engine == "ollama",
    elapsedSeconds = Math.Round(sw.Elapsed.TotalSeconds, 2),
    returnedLines = translated.Count,
    chineseLines = chinese,
    originalFallbackLines = fallback,
    missingMarkers,
    cacheHits = translator.CacheHits,
    plannedBatches = translator.PlannedBatchCount,
    actualHttpRequests = translator.HttpRequestCount,
    largestPlannedBatchLines = translator.LargestPlannedBatchLines,
    largestPlannedBatchCharacters = translator.LargestPlannedBatchCharacters,
    passed = translated.Count == lines.Count && chinese >= Math.Max(1, (int)(linesCount * (realSrt ? 0.75 : 0.9))) && missingMarkers == 0,
    samples = translated.Take(3).Concat(translated.TakeLast(2)).ToArray(),
    translated,
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
File.WriteAllText(outFile, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));

Console.WriteLine($"RESULT lines={translated.Count}/{lines.Count} chinese={chinese} fallback={fallback} missingMarkers={missingMarkers} batches={translator.PlannedBatchCount} http={translator.HttpRequestCount} largest={translator.LargestPlannedBatchLines}lines/{translator.LargestPlannedBatchCharacters}chars elapsed={sw.Elapsed.TotalSeconds:0.0}s passed={report.passed}");
foreach (var s in report.samples) Console.WriteLine("SAMPLE " + s);
Console.WriteLine("REPORT=" + Path.GetFullPath(outFile));
return report.passed ? 0 : 1;
