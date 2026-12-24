using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

/// <summary>任务完成后的动作：打开输出目录、桌面提示、HTTP webhook 通知。</summary>
public static class CompletionNotifier
{
    private static HttpClient? _client;

    public static void OpenFolder(string? path)
    {
        try
        {
            var target = path;
            if (string.IsNullOrEmpty(target)) return;
            if (File.Exists(target)) target = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(target) || !Directory.Exists(target)) return;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
        }
        catch
        {
            // 打开资源管理器失败不影响任务结果
        }
    }

    public static void SelectInFolder(string? filePath)
    {
        try
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
        }
        catch
        {
            // 忽略
        }
    }

    /// <summary>右下角轻量提示（无第三方依赖，4 秒自动消失）。</summary>
    public static void ShowToast(string title, string message, int seconds = 4)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => ShowToast(title, message, seconds)));
            return;
        }

        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            ShowActivated = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            MaxWidth = 420
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        stack.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0xD5, 0xDB)),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 380
        });

        window.Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1F, 0x29, 0x37)),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 12, 16, 12),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 12, ShadowDepth = 2, Opacity = 0.35, Color = Colors.Black
            },
            Child = stack
        };

        window.Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            window.Left = area.Right - window.ActualWidth - 24;
            window.Top = area.Bottom - window.ActualHeight - 24;
        };
        window.MouseLeftButtonDown += (_, _) => window.Close();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 30)) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            window.Close();
        };
        window.Closed += (_, _) => timer.Stop();

        window.Show();
        timer.Start();
    }

    public static async Task<bool> PostWebhookAsync(AppSettings settings, string eventName, object payload, Action<string>? log = null)
    {
        if (!settings.WebhookEnabled || string.IsNullOrWhiteSpace(settings.WebhookUrl)) return false;
        try
        {
            _client ??= new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var body = JsonSerializer.Serialize(new
            {
                @event = eventName,
                timestamp = DateTimeOffset.Now.ToString("O"),
                machine = Environment.MachineName,
                payload
            });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await _client.PostAsync(settings.WebhookUrl.Trim(), content);
            if (!response.IsSuccessStatusCode)
            {
                log?.Invoke($"webhook 通知失败：HTTP {(int)response.StatusCode}");
                return false;
            }
            log?.Invoke("webhook 通知已发送");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"webhook 通知失败：{ex.Message}");
            return false;
        }
    }
}

