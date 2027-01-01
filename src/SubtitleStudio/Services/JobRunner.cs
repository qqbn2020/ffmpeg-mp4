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
            if (job.BurnSubtitle || job.TranslateSubtitle)
            {
                string? sourceFile = null;
                string sourceLang = "";
                string sourceLabel = "";

                if (job.HasExternalSubtitle)
                {
                    ui(() => { job.Status = JobStatus.Extracting; job.Message = "读取本地字幕…"; });
                    if (!File.Exists(job.ExternalSubtitlePath))
                    {
                        ui(() => job.SubHint = "本地字幕文件不存在");
                        Logger.Warn($"{job.FileName}：指定的本地字幕不存在：{job.ExternalSubtitlePath}");
                    }
                    else
                    {
                        var extSrt = await _srt.EnsureSrtAsync(job.ExternalSubtitlePath, temp, ct).ConfigureAwait(false);
                        if (extSrt == null)
                        {
                            ui(() => job.SubHint = "本地字幕无法读取（格式不支持或已损坏）");
                            Logger.Warn($"{job.FileName}：本地字幕无法转换：{job.ExternalSubtitlePath}");
                        }
                        else
                        {
                            sourceFile = extSrt;
                            sourceLang = SrtService.DetectLanguageFromFile(job.ExternalSubtitlePath);
                            if (sourceLang.Length == 0)
                                sourceLang = SrtService.DetectLanguageFromText(
                                    await File.ReadAllTextAsync(extSrt, ct).ConfigureAwait(false));
                            sourceLabel = Path.GetFileName(job.ExternalSubtitlePath);
                            Logger.Info($"{job.FileName}：使用本地字幕 {sourceLabel}（识别语言：" +
                                        (sourceLang.Length > 0 ? LanguageCatalog.Display(sourceLang) : "未识别") + "）");
                        }
                    }
                }
                else if (media.Subtitles.Count > 0)
                {
                    ui(() => { job.Status = JobStatus.Extracting; job.Message = "提取字幕轨…"; });
                    var files = await _srt.ExtractAsync(job.FilePath, temp, media.Subtitles, ct).ConfigureAwait(false);
                    var (track, file, _) = _srt.PickSource(media.Subtitles, files, job.SubTrackIndex);

                    if (track == null)
                    {
                        ui(() => job.SubHint = "未找到可用字幕轨");
                        Logger.Warn($"{job.FileName}：没有可导出的字幕轨");
                    }
                    else
                    {
                        sourceFile = file;
                        sourceLang = LanguageCatalog.FromTrack(track);
                        sourceLabel = track.Display;
                    }
                }
                else
                {
                    ui(() => job.SubHint = "无字幕轨");
                }

                if (sourceFile != null)
                {
                    var targetLang = job.EffTargetLanguage;
                    var mode = DescribeMode(job, sourceLang, targetLang);
                    ui(() => job.SubHint = $"{sourceLabel} → {mode}");
                    Logger.Info($"{job.FileName}：字幕 {sourceLabel} → {mode}");

                    var target = Path.Combine(temp,
                        Path.GetFileNameWithoutExtension(job.FileName) + "." + LanguageCatalog.Normalize(targetLang).ToLowerInvariant() + ".ass");
                    srt = await BuildTargetSrtAsync(job, sourceLang, sourceFile, targetLang, target, ui, ct).ConfigureAwait(false);
                }
            }

            // ---------- 4. 压制 ----------
            ui(() => { job.Status = JobStatus.Encoding; job.Message = "压制中…"; job.Progress = 0; });

            var code = await _encode.RunAsync(job, media, srt, output, new ProgressAction<EncodeProgress>(p =>
            {
                ui(() =>
                {
                    job.Progress = p.Ratio * 100;
                    job.SpeedText = string.IsNullOrEmpty(p.Speed) ? "" : p.Speed;
                    var clipSeconds = media.DurationSec;
                    if (TimeSpan.TryParse(job.ClipDuration, System.Globalization.CultureInfo.InvariantCulture, out var clipTs))
                        clipSeconds = clipTs.TotalSeconds;
                    else if (double.TryParse(job.ClipDuration, System.Globalization.NumberStyles.Float,
                                 System.Globalization.CultureInfo.InvariantCulture, out var clipSec))
                        clipSeconds = clipSec;
                    var remain = clipSeconds * (1 - p.Ratio);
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

    /// <summary>卡片/抽屉上那句「源 → 做了什么」的说明。</summary>
    private string DescribeMode(JobItem job, string sourceLang, string targetLang)
    {
        var targetName = LanguageCatalog.Display(targetLang);
        if (LanguageCatalog.Same(sourceLang, targetLang))
            return $"已是{targetName}，无需翻译";

        if (sourceLang == "zh-Hant" && targetLang == "zh-Hans" && _cfg.ZhMode != "ai")
            return "繁→简(" + (_cfg.ZhMode switch { "opencc" => "OpenCC", _ => "内置词典" }) + ")";

        if (!job.TranslateSubtitle)
            return "原样烧录（未开启翻译）";

        return $"AI 翻译 → {targetName}";
    }

    /// <summary>把源字幕整理成要烧录的 ASS（带字体/颜色/双语顺序）。</summary>
    private async Task<string?> BuildTargetSrtAsync(JobItem job, string sourceLang, string sourceFile,
        string targetLang, string target, Action<Action> ui, CancellationToken ct)
    {
        var entries = SrtService.Parse(sourceFile);
        if (entries.Count == 0)
        {
            Logger.Warn("字幕解析后为空，将不烧录字幕");
            return null;
        }

        SrtService.Shift(entries, job.SubOffsetSec);

        // 记录原文（双语字幕的第二行、以及判断译文是否真的变了）
        var originals = entries.Select(e => string.Join(" ", e.Lines.Select(x => x.Trim())).Trim()).ToList();

        bool same = LanguageCatalog.Same(sourceLang, targetLang);
        bool localZh = sourceLang == "zh-Hant" && targetLang == "zh-Hans" && _cfg.ZhMode != "ai";

        if (same)
        {
            Logger.Info($"{job.FileName}：源字幕已是 {LanguageCatalog.Display(targetLang)}，跳过翻译");
            ui(() => job.SubHint = "已是目标语言，无需翻译");
        }
        else if (localZh)
        {
            // 繁→简：内置词典零依赖、毫秒级、绝不改行数；显式选 OpenCC 就先试它。
            bool done = false;
            if (_cfg.ZhMode == "opencc")
            {
                var t2s = Path.ChangeExtension(sourceFile, ".t2s.srt");
                done = await _srt.OpenccAsync(sourceFile, t2s, ct).ConfigureAwait(false);
                if (done)
                {
                    entries = SrtService.Parse(t2s);
                    Logger.Ok("OpenCC 繁转简完成");
                }
                else Logger.Warn("OpenCC 不可用，自动改用内置繁简词典");
            }
            if (!done && ZhConvert.Available)
            {
                int diff = 0;
                foreach (var e in entries)
                    for (int i = 0; i < e.Lines.Count; i++)
                    {
                        var c = ZhConvert.ToSimple(e.Lines[i]);
                        diff += ZhConvert.DiffCount(e.Lines[i], c);
                        e.Lines[i] = c;
                    }
                Logger.Ok($"内置繁简词典转换完成，共改动 {diff} 个字符");
            }
            else if (!done)
            {
                Logger.Warn("本地繁转简不可用，改由大模型转简体");
                localZh = false;
            }
        }

        bool needAi = !same && !localZh && job.TranslateSubtitle;
        if (needAi)
        {
            ui(() => { job.Status = JobStatus.Translating; job.Message = "AI 翻译字幕中…"; });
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

            var translated = await Translator.TranslateLinesAsync(texts, Snapshot(job), job, prog, ct, targetLang).ConfigureAwait(false);

            for (int k = 0; k < map.Count; k++)
            {
                var (e, l) = map[k];
                entries[e].Lines[l] = translated[k];
            }
            Logger.Info($"{job.FileName}：翻译完成 {translated.Count} 行，缓存命中 {Translator.CacheHits} 次");
        }

        // 译文与原文完全一致（比如外语片名没变）就不做双语，避免上下两行重复
        var primaryTexts = entries.Select(e => string.Join(" ", e.Lines.Select(x => x.Trim())).Trim()).ToList();
        bool bilingual = job.Bilingual && primaryTexts.Count == originals.Count
                         && primaryTexts.Where((t, i) => t != originals[i]).Any();

        int wrap = Math.Max(20, job.WrapWidth);
        var assLines = new List<SrtService.AssLine>(entries.Count);

        for (int i = 0; i < entries.Count; i++)
        {
            var primary = SrtService.Wrap(primaryTexts[i], wrap);
            if (!bilingual)
            {
                assLines.Add(new SrtService.AssLine { Start = entries[i].Start, End = entries[i].End, Top = primary });
                continue;
            }

            var secondary = SrtService.Wrap(originals[i], wrap);
            bool targetOnTop = job.BilingualTop != "secondary";
            assLines.Add(new SrtService.AssLine
            {
                Start = entries[i].Start,
                End = entries[i].End,
                Top = targetOnTop ? primary : secondary,
                Bottom = targetOnTop ? secondary : primary,
            });
        }

        var style = AssStyle.From(job);
        SrtService.WriteAss(target, assLines, style, bilingual);
        Logger.Info($"{job.FileName}：生成烧录用字幕 {entries.Count} 条" + (bilingual ? "（双语）" : ""));
        return target;
    }

    private static void ui_report_start(JobItem job, int count)
    {
        Logger.Info($"{job.FileName}：待翻译 {count} 行");
    }

    /// <summary>翻译引擎参数是全局配置，直接复用当前设置对象。</summary>
    private AppSettings Snapshot(JobItem job) => _cfg;
}

