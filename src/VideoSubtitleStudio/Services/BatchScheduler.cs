using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

public sealed class BatchScheduler : IDisposable
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".ts", ".flv", ".wmv", ".mpg", ".mpeg", ".3gp"
    };
    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt"
    };

    private readonly RuntimePaths _paths;
    private readonly MediaProbeService _probe;
    private readonly FfmpegRunner _runner;
    private readonly SubtitleService _subtitleService;
    private readonly TranslationCache _translationCache;
    private readonly TranslationService _translationService;
    private readonly AppSettings _settings;
    private readonly SemaphoreSlim _semaphore;
    private CancellationTokenSource _masterCts = new();
    private int _nextId;
    private bool _dispatching;
    private volatile bool _pauseRequested;
    private volatile JobItem? _priorityJob;
    private bool _batchHadWork;
    private bool _batchFinishedNotified;

    public ObservableCollection<JobItem> Jobs { get; } = new();
    public event EventHandler<string>? StatusChanged;

    public bool IsRunning => _dispatching;
    public bool IsPaused => _pauseRequested;

    public BatchScheduler(RuntimePaths paths, AppSettings settings)
    {
        _paths = paths;
        _probe = new MediaProbeService(paths.FfprobePath);
        _runner = new FfmpegRunner(paths.FfmpegPath);
        _subtitleService = new SubtitleService(_runner);
        _translationCache = new TranslationCache(settings.CacheRetentionDays, settings.CacheMaxEntries);
        _translationService = new TranslationService(_translationCache);
        _settings = settings;
        _semaphore = new SemaphoreSlim(Math.Clamp(settings.Concurrency, 1, 4), 4);
    }

    public int EnqueueFiles(IEnumerable<string> filePaths)
    {
        var all = filePaths.Where(File.Exists).ToList();
        var subtitleByBaseName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in all.Where(p => SubtitleExtensions.Contains(Path.GetExtension(p))))
        {
            var key = Path.GetFileNameWithoutExtension(sub);
            subtitleByBaseName[key] = sub;
        }

        var added = 0;
        var existing = new HashSet<string>(Jobs.Select(j => j.FilePath), StringComparer.OrdinalIgnoreCase);
        foreach (var path in all)
        {
            if (!VideoExtensions.Contains(Path.GetExtension(path))) continue;
            if (!existing.Add(path)) continue;
            var job = new JobItem { Id = ++_nextId, FilePath = path };
            if (subtitleByBaseName.TryGetValue(Path.GetFileNameWithoutExtension(path), out var subPath))
            {
                job.SubtitleOverride = new SubtitleOptions
                {
                    Mode = SubtitleMode.ExternalBurn,
                    ExternalPath = subPath
                };
                job.AppendLog($"自动关联同名外挂字幕：{Path.GetFileName(subPath)}");
            }
            job.AppendLog($"已加入队列：{path}");
            Jobs.Add(job);
            added++;
        }
        if (added > 0)
            StatusChanged?.Invoke(this, $"已添加 {added} 个视频");
        return added;
    }

    public int EnqueueFolder(string folder, bool recursive = true)
    {
        if (!Directory.Exists(folder)) return 0;
        var files = Directory.EnumerateFiles(folder, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
        return EnqueueFiles(files);
    }

    public int EnqueueManifest(IEnumerable<JobManifestEntry> entries)
    {
        var list = entries.ToList();
        var added = EnqueueFiles(list.Select(e => e.FilePath));
        if (added == 0) return 0;
        var byPath = new Dictionary<string, JobManifestEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list) byPath[e.FilePath] = e;
        foreach (var job in Jobs)
        {
            if (!byPath.TryGetValue(job.FilePath, out var e)) continue;
            if (e.SettingsOverride is not null) job.SettingsOverride = e.SettingsOverride;
            if (e.SubtitleOverride is not null) job.SubtitleOverride = e.SubtitleOverride;
            if (e.TranslationOverride is not null) job.TranslationOverride = e.TranslationOverride;
            if (e.ManualTranslations is not null) job.ManualTranslations = e.ManualTranslations;
        }
        StatusChanged?.Invoke(this, $"已从清单恢复 {added} 个任务及其配置");
        return added;
    }

    public void Start()
    {
        if (_dispatching) return;
        _pauseRequested = false;
        _batchHadWork = false;
        _batchFinishedNotified = false;
        _masterCts = new CancellationTokenSource();
        _ = DispatchLoopAsync();
        StatusChanged?.Invoke(this, "批量任务已开始");
    }

    public void Pause()
    {
        _pauseRequested = true;
        StatusChanged?.Invoke(this, "已暂停派发新任务，当前运行中的任务将完成");
    }

    public void Resume()
    {
        if (!_pauseRequested) return;
        _pauseRequested = false;
        StatusChanged?.Invoke(this, "已恢复批量任务");
    }

    public void CancelAll()
    {
        _pauseRequested = false;
        CancelCore(_masterCts);
        _masterCts = new CancellationTokenSource();
        StatusChanged?.Invoke(this, "已请求取消全部任务");
    }

    public void CancelJob(JobItem job)
    {
        if (job.Cts is not null) CancelCore(job.Cts);
        else if (!job.IsFinished)
        {
            Ui(() => { job.Stage = JobStage.Cancelled; job.StageNote = "用户取消"; job.FinishedAt = DateTime.Now; });
        }
    }

    public void Retry(JobItem job)
    {
        Ui(() =>
        {
            job.Stage = JobStage.Imported;
            job.Progress = 0;
            job.Speed = string.Empty;
            job.Eta = string.Empty;
            job.ErrorMessage = string.Empty;
            job.StageNote = "等待重试";
            job.FinishedAt = null;
            job.AppendLog("重新加入队列");
        });
        if (!_dispatching) Start();
    }

    /// <summary>只启动这一个任务：排队中的其它任务不会被一起跑</summary>
    public void StartSingle(JobItem job)
    {
        Ui(() =>
        {
            if (job.IsFinished)
            {
                job.Progress = 0;
                job.Speed = string.Empty;
                job.Eta = string.Empty;
                job.ErrorMessage = string.Empty;
                job.FinishedAt = null;
            }
            job.Stage = JobStage.Imported;
            job.IsHeld = false;
            job.StageNote = "已单独启动";
            job.AppendLog("单独启动此任务");
        });
        _priorityJob = job;
        if (!_dispatching) Start();
        StatusChanged?.Invoke(this, $"已单独启动：{job.FileName}");
    }

    /// <summary>挂起/恢复排队中的任务（不参与派发）</summary>
    public void ToggleHold(JobItem job)
    {
        var held = !job.IsHeld;
        Ui(() =>
        {
            job.IsHeld = held;
            job.StageNote = held ? "已挂起，不参与派发" : "已恢复排队";
            job.AppendLog(held ? "挂起此任务" : "恢复此任务");
        });
        if (!held && _priorityJob is null) _priorityJob = job;
        StatusChanged?.Invoke(this, $"{(held ? "已挂起" : "已恢复")}：{job.FileName}");
    }

    public void RetryFailed()
    {
        foreach (var job in Jobs.Where(j => j.IsFailed).ToList()) Retry(job);
    }

    public void Remove(JobItem job)
    {
        if (job.IsActive) CancelJob(job);
        Ui(() => Jobs.Remove(job));
    }

    public void ClearCompleted()
    {
        foreach (var job in Jobs.Where(j => j.IsFinished).ToList()) Jobs.Remove(job);
    }

    public void UpdateConcurrency(int value)
    {
        var capped = Math.Clamp(value, 1, 4);
        var diff = capped - _semaphore.CurrentCount;
        if (diff > 0)
        {
            try { _semaphore.Release(diff); } catch (SemaphoreFullException) { }
        }
        else if (diff < 0)
        {
            for (var i = 0; i < -diff; i++)
            {
                if (!_semaphore.Wait(0)) break;
            }
        }
    }

    public Task<byte[]?> CapturePreviewAsync(string sourcePath, MediaInfo mediaInfo, SubtitleOptions options, double atSeconds, CancellationToken ct)
        => _subtitleService.CapturePreviewAsync(sourcePath, mediaInfo, options, atSeconds, _runner, ct);

    public int TranslationCacheCount => _translationCache.Count();
    public void ClearTranslationCache() => _translationCache.Clear();

    private static void CancelCore(CancellationTokenSource cts)
    {
        try { if (!cts.IsCancellationRequested) cts.Cancel(); } catch { /* 已释放 */ }
    }

    private async Task DispatchLoopAsync()
    {
        _dispatching = true;
        try
        {
            while (!_masterCts.IsCancellationRequested)
            {
                if (_pauseRequested)
                {
                    await Task.Delay(150);
                    continue;
                }

                await _semaphore.WaitAsync(_masterCts.Token);
                JobItem? next = null;
                Ui(() =>
                {
                    // 单任务启动优先；挂起的任务不参与派发
                    var priority = _priorityJob;
                    next = priority is { Stage: JobStage.Imported }
                        ? priority
                        : Jobs.FirstOrDefault(j => j.Stage == JobStage.Imported && !j.IsHeld);
                    if (next is not null && ReferenceEquals(next, priority)) _priorityJob = null;
                });
                if (next is null)
                {
                    _semaphore.Release();
                    if (UiFunc(() => Jobs.Count > 0 && Jobs.All(j => j.IsFinished)))
                        await TryRunBatchCompletedActionsAsync();
                    await Task.Delay(150);
                    continue;
                }

                Ui(() => { next.Stage = JobStage.Probing; next.StageNote = "探测媒体信息"; next.ErrorMessage = string.Empty; next.StartedAt = DateTime.Now; });
                _batchHadWork = true;
                _ = ExecuteJobAsync(next);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        finally
        {
            _dispatching = false;
        }
    }

    private async Task ExecuteJobAsync(JobItem job)
    {
        var settings = job.SettingsOverride ?? _settings;
        // 任务级设置优先：单任务可独立指定字幕方案与翻译策略
        var options = job.SubtitleOverride ?? settings.Subtitle ?? _settings.Subtitle;
        var translationSettings = settings.Translation ?? _settings.Translation;
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(_masterCts.Token);
        Ui(() => job.Cts = jobCts);
        var ct = jobCts.Token;
        TempWorkspace? ws = null;

        try
        {
            Ui(() => { job.Stage = JobStage.Probing; job.StageNote = "探测媒体信息"; });
            var info = await _probe.ProbeAsync(job.FilePath, ct);
            Ui(() => { job.MediaInfo = info; job.AppendLog($"探测完成：{info.Width}×{info.Height} · {info.VideoCodec} · 字幕 {info.SubtitleTracks.Count} 条"); });

            var translation = job.TranslationOverride ?? translationSettings.Default;
            SubtitlePlan? plan = null;
            if (options.Mode != SubtitleMode.None || translation.Enabled)
            {
                Ui(() => { job.Stage = JobStage.Subtitles; job.StageNote = translation.Enabled ? "准备字幕与翻译" : "处理字幕"; });
                ws = new TempWorkspace(job.FilePath);
                var outputExt = settings.OutputFormat == OutputFormat.Remux
                    ? Path.GetExtension(job.FilePath)
                    : settings.OutputFormat is OutputFormat.MkvH264 or OutputFormat.MkvH265 ? ".mkv" : ".mp4";
                var isMp4Like = outputExt.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                                outputExt.Equals(".mov", StringComparison.OrdinalIgnoreCase);

                if (translation.Enabled)
                {
                    if (options.Mode == SubtitleMode.ExtractEmbedded)
                        throw new InvalidOperationException("「仅提取字幕」与翻译互斥，请选择硬压制或软封装后再翻译");

                    var provider = translationSettings.FindProvider(translation.ProviderId)
                                   ?? translationSettings.Providers.FirstOrDefault();
                    if (provider is null)
                        throw new InvalidOperationException("未配置翻译引擎，请先打开「翻译设置」添加 Ollama 或云端接口");

                    var providerChain = new List<TranslationProviderConfig> { provider };
                    if (translation.AutoFallback)
                    {
                        providerChain.AddRange(translationSettings.Providers
                            .Where(p => p.Enabled && !string.Equals(p.Id, provider.Id, StringComparison.OrdinalIgnoreCase)));
                    }

                    SubtitleDocument sourceDoc;
                    if (options.Mode is SubtitleMode.ExternalBurn or SubtitleMode.ExternalSoft)
                    {
                        var subPath = SubtitleService.ResolveEffectiveExternalPath(options);
                        sourceDoc = SubtitleParser.Load(subPath).Document;
                        Ui(() => job.AppendLog($"翻译源：外挂字幕 {Path.GetFileName(subPath)}（{sourceDoc.Cues.Count} 条）"));
                    }
                    else if (options.Mode == SubtitleMode.EmbeddedBurn)
                    {
                        SubtitleService.ValidateEmbeddedTrack(job, options, requireText: true);
                        var extractArgs = new[]
                        {
                            "-i", ws.InputPath, "-map", $"0:s:{options.EmbeddedTrackIndex}",
                            "-c:s", "srt", ws.EmbeddedSrtPath
                        };
                        var extractResult = await _runner.RunAsync(extractArgs, 0, null, ct, ws.Path);
                        if (!extractResult.Success)
                            throw new InvalidOperationException(MediaProbeService.ClassifyError(extractResult.ErrorText, "提取内嵌字幕用于翻译失败"));
                        sourceDoc = SubtitleParser.Load(ws.EmbeddedSrtPath).Document;
                        Ui(() => job.AppendLog($"翻译源：内嵌字幕轨 #{options.EmbeddedTrackIndex + 1}（{sourceDoc.Cues.Count} 条）"));
                    }
                    else
                    {
                        throw new InvalidOperationException("已开启字幕翻译，但未指定字幕来源；请在「字幕设置」中选择内嵌字幕直压或外挂字幕");
                    }

                    Ui(() => { job.Stage = JobStage.Translating; job.StageNote = $"翻译中 · {provider.Name}"; });

                    if (Math.Abs(options.OffsetSeconds) >= 0.001)
                    {
                        sourceDoc.Shift(options.OffsetSeconds);
                        Ui(() => job.AppendLog($"字幕时间轴偏移 {options.OffsetSeconds:+0.###;-0.###}s → 待翻译 {sourceDoc.Cues.Count} 条"));
                    }

                    var tr = await _translationService.TranslateWithFallbackAsync(sourceDoc, translation, providerChain,
                        s => Ui(() => job.AppendLog(s)),
                        p => Ui(() => job.Progress = p * 0.6), ct);
                    foreach (var (idx, edited) in job.ManualTranslations)
                        if (idx >= 0 && idx < tr.Translated.Count) tr.Translated[idx].Text = edited;
                    // 人工校对后可能再次超出排版限制，这里重新断行
                    TranslationService.ApplyLineLimits(tr, translation);
                    Ui(() =>
                    {
                        job.TranslationResult = tr;
                        job.Progress = 60;
                        job.Stage = JobStage.Subtitles;
                        job.StageNote = "生成译文压制文件";
                    });

                    var finalDoc = TranslationService.ApplyBilingual(sourceDoc, tr, translation);
                    finalDoc.PlayResX = info.Width > 0 ? info.Width : 1920;
                    finalDoc.PlayResY = info.Height > 0 ? info.Height : 1080;
                    var style = options.Style.Clone();
                    style.FontSize = Math.Max(8, (int)Math.Round(style.FontSize * finalDoc.PlayResY / 1080.0));
                    var utf8 = new UTF8Encoding(false);
                    await File.WriteAllTextAsync(ws.TranslatedAssPath, finalDoc.ToAss(style), utf8, ct);
                    await File.WriteAllTextAsync(ws.TranslatedSrtPath, finalDoc.ToSrt(), utf8, ct);

                    var soft = options.Mode == SubtitleMode.ExternalSoft;
                    plan = new SubtitlePlan
                    {
                        Mode = soft ? SubtitleMode.ExternalSoft : SubtitleMode.ExternalBurn,
                        ExternalInputPath = soft && isMp4Like ? ws.TranslatedSrtPath : ws.TranslatedAssPath,
                        ExternalUseAss = !(soft && isMp4Like),
                        ForceStyle = options.Style.ToForceStyleString(),
                        LanguageTag = translation.TargetLanguage
                    };
                    Ui(() => job.AppendLog($"译文已生成：{finalDoc.Cues.Count} 条，{(translation.Bilingual ? "双语" : "单语")}字幕，压制方式 {(soft ? "软封装" : "硬压制")}"));
                }
                else
                {
                    if (options.Mode is SubtitleMode.EmbeddedBurn or SubtitleMode.ExtractEmbedded)
                    {
                        SubtitleService.ValidateEmbeddedTrack(job, options, requireText: options.Mode == SubtitleMode.ExtractEmbedded);
                        var track = info.SubtitleTracks[options.EmbeddedTrackIndex];
                        Ui(() => job.AppendLog($"选用内嵌字幕轨 #{options.EmbeddedTrackIndex + 1}：{track.LanguageOrTitle}{(track.IsText ? "文本" : "位图")}"));
                    }

                    string? externalPath = null;
                    if (options.Mode is SubtitleMode.ExternalBurn or SubtitleMode.ExternalSoft)
                    {
                        externalPath = await _subtitleService.PrepareExternalAsync(
                            options, info, ws, generateSrt: isMp4Like,
                            s => Ui(() => job.AppendLog(s)), ct);
                    }

                    string? extractedPath = null;
                    if (options.Mode == SubtitleMode.ExtractEmbedded)
                    {
                        extractedPath = SubtitleService.ResolveExtractPath(job, options, settings);
                        extractedPath = await _subtitleService.ExtractEmbeddedAsync(
                            options, ws, extractedPath, s => Ui(() => job.AppendLog(s)), ct);
                        if (string.IsNullOrEmpty(extractedPath))
                        {
                            Ui(() =>
                            {
                                job.Stage = JobStage.Cancelled;
                                job.StageNote = "字幕文件已存在（跳过策略）";
                                job.FinishedAt = DateTime.Now;
                            });
                            return;
                        }
                        Ui(() =>
                        {
                            job.Stage = JobStage.Completed;
                            job.Progress = 100;
                            job.StageNote = "字幕已提取";
                            job.OutputPath = extractedPath;
                            job.FinishedAt = DateTime.Now;
                            job.AppendLog($"字幕提取完成：{extractedPath}");
                        });
                        StatusChanged?.Invoke(this, $"字幕已提取：{job.FileName}");
                        return;
                    }

                    plan = SubtitleService.ResolvePlan(job, options, externalPath, !isMp4Like, extractedPath);
                }
            }

            Ui(() => { job.Stage = JobStage.Encoding; job.StageNote = "准备输出"; });
            var outputPath = ConversionService.ResolveOutputPath(job, settings);
            if (string.IsNullOrEmpty(outputPath))
            {
                Ui(() =>
                {
                    job.Stage = JobStage.Cancelled;
                    job.StageNote = "输出文件已存在（跳过策略）";
                    job.FinishedAt = DateTime.Now;
                    job.AppendLog("按冲突策略跳过现有输出文件");
                });
                return;
            }

            Ui(() => job.OutputPath = outputPath);

            var effectiveDuration = ConversionService.EffectiveDuration(job, settings);
            if (settings.TrimStartSeconds > 0 || settings.TrimEndSeconds > 0)
            {
                var endText = settings.TrimEndSeconds > 0 ? $"{settings.TrimEndSeconds:0.##}s" : "结尾";
                Ui(() => job.AppendLog($"片段裁剪：{settings.TrimStartSeconds:0.##}s → {endText}（输出时长约 {effectiveDuration:0.#}s）"));
            }

            if (settings.OutputFormat == OutputFormat.Remux)
            {
                var args = ConversionService.BuildArguments(job, settings, outputPath,
                    s => Ui(() => job.AppendLog(s)), workspace: ws, plan: plan);
                Ui(() => { job.StageNote = "无损重封装"; job.AppendLog("执行无损重封装"); });
                var result = await _runner.RunAsync(args, effectiveDuration,
                    (p, speed, eta) => Ui(() => { job.Progress = p; job.Speed = speed; job.Eta = eta; }),
                    ct, ws?.Path);
                if (!result.Success)
                {
                    job.AppendLog(result.ErrorText);
                    throw new InvalidOperationException(MediaProbeService.ClassifyError(result.ErrorText, "重封装失败"));
                }
            }
            else
            {
                var candidates = ConversionService.GetEncoderCandidates(settings);
                var twoPass = settings.QualityMode == QualityMode.TargetSize;
                if (twoPass)
                {
                    var kbps = ConversionService.ComputeVideoBitrateKbps(settings, job);
                    Ui(() => job.AppendLog($"目标体积 {settings.TargetSizeMb} MB → 视频码率 {kbps} kbps（两遍编码，使用软件编码器）"));
                }
                RunResult? lastResult = null;
                for (var i = 0; i < candidates.Count; i++)
                {
                    var encoder = candidates[i];
                    string? passLog = null;
                    var progressBase = 0.0;
                    try
                    {
                        if (twoPass)
                        {
                            passLog = Path.Combine(Path.GetTempPath(), "vss-pass-" + Guid.NewGuid().ToString("N"));
                            var pass1Args = ConversionService.BuildArguments(job, settings, outputPath,
                                s => Ui(() => job.AppendLog(s)), encoder, ws, plan, pass: 1, passLogPath: passLog);
                            Ui(() =>
                            {
                                job.StageNote = $"两遍编码 1/2 · {encoder}";
                                job.Progress = 0;
                                job.AppendLog($"开始第一遍码率分析：{encoder}");
                            });
                            var pass1Result = await _runner.RunAsync(pass1Args, effectiveDuration,
                                (p, speed, eta) => Ui(() => { job.Progress = p * 0.45; job.Speed = speed; job.Eta = eta; }),
                                ct, ws?.Path);
                            if (!pass1Result.Success)
                            {
                                job.AppendLog(pass1Result.ErrorText);
                                if (i == candidates.Count - 1)
                                    throw new InvalidOperationException(MediaProbeService.ClassifyError(pass1Result.ErrorText, "两遍编码第一遍分析失败"));
                                Ui(() => job.AppendLog($"编码器 {encoder} 不可用，尝试回退到 {candidates[i + 1]}"));
                                continue;
                            }
                            progressBase = 45;
                        }

                        var args = ConversionService.BuildArguments(job, settings, outputPath,
                            s => Ui(() => job.AppendLog(s)), encoder, ws, plan,
                            pass: twoPass ? 2 : 0, passLogPath: passLog);
                        var offset = progressBase;
                        Ui(() =>
                        {
                            job.StageNote = (twoPass ? "两遍编码 2/2 · " : "压制中 · ") + encoder;
                            if (!twoPass) job.Progress = 0;
                            job.AppendLog($"开始编码：{encoder}");
                        });
                        lastResult = await _runner.RunAsync(args, effectiveDuration,
                            (p, speed, eta) => Ui(() =>
                            {
                                job.Progress = offset + p * (100 - offset) / 100;
                                job.Speed = speed;
                                job.Eta = eta;
                            }),
                            ct, ws?.Path);
                        if (lastResult.Success) break;

                        job.AppendLog(lastResult.ErrorText);
                        if (i == candidates.Count - 1)
                            throw new InvalidOperationException(MediaProbeService.ClassifyError(lastResult.ErrorText, "视频编码失败"));
                        Ui(() => job.AppendLog($"编码器 {encoder} 不可用，尝试回退到 {candidates[i + 1]}"));
                    }
                    finally
                    {
                        CleanupPassLog(passLog);
                    }
                }
            }

            Ui(() =>
            {
                job.Stage = JobStage.Completed;
                job.Progress = 100;
                job.StageNote = "已完成";
                job.FinishedAt = DateTime.Now;
                job.AppendLog($"输出完成：{outputPath}");
            });
            StatusChanged?.Invoke(this, $"完成：{job.FileName}");
            if (settings.RevealEachOutput) CompletionNotifier.SelectInFolder(outputPath);
        }
        catch (OperationCanceledException)
        {
            Ui(() =>
            {
                job.Stage = JobStage.Cancelled;
                job.StageNote = "已取消";
                job.FinishedAt = DateTime.Now;
                job.AppendLog("任务已取消");
            });
        }
        catch (Exception ex)
        {
            Ui(() =>
            {
                job.Stage = JobStage.Failed;
                job.ErrorMessage = ex.Message;
                job.StageNote = "失败";
                job.FinishedAt = DateTime.Now;
                job.AppendLog($"失败：{ex.Message}");
            });
            StatusChanged?.Invoke(this, $"失败：{job.FileName} - {ex.Message}");
        }
        finally
        {
            ws?.Dispose();
            Ui(() => job.Cts = null);
            _semaphore.Release();
        }
    }

    private static void CleanupPassLog(string? passLog)
    {
        if (string.IsNullOrEmpty(passLog)) return;
        try
        {
            var dir = Path.GetDirectoryName(passLog);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, Path.GetFileName(passLog) + "*"))
            {
                try { File.Delete(file); } catch { /* 忽略占用 */ }
            }
        }
        catch
        {
            // 清理失败不影响任务结果
        }
    }

    /// <summary>整批任务结束后的动作：打开目录 / 桌面提示 / webhook。每批只执行一次。</summary>
    private async Task TryRunBatchCompletedActionsAsync()
    {
        if (!_batchHadWork || _batchFinishedNotified) return;
        _batchFinishedNotified = true;

        var settings = _settings;
        var jobs = UiFunc(() => Jobs.ToList()) ?? new List<JobItem>();
        var completed = jobs.Count(j => j.Stage == JobStage.Completed);
        var failed = jobs.Count(j => j.Stage == JobStage.Failed);
        var cancelled = jobs.Count(j => j.Stage == JobStage.Cancelled);
        var summary = $"成功 {completed} · 失败 {failed} · 跳过 {cancelled}";
        StatusChanged?.Invoke(this, $"批量任务结束：{summary}");

        if (settings.OpenOutputFolderOnFinish)
        {
            var folder = string.IsNullOrWhiteSpace(settings.OutputDirectory)
                ? jobs.FirstOrDefault(j => j.Stage == JobStage.Completed)?.OutputPath
                : settings.OutputDirectory;
            CompletionNotifier.OpenFolder(folder);
        }

        if (settings.NotifyOnFinish) CompletionNotifier.ShowToast("批量任务完成", summary);

        if (settings.WebhookEnabled && !string.IsNullOrWhiteSpace(settings.WebhookUrl))
        {
            var payload = new
            {
                total = jobs.Count,
                completed,
                failed,
                cancelled,
                outputs = jobs.Select(j => new { file = j.FilePath, output = j.OutputPath, stage = j.Stage.ToString() }).ToList()
            };
            var ok = await CompletionNotifier.PostWebhookAsync(settings, "batch.completed", payload);
            StatusChanged?.Invoke(this, ok ? "webhook 通知已发送" : "webhook 通知失败（详见日志）");
        }
    }

    private static T? UiFunc<T>(Func<T?> func)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) return func();
        return dispatcher.Invoke(func);
    }

    private static void Ui(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }

    public void Dispose()
    {
        CancelAll();
        _translationCache.Dispose();
        _semaphore.Dispose();
        _masterCts.Dispose();
    }
}
