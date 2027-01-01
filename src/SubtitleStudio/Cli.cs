using System.Runtime.InteropServices;
using SubtitleStudio.Models;
using SubtitleStudio.Services;

namespace SubtitleStudio;

/// <summary>
/// 无界面模式：SubtitleStudio.exe --cli --input D:\mkv --out D:\mp4 [--no-translate] [--overwrite]
/// 复用同一套 JobRunner 流水线，方便挂计划任务或批量脚本。
/// </summary>
public static class Cli
{
    public static bool IsHeadless(string[] args) => args.Any(a => a is "--cli" or "-cli" or "--headless");

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int dwFlags);
    private const int ATTACH_PARENT_PROCESS = -1;

    /// <summary>同步回报进度的 IProgress（Progress&lt;T&gt; 会丢到线程池，控制台输出顺序会乱）。</summary>
    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _act;
        public SyncProgress(Action<T> act) => _act = act;
        public void Report(T value) => _act(value);
    }

    public static async Task<int> Run(string[] args)
    {
        try { AttachConsole(ATTACH_PARENT_PROCESS); } catch { }
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }

        var opt = Parse(args);
        var settings = AppSettings.Load();

        if (opt.TryGetValue("out", out var outDir)) settings.OutputDir = outDir;
        if (opt.TryGetValue("format", out var fmt)) settings.TargetFormat = fmt;
        if (opt.TryGetValue("crf", out var crf) && int.TryParse(crf, out var c)) settings.Crf = c;
        if (opt.TryGetValue("preset", out var pre)) settings.EncodePreset = pre;
        if (opt.TryGetValue("parallel", out var par) && int.TryParse(par, out var p)) settings.MaxParallel = Math.Max(1, p);
        if (opt.ContainsKey("no-translate")) settings.TranslateSubtitle = false;
        if (opt.ContainsKey("no-burn")) settings.BurnSubtitle = false;
        if (opt.ContainsKey("overwrite")) settings.SkipExisting = false;
        if (opt.ContainsKey("no-recursive")) settings.IncludeSubDirs = false;
        if (opt.TryGetValue("ffmpeg", out var ff)) settings.FfmpegPath = ff;
        if (opt.TryGetValue("ffprobe", out var fp)) settings.FfprobePath = fp;
        if (opt.TryGetValue("engine", out var eng)) settings.TranslateEngine = eng;
        if (opt.TryGetValue("model", out var model)) settings.AiModel = model;
        if (opt.TryGetValue("endpoint", out var ep)) settings.AiEndpoint = ep;
        // 密钥从环境变量读，避免把 Key 写进 settings.json 或命令行历史
        if (opt.TryGetValue("api-key-env", out var keyEnv)
            && Environment.GetEnvironmentVariable(keyEnv) is { Length: > 0 } keyVal)
            settings.AiApiKey = keyVal;
        if (opt.TryGetValue("batch", out var bat) && int.TryParse(bat, out var b) && b > 0) settings.BatchSize = Math.Min(2000, b);
        if (opt.TryGetValue("batch-chars", out var bc) && int.TryParse(bc, out var bch) && bch > 0)
            settings.MaxBatchChars = Math.Clamp(bch, 1000, 100000);
        if (opt.TryGetValue("context", out var ctxs) && int.TryParse(ctxs, out var cx) && cx >= 0) settings.ContextLines = Math.Min(20, cx);
        // 繁→简方式：builtin 内置词典（默认）/ opencc / ai
        foreach (var key in new[] { "zh-mode", "zhmode" })
            if (opt.TryGetValue(key, out var zm) && (zm == "builtin" || zm == "opencc" || zm == "ai")) settings.ZhMode = zm;
        // 目标语言 / 双语 / 分辨率 / 本地字幕
        if (opt.TryGetValue("target-lang", out var tl) && LanguageCatalog.Normalize(tl) is { Length: > 0 } tlNorm)
            settings.TargetLanguage = tlNorm;
        if (opt.ContainsKey("bilingual")) settings.Bilingual = true;
        if (opt.TryGetValue("bilingual-top", out var bt) && (bt is "primary" or "secondary"))
            settings.BilingualTop = bt;
        if (opt.TryGetValue("resolution", out var res) && ResolutionPresets.Normalize(res) is { Length: > 0 } resNorm)
            settings.ResolutionPreset = resNorm;
        if (opt.TryGetValue("sub-file", out var subf)) settings.ExternalSubtitlePath = subf;

        if (!opt.TryGetValue("input", out var input) || input.Length == 0)
        {
            Console.Error.WriteLine("用法: SubtitleStudio --cli --input <文件或目录> [--out 目录] [--format mp4] [--crf 20] [--preset medium] [--parallel 1]");
            Console.Error.WriteLine("      翻译: [--engine ollama|openai|off] [--model 名称] [--endpoint url] [--batch 在线API最多行数] [--batch-chars 在线API单批字符] [--context 前后各N行] [--zh-mode builtin|opencc|ai] [--no-translate] [--api-key-env 变量名]");
            Console.Error.WriteLine("            Ollama 低配模式始终逐行；ModelScope/Qwen 自动发送 enable_thinking=false");
            Console.Error.WriteLine("      字幕: [--target-lang zh-Hans|en|ja…] [--bilingual] [--bilingual-top primary|secondary] [--sub-file 本地字幕] [--resolution 1080|720|480|2160|1440|source]");
            Console.Error.WriteLine("      其他: [--no-burn] [--overwrite] [--no-recursive] [--ffmpeg 路径] [--ffprobe 路径]（找不到时自动释放内置 FFmpeg）");
            return 2;
        }

        var tools = ToolPaths.ResolveOrExtract(settings, new SyncProgress<string>(Console.WriteLine));
        if (!tools.HasFfmpeg)
        {
            Console.Error.WriteLine("未找到 ffmpeg.exe，可用 --ffmpeg 指定路径（或改用带内置引擎的正式版）");
            return 3;
        }

        var files = CollectFiles(input, settings.IncludeSubDirs);
        if (files.Count == 0)
        {
            Console.Error.WriteLine("没有找到视频文件：" + input);
            return 4;
        }

        var runner = new JobRunner(settings, tools);
        var gate = new SemaphoreSlim(Math.Max(1, settings.MaxParallel));
        int ok = 0, fail = 0, skip = 0;
        string root = Directory.Exists(input) ? input : Path.GetDirectoryName(input) ?? input;

        Console.WriteLine($"共 {files.Count} 个视频，并发 {settings.MaxParallel}，输出 {settings.OutputDir}");

        var tasks = files.Select(async f =>
        {
            await gate.WaitAsync();
            try
            {
                var job = new JobItem(settings, f, root);
                await runner.RunAsync(job, a => a(), CancellationToken.None);

                switch (job.Status)
                {
                    case JobStatus.Done: Interlocked.Increment(ref ok); break;
                    case JobStatus.Skipped: Interlocked.Increment(ref skip); break;
                    default: Interlocked.Increment(ref fail); break;
                }
                Console.WriteLine($"[{job.StatusText}] {job.FileName} {job.Message}");
            }
            finally { gate.Release(); }
        });

        await Task.WhenAll(tasks);
        runner.Translator.SaveCache();

        Console.WriteLine($"完成 {ok}，跳过 {skip}，失败 {fail}");
        // CLI 的命令行参数只对本次运行有效，不回写全局设置（否则一次测试会把 GUI 默认值改掉）
        return fail == 0 ? 0 : 1;
    }

    private static List<string> CollectFiles(string input, bool recursive)
    {
        if (File.Exists(input)) return new List<string> { input };
        if (!Directory.Exists(input)) return new List<string>();

        var opt = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = recursive };
        var exts = new[] { ".mkv", ".mp4", ".avi", ".ts", ".webm", ".mov", ".m4v", ".mpg", ".mpeg", ".m2ts", ".flv", ".wmv" };
        return Directory.EnumerateFiles(input, "*", opt)
            .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .ToList();
    }

    /// <summary>--key value 与 --flag 两种写法。</summary>
    private static Dictionary<string, string> Parse(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var key = args[i][2..];
            if (key is "cli" or "headless") continue;

            if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) d[key] = args[++i];
            else d[key] = "";
        }
        return d;
    }
}