/// <summary>headless 命令行入口：VideoSubtitleStudio.exe --convert a.mp4 b.mkv --format mp4h264 ...</summary>
public static class CliRunner
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    public const string HelpText = """
        视频字幕批量工作台 · 命令行模式

        用法：
          VideoSubtitleStudio.exe --convert <文件或目录...> [选项]

        输入
          --recursive                 目录递归扫描
          --jobs <1-4>                并发任务数（默认沿用设置，1~4）

        编码
          --format <fmt>              mp4h264 | mp4h265 | mkvh264 | mkvh265 | remux
          --quality <high|balanced|compact>   固定 CRF 三档
          --preset <veryfast|fast|medium|slow>
          --target-size <MB>          按目标体积编码（软件编码两遍）
          --resolution <original|1080p|720p|480p>
          --hardware <auto|nvenc|amf|software>
          --audio <copy|aac>          音轨处理方式
          --audio-bitrate <kbps>      转 AAC 时的码率（96~320）
          --audio-lang <chi,eng>      只保留指定语言音轨
          --no-metadata               不保留元数据与章节
          --trim <起>-<止>            裁剪片段（秒），如 --trim 60-120
          --outdir <目录>             输出目录
          --template <模板>           命名模板，支持 {name}
          --overwrite | --skip        同名冲突策略（默认自动编号）

        字幕
          --sub <字幕文件>            SRT/ASS/VTT
          --sub-mode <burn|soft>      硬压制（默认）或软封装
          --offset <秒>               字幕时间轴偏移，正数延后
          --sub-lang <标签>           字幕语言标签，默认 chi
          --font <字体名>             硬压字体，默认 Microsoft YaHei
          --font-size <像素>          1080p 基准字号，默认 24

        翻译
          --translate                 启用字幕翻译（需 --sub 或内嵌字幕直压）
          --provider <名称或ID>       指定翻译引擎，默认沿用设置
          --target-lang <语言>        目标语言，默认 zh-Hans
          --bilingual                 双语字幕
          --max-chars <n>             译文每行字数，0 表示不断行
          --no-fallback               关闭引擎失败自动回退

        收尾
          --report <csv路径>          写出批量结果 CSV
          --open                      完成后打开输出目录
          --notify                    完成后弹出桌面提示
          --webhook <url>             完成后 POST 通知到该地址
          --quiet                     只输出最终汇总
          --help                      显示本帮助

        退出码：0 全部成功；1 有失败；2 参数错误
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        AttachConsoleQuietly();
        try
        {
            var options = CliOptions.Parse(args);
            if (options.Help || options.Inputs.Count == 0)
            {
                Write(HelpText);
                return options.Help ? 0 : 2;
            }

            var settings = AppSettings.Load();
            options.ApplyTo(settings);

            var files = CollectInputs(options);
            if (files.Count == 0)
            {
                Write("没有找到可处理视频文件（支持 mp4/mkv/mov/avi/webm/m4v/ts/flv/wmv/mpg/mpeg/3gp）");
                return 2;
            }

            Write($"待处理 {files.Count} 个文件，并发 {settings.Concurrency} 路，输出格式 {settings.OutputFormat}");
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            using var scheduler = new BatchScheduler(paths, settings);
            scheduler.StatusChanged += (_, message) =>
            {
                if (!options.Quiet) Write(message);
            };
            scheduler.EnqueueFiles(files);
            scheduler.Start();

            var sw = Stopwatch.StartNew();
            while (scheduler.Jobs.Any(j => !j.IsFinished))
            {
                await Task.Delay(500);
                if (sw.Elapsed > TimeSpan.FromHours(12)) break;
            }

            var jobs = scheduler.Jobs.ToList();
            foreach (var job in jobs)
            {
                var line = job.Stage switch
                {
                    JobStage.Completed => $"[完成] {job.FileName} → {job.OutputPath}（{job.Progress:0}%）",
                    JobStage.Cancelled => $"[跳过] {job.FileName}：{job.StageNote}",
                    _ => $"[失败] {job.FileName}：{job.ErrorMessage}"
                };
                if (!options.Quiet || job.Stage != JobStage.Completed) Write(line);
            }

            var completed = jobs.Count(j => j.Stage == JobStage.Completed);
            var failed = jobs.Count(j => j.Stage == JobStage.Failed);
            var cancelled = jobs.Count(j => j.Stage == JobStage.Cancelled);
            Write($"汇总：共 {jobs.Count} 个，成功 {completed}，失败 {failed}，跳过 {cancelled}，耗时 {sw.Elapsed:hh\\:mm\\:ss}");

            if (!string.IsNullOrWhiteSpace(options.ReportPath))
            {
                try
                {
                    JobListSerializer.ExportReport(jobs, options.ReportPath);
                    Write($"结果报告：{options.ReportPath}");
                }
                catch (Exception ex)
                {
                    Write("写出报告失败：" + ex.Message);
                }
            }

            var payload = new
            {
                total = jobs.Count,
                completed,
                failed,
                cancelled,
                outputs = jobs.Select(j => new { file = j.FilePath, output = j.OutputPath, stage = j.Stage.ToString() }).ToList()
            };
            if (options.OpenOnFinish) CompletionNotifier.OpenFolder(settings.OutputDirectory);
            if (options.NotifyOnFinish)
                CompletionNotifier.ShowToast("批量任务完成", $"成功 {completed} · 失败 {failed} · 跳过 {cancelled}");
            if (!string.IsNullOrWhiteSpace(options.WebhookUrl))
            {
                settings.WebhookEnabled = true;
                settings.WebhookUrl = options.WebhookUrl;
                await CompletionNotifier.PostWebhookAsync(settings, "batch.completed", payload, Write);
            }

            return failed > 0 ? 1 : 0;
        }
        catch (CliParseException ex)
        {
            Write("参数错误：" + ex.Message);
            Write("使用 --help 查看支持的命令行选项");
            return 2;
        }
        catch (Exception ex)
        {
            Write("执行失败：" + ex);
            return 1;
        }
    }

    private static List<string> CollectInputs(CliOptions options)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in options.Inputs)
        {
            if (Directory.Exists(input))
            {
                foreach (var file in Directory.EnumerateFiles(input, "*",
                             options.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
                {
                    if (seen.Add(file)) result.Add(file);
                }
            }
            else if (File.Exists(input))
            {
                if (seen.Add(input)) result.Add(input);
            }
        }
        return result;
    }

    private static void Write(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        try { Console.WriteLine(line); } catch { /* 无控制台 */ }
    }

    private static void AttachConsoleQuietly()
    {
        try
        {
            if (AttachConsole(AttachParentProcess))
            {
                var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
                Console.SetOut(stdout);
            }
        }
        catch
        {
            // 无父控制台时忽略
        }
    }
}

public sealed class CliParseException : Exception
{
    public CliParseException(string message) : base(message) { }
}

public sealed class CliOptions
{
    public List<string> Inputs { get; } = new();
    public bool Help { get; private set; }
    public bool Recursive { get; private set; }
    public bool Quiet { get; private set; }
    public bool OpenOnFinish { get; private set; }
    public bool NotifyOnFinish { get; private set; }
    public bool Translate { get; private set; }
    public bool Bilingual { get; private set; }
    public bool NoFallback { get; private set; }
    public bool NoMetadata { get; private set; }
    public string? ReportPath { get; private set; }
    public string? WebhookUrl { get; private set; }

    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

    public static CliOptions Parse(string[] args)
    {
        var options = new CliOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith('-'))
            {
                options.Inputs.Add(arg);
                continue;
            }

            var name = arg.TrimStart('-').ToLowerInvariant();
            switch (name)
            {
                case "convert" or "cli":
                    break;
                case "help" or "?":
                    options.Help = true;
                    break;
                case "recursive" or "r":
                    options.Recursive = true;
                    break;
                case "quiet" or "q":
                    options.Quiet = true;
                    break;
                case "open":
                    options.OpenOnFinish = true;
                    break;
                case "notify":
                    options.NotifyOnFinish = true;
                    break;
                case "translate":
                    options.Translate = true;
                    break;
                case "bilingual":
                    options.Bilingual = true;
                    break;
                case "no-fallback":
                    options.NoFallback = true;
                    break;
                case "no-metadata":
                    options.NoMetadata = true;
                    break;
                case "overwrite" or "skip":
                    options._flags.Add(name);
                    break;
                case "report" or "webhook" or "outdir" or "format" or "quality" or "preset" or "target-size"
                    or "resolution" or "hardware" or "audio" or "audio-bitrate" or "audio-lang" or "trim"
                    or "template" or "sub" or "sub-mode" or "offset" or "sub-lang" or "font" or "font-size"
                    or "provider" or "target-lang" or "max-chars" or "jobs":
                    if (i + 1 >= args.Length) throw new CliParseException($"选项 --{name} 缺少取值");
                    options._values[name] = args[++i];
                    if (name == "report") options.ReportPath = options._values[name];
                    if (name == "webhook") options.WebhookUrl = options._values[name];
                    break;
                default:
                    throw new CliParseException($"未知选项 {arg}");
            }
        }
        return options;
    }

    private string? Get(string key) => _values.TryGetValue(key, out var v) ? v.Trim() : null;

    private static double ParseDouble(string? raw, double fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    private static int ParseInt(string? raw, int fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    public void ApplyTo(AppSettings settings)
    {
        if (Get("format") is { } format)
        {
            settings.OutputFormat = format.ToLowerInvariant() switch
            {
                "mp4h264" or "mp4" or "h264" => OutputFormat.Mp4H264,
                "mp4h265" or "mp4hevc" or "h265" => OutputFormat.Mp4H265,
                "mkvh264" or "mkv" => OutputFormat.MkvH264,
                "mkvh265" or "mkvhevc" => OutputFormat.MkvH265,
                "remux" or "copy" => OutputFormat.Remux,
                _ => throw new CliParseException($"不支持的输出格式：{format}")
            };
        }

        if (Get("quality") is { } quality)
        {
            settings.QualityMode = QualityMode.Crf;
            settings.Quality = quality.ToLowerInvariant() switch
            {
                "high" => QualityPreset.High,
                "balanced" => QualityPreset.Balanced,
                "compact" => QualityPreset.Compact,
                _ => throw new CliParseException($"不支持的画质档位：{quality}")
            };
        }

        if (Get("target-size") is { } targetSize)
        {
            settings.QualityMode = QualityMode.TargetSize;
            settings.TargetSizeMb = Math.Clamp(ParseInt(targetSize, 300), 5, 100000);
        }

        if (Get("preset") is { } preset)
        {
            settings.Preset = preset.ToLowerInvariant() switch
            {
                "veryfast" => EncoderPreset.VeryFast,
                "fast" => EncoderPreset.Fast,
                "medium" => EncoderPreset.Medium,
                "slow" => EncoderPreset.Slow,
                _ => throw new CliParseException($"不支持的 preset：{preset}")
            };
        }

        if (Get("resolution") is { } resolution)
        {
            settings.Resolution = resolution.ToLowerInvariant() switch
            {
                "original" or "source" => ResolutionMode.Original,
                "1080p" or "1080" => ResolutionMode.P1080,
                "720p" or "720" => ResolutionMode.P720,
                "480p" or "480" => ResolutionMode.P480,
                _ => throw new CliParseException($"不支持的分辨率：{resolution}")
            };
        }

        if (Get("hardware") is { } hardware)
        {
            settings.Hardware = hardware.ToLowerInvariant() switch
            {
                "auto" => HardwareMode.Auto,
                "nvenc" or "nvidia" => HardwareMode.Nvenc,
                "amf" or "amd" => HardwareMode.Amf,
                "software" or "cpu" => HardwareMode.Software,
                _ => throw new CliParseException($"不支持的硬件编码：{hardware}")
            };
        }

        if (Get("audio") is { } audio)
        {
            settings.AudioMode = audio.ToLowerInvariant() switch
            {
                "copy" => AudioMode.Copy,
                "aac" => AudioMode.Aac,
                _ => throw new CliParseException($"不支持的音频处理：{audio}")
            };
        }

        if (Get("audio-bitrate") is { } audioBitrate)
            settings.AudioBitrateKbps = Math.Clamp(ParseInt(audioBitrate, 192), 64, 512);

        if (Get("audio-lang") is { } audioLang) settings.AudioLanguages = audioLang;

        if (NoMetadata) settings.KeepMetadata = false;

        if (Get("trim") is { } trim)
        {
            var parts = trim.Split('-', StringSplitOptions.TrimEntries);
            if (parts.Length is 1 or 2)
            {
                settings.TrimStartSeconds = Math.Max(0, ParseDouble(parts[0], 0));
                settings.TrimEndSeconds = parts.Length == 2 ? Math.Max(0, ParseDouble(parts[1], 0)) : 0;
            }
            else
            {
                throw new CliParseException("--trim 格式应为 起始-结束，例如 --trim 60-120");
            }
        }

        if (Get("outdir") is { } outdir) settings.OutputDirectory = outdir;
        if (Get("template") is { } template) settings.FileNameTemplate = template;
        if (_flags.Contains("overwrite")) settings.Collision = CollisionMode.Overwrite;
        if (_flags.Contains("skip")) settings.Collision = CollisionMode.Skip;
        if (Get("jobs") is { } jobs) settings.Concurrency = Math.Clamp(ParseInt(jobs, settings.Concurrency), 1, 4);

        var subMode = Get("sub-mode")?.ToLowerInvariant();
        if (subMode is not null && subMode is not ("burn" or "soft"))
            throw new CliParseException($"不支持的 --sub-mode：{subMode}");

        settings.Subtitle = new SubtitleOptions
        {
            Mode = Get("sub") is { } subPath
                ? (subMode == "soft" ? SubtitleMode.ExternalSoft : SubtitleMode.ExternalBurn)
                : settings.Subtitle.Mode,
            ExternalPath = Get("sub") ?? settings.Subtitle.ExternalPath,
            OffsetSeconds = ParseDouble(Get("offset"), settings.Subtitle.OffsetSeconds),
            LanguageTag = Get("sub-lang") ?? settings.Subtitle.LanguageTag,
            Style = new SubtitleStyle
            {
                FontName = Get("font") ?? settings.Subtitle.Style.FontName,
                FontSize = Math.Clamp(ParseInt(Get("font-size"), settings.Subtitle.Style.FontSize), 8, 120),
                PrimaryColor = settings.Subtitle.Style.PrimaryColor,
                OutlineColor = settings.Subtitle.Style.OutlineColor,
                Outline = settings.Subtitle.Style.Outline,
                Shadow = settings.Subtitle.Style.Shadow,
                Alignment = settings.Subtitle.Style.Alignment,
                MarginV = settings.Subtitle.Style.MarginV,
                Bold = settings.Subtitle.Style.Bold
            }
        };

        if (Get("sub") is { } external && !File.Exists(external))
            throw new CliParseException($"字幕文件不存在：{external}");

        var translation = settings.Translation.Default;
        translation.Enabled = Translate || translation.Enabled && Get("provider") is not null;
        if (Translate) translation.Enabled = true;
        if (Get("provider") is { } providerName)
        {
            var provider = settings.Translation.Providers.FirstOrDefault(p =>
                               p.Name.Equals(providerName, StringComparison.OrdinalIgnoreCase)) ??
                           settings.Translation.Providers.FirstOrDefault(p =>
                               p.Id.Equals(providerName, StringComparison.OrdinalIgnoreCase));
            if (provider is null) throw new CliParseException($"未找到翻译引擎：{providerName}");
            translation.ProviderId = provider.Id;
        }
        if (Get("target-lang") is { } targetLang) translation.TargetLanguage = targetLang;
        if (Bilingual) translation.Bilingual = true;
        if (Get("max-chars") is { } maxChars) translation.MaxCharsPerLine = Math.Clamp(ParseInt(maxChars, 18), 0, 120);
        if (NoFallback) translation.AutoFallback = false;
    }
}
