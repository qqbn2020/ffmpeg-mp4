using System.Diagnostics;
using SubtitleStudio.Models;

namespace SubtitleStudio.Services;

/// <summary>
/// 单条任务的完整流水线：探测 → 抽字幕轨 → 选源 → 繁转简/大模型翻译 → 断行与偏移 → 压制烧字 → 清理临时文件。
/// </summary>
public sealed class JobRunner
{
    private readonly AppSettings _cfg;
    private readonly ToolPaths _tools;
    private readonly ProbeService _probe;
    private readonly SrtService _srt;
    private readonly EncodeService _encode;

    public TranslationService Translator { get; } = new();

    public JobRunner(AppSettings cfg, ToolPaths tools)
    {
        _cfg = cfg;
        _tools = tools;
        _probe = new ProbeService(tools);
        _srt = new SrtService(tools);
        _encode = new EncodeService(tools);
    }

    public async Task RunAsync(JobItem job, Action<Action> ui, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string temp = Path.Combine(Path.GetTempPath(), "SubtitleStudio", Guid.NewGuid().ToString("N"));

        try
        {
            // ---------- 1. 探测 ----------
            ui(() => { job.Status = JobStatus.Probing; job.Message = "探测媒体信息…"; job.Progress = 0; });
            var media = await _probe.ProbeAsync(job.FilePath, ct).ConfigureAwait(false);
            if (!media.Ok) throw new InvalidOperationException(media.Error);

            ui(() =>
            {
                job.Probed = true;
                job.DurationSec = media.DurationSec;
                job.Resolution = media.Resolution;
                job.SourceCodec = media.VideoCodec;
                job.SubtitleTracks = media.Subtitles;
                job.AudioTracks = media.Audios;
                job.RaiseMeta();
            });

            // ---------- 2. 输出去重 ----------
            var output = _encode.BuildOutputPath(job, _cfg);
            ui(() => job.OutputPath = output);

            if (_cfg.SkipExisting && File.Exists(output) && new FileInfo(output).Length > 0)
            {
                Logger.Info($"已存在，跳过：{output}");
                ui(() => { job.Status = JobStatus.Skipped; job.Message = "输出已存在，跳过"; job.Progress = 100; });
                return;
            }

            // ---------- 3. 字幕 ----------
            string? srt = null;
            if ((job.BurnSubtitle || job.TranslateSubtitle) && media.Subtitles.Count > 0)
            {
                ui(() => { job.Status = JobStatus.Extracting; job.Message = "提取字幕轨…"; });
                var files = await _srt.ExtractAsync(job.FilePath, temp, media.Subtitles, ct).ConfigureAwait(false);
                var (track, file, kind) = _srt.PickSource(media.Subtitles, files, job.SubTrackIndex);

                if (track == null)
                {
                    ui(() => job.SubHint = "未找到可用字幕轨");
                    Logger.Warn($"{job.FileName}：没有可导出的字幕轨");
                }
                else
                {
                    var mode = kind switch
                    {
                        "zh-s" => "简体直出",
                        "zh-t" => "繁→简(" + (_cfg.ZhMode switch { "ai" => "大模型", "opencc" => "OpenCC", _ => "内置词典" }) + ")",
                        _ => job.TranslateSubtitle ? "AI 翻译" : "原样烧录",
                    };
                    ui(() => job.SubHint = $"{track.Display} → {mode}");

                    var target = Path.Combine(temp, Path.GetFileNameWithoutExtension(job.FileName) + ".zh.srt");
                    srt = await BuildTargetSrtAsync(job, kind, file, target, ct).ConfigureAwait(false);
                }
            }
            else if (media.Subtitles.Count == 0)
            {
                ui(() => job.SubHint = "无字幕轨");
            }

            // ---------- 4. 压制 ----------
            ui(() => { job.Status = JobStatus.Encoding; job.Message = "压制中…"; job.Progress = 0; });

            var code = await _encode.RunAsync(job, media, srt, output, new ProgressAction<EncodeProgress>(p =>
            {
                ui(() =>
                {
                    job.Progress = p.Ratio * 100;
                    job.SpeedText = string.IsNullOrEmpty(p.Speed) ? "" : p.Speed;
                    var remain = media.DurationSec * (1 - p.Ratio);
                    if (double.TryParse((p.Speed ?? "").TrimEnd('x'), out var sp) && sp > 0.01)
                        job.EtaText = "剩余 " + MediaInfo.FormatDuration(remain / sp);
                });
            }), ct).ConfigureAwait(false);

            if (code != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
                throw new InvalidOperationException($"ffmpeg 退出码 {code}，未生成有效输出文件");

            job.Elapsed = sw.Elapsed;
            Logger.Ok($"{job.FileName} 完成，用时 {job.Elapsed:hh\\:mm\\:ss} → {output}");
            ui(() =>
            {
                job.Status = JobStatus.Done;
                job.Progress = 100;
                job.Message = "完成 · " + MediaInfo.FormatSize(new FileInfo(output).Length);
            });
        }
        catch (OperationCanceledException)
        {
            Logger.Warn($"{job.FileName} 已取消");
            ui(() => { job.Status = JobStatus.Canceled; job.Message = "已取消"; });
        }
        catch (Exception ex)
        {
            Logger.Err($"{job.FileName} 失败：{ex.Message}");
            ui(() => { job.Status = JobStatus.Failed; job.Message = ex.Message; });
        }
        finally
        {
            if (_cfg.DeleteTempSubtitles) SrtService.DeleteTree(temp);
            ui(() => { job.ShowSubProgress = false; job.SubProgress = 0; });
        }
    }

    /// <summary>用内置词典把整个 srt 文件繁转简；返回改动的字符数，出错返回 -1。</summary>
    private static int ZhConvertFile(string src, string dst)
    {
        try
        {
            var text = File.ReadAllText(src);
            if (text.StartsWith("\uFEFF")) text = text[1..];
            var lines = text.Replace("\r\n", "\n").Split('\n');
            int diff = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                var c = ZhConvert.ToSimple(lines[i]);
                diff += ZhConvert.DiffCount(lines[i], c);
                lines[i] = c;
            }
            File.WriteAllText(dst, string.Join("\n", lines), new System.Text.UTF8Encoding(false));
            return diff;
        }
        catch (Exception ex)
        {
            Logger.Warn("内置词典转换失败：" + ex.Message);
            return -1;
        }
    }

    /// <summary>把源字幕整理成要烧录的简体中文 srt。</summary>
    private async Task<string?> BuildTargetSrtAsync(JobItem job, string kind, string sourceFile, string target, CancellationToken ct)
    {
        string baseFile = sourceFile;

        // 繁→简：默认用内置词典（零依赖、毫秒级、绝不改行数）；
        // 显式选了 OpenCC 就先试它，选了大模型就跳过本地转换进 AI 链路。
        if (kind == "zh-t")
        {
            if (_cfg.ZhMode == "ai")
            {
                Logger.Info("按设置使用大模型做繁转简");
                kind = "other";
            }
            else
            {
                var t2s = Path.ChangeExtension(sourceFile, ".t2s.srt");
                bool done = false;

                if (_cfg.ZhMode == "opencc")
                {
                    done = await _srt.OpenccAsync(sourceFile, t2s, ct).ConfigureAwait(false);
                    if (done) Logger.Ok("OpenCC 繁转简完成");
                    else Logger.Warn("OpenCC 不可用，自动改用内置繁简词典");
                }

                if (!done && ZhConvert.Available)
                {
                    int diff = ZhConvertFile(sourceFile, t2s);
                    if (diff >= 0)
                    {
                        done = true;
                        baseFile = t2s;
                        Logger.Ok($"内置繁简词典转换完成，共改动 {diff} 个字符（字表 {ZhConvert.CharCount} 条 / 词组 {ZhConvert.PhraseCount} 条）");
                    }
                }

                if (!done)
                {
                    Logger.Warn("本地繁转简不可用（内置词典与 OpenCC 都没生效），改由大模型转简体");
                    kind = "other";
                }
            }
        }

        var entries = SrtService.Parse(baseFile);
        if (entries.Count == 0)
        {
            Logger.Warn("字幕解析后为空，将不烧录字幕");
            return null;
        }

        SrtService.Shift(entries, job.SubOffsetSec);

        if ((kind == "other" || kind == "en") && job.TranslateSubtitle)
        {
            var texts = new List<string>();
            var map = new List<(int e, int l)>();
            for (int i = 0; i < entries.Count; i++)
                for (int j = 0; j < entries[i].Lines.Count; j++) { texts.Add(entries[i].Lines[j]); map.Add((i, j)); }

            ui_report_start(job, texts.Count);

            var prog = new Progress<(int done, int total)>(p =>
            {
                job.ShowSubProgress = true;
                job.SubProgress = p.total > 0 ? p.done * 100.0 / p.total : 0;
            });

            var translated = await Translator.TranslateLinesAsync(texts, Snapshot(job), job, prog, ct).ConfigureAwait(false);

            for (int k = 0; k < map.Count; k++)
            {
                var (e, l) = map[k];
                entries[e].Lines[l] = translated[k];
            }
            Logger.Info($"{job.FileName}：翻译完成 {translated.Count} 行，缓存命中 {Translator.CacheHits} 次");
        }

        // 统一按显示宽度重新断行
        foreach (var e in entries)
        {
            var joined = string.Join(" ", e.Lines.Select(x => x.Trim())).Trim();
            e.Lines.Clear();
            foreach (var w in SrtService.Wrap(joined, Math.Max(20, job.WrapWidth))) e.Lines.Add(w);
        }

        SrtService.Write(target, entries);
        Logger.Info($"{job.FileName}：生成烧录用字幕 {entries.Count} 条");
        return target;
    }

    private static void ui_report_start(JobItem job, int count)
    {
        Logger.Info($"{job.FileName}：待翻译 {count} 行");
    }

    /// <summary>翻译引擎参数是全局配置，直接复用当前设置对象。</summary>
    private AppSettings Snapshot(JobItem job) => _cfg;
}

