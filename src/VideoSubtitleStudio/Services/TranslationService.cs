using System.Globalization;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio.Services;

public sealed class TranslationService
{
    private readonly TranslationCache _cache;

    public TranslationService(TranslationCache cache) => _cache = cache;

    public static string BuildSystemPrompt(TranslationOptions options)
    {
        var sb = new StringBuilder();
        var src = LanguageName(options.SourceLanguage);
        var dst = LanguageName(options.TargetLanguage);
        sb.AppendLine($"你是专业字幕翻译引擎。请把字幕逐条从{src}翻译成{dst}。");
        sb.AppendLine("严格要求：");
        sb.AppendLine("1. 只输出一个合法 JSON 对象：{\"items\":[{\"id\":整数,\"text\":\"译文\"},...]}，禁止输出解释、Markdown 或时间码。");
        sb.AppendLine("2. id 与条数必须与输入完全一致，不得新增、删除、合并、拆分或重排条目。");
        sb.AppendLine("3. 保留原文中的 \\N 换行标记；不要输出字幕样式标签或序号。");
        sb.AppendLine("4. 译文应适合屏幕阅读，简洁自然，单条长度一般不超过原文两倍。");
        if (!string.IsNullOrWhiteSpace(options.Glossary))
        {
            sb.AppendLine("5. 术语表（必须严格遵循）：");
            sb.AppendLine(options.Glossary.Trim());
        }
        if (!string.IsNullOrWhiteSpace(options.StylePrompt))
        {
            sb.AppendLine("6. 翻译风格：" + options.StylePrompt.Trim());
        }
        return sb.ToString();
    }

    public static string BuildUserPrompt(
        IReadOnlyList<SubtitleCue> batch, SubtitleDocument fullDoc, TranslationOptions options)
    {
        var context = Math.Clamp(options.ContextCues, 0, 5);
        var sb = new StringBuilder();
        var firstIndex = batch[0].Index;
        var lastIndex = batch[^1].Index;

        if (context > 0)
        {
            var before = fullDoc.Cues.Where(c => c.Index < firstIndex).TakeLast(context).ToList();
            if (before.Count > 0)
            {
                sb.AppendLine("上文（仅供参考，不要翻译）：");
                foreach (var c in before) sb.AppendLine($"[{c.Index}] {c.Text.Replace("\n", "\\N")}");
                sb.AppendLine();
            }
        }

        sb.AppendLine("需要翻译的字幕（JSON 数组，请逐条返回对应 id 的译文）：");
        sb.AppendLine(JsonSerializer.Serialize(batch.Select(c => new { id = c.Index, text = c.Text.Replace("\n", "\\N") })));

        if (context > 0)
        {
            var after = fullDoc.Cues.Where(c => c.Index > lastIndex).Take(context).ToList();
            if (after.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("下文（仅供参考，不要翻译）：");
                foreach (var c in after) sb.AppendLine($"[{c.Index}] {c.Text.Replace("\n", "\\N")}");
            }
        }
        return sb.ToString();
    }

    public static Dictionary<int, string> ParseResponse(string raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstBreak = text.IndexOf('\n');
            if (firstBreak >= 0) text = text[(firstBreak + 1)..];
            var fenceEnd = text.LastIndexOf("```", StringComparison.Ordinal);
            if (fenceEnd >= 0) text = text[..fenceEnd];
            text = text.Trim();
        }

        var objStart = text.IndexOf('{');
        var objEnd = text.LastIndexOf('}');
        var arrStart = text.IndexOf('[');
        var arrEnd = text.LastIndexOf(']');
        string candidate;
        if (objStart >= 0 && objEnd > objStart && (arrStart < 0 || objStart < arrStart))
            candidate = text[objStart..(objEnd + 1)];
        else if (arrStart >= 0 && arrEnd > arrStart)
            candidate = text[arrStart..(arrEnd + 1)];
        else
            candidate = text;

        using var doc = JsonDocument.Parse(candidate, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });

        JsonElement items;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
            items = doc.RootElement;
        else if (!doc.RootElement.TryGetProperty("items", out items) &&
                 !doc.RootElement.TryGetProperty("translations", out items))
            throw new InvalidOperationException("模型返回 JSON 中未找到 items 数组");

        var result = new Dictionary<int, string>();
        if (items.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!TryGetInt(item, out var id)) continue;
            var translated = TryGetText(item);
            if (!string.IsNullOrWhiteSpace(translated)) result[id] = CleanTranslated(translated);
        }
        return result;
    }

    private static bool TryGetInt(JsonElement obj, out int id)
    {
        id = 0;
        foreach (var name in new[] { "id", "index", "line" })
            if (obj.TryGetProperty(name, out var v) &&
                (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out id) ||
                 v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out id)))
                return true;
        return false;
    }

    private static string TryGetText(JsonElement obj)
    {
        foreach (var name in new[] { "text", "translation", "translated", "content" })
            if (obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static string CleanTranslated(string text)
    {
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (s.StartsWith('"') && s.EndsWith('"') && s.Length >= 2) s = s[1..^1].Trim();
        s = s.Replace("\\N", "\n").Replace("\\n", "\n");
        return s;
    }

    public async Task<TranslationResult> TranslateAsync(
        SubtitleDocument document,
        TranslationOptions options,
        TranslationProviderConfig provider,
        Action<string> log,
        Action<double>? onProgress,
        CancellationToken ct)
    {
        if (!provider.Enabled)
            throw new InvalidOperationException($"翻译引擎「{provider.Name}」已禁用，请在翻译设置中启用");
        if (string.IsNullOrWhiteSpace(provider.Model))
            throw new InvalidOperationException($"翻译引擎「{provider.Name}」未配置模型名称");

        var result = new TranslationResult
        {
            Original = document.Cues.ToList(),
            ProviderName = $"{provider.Name} · {provider.Model}"
        };
        var size = Math.Clamp(options.BatchSize, 5, 60);
        var batches = document.Cues.Chunk(size).ToArray();
        var translatedByIndex = new string[document.Cues.Count];
        var systemPrompt = BuildSystemPrompt(options);
        var sameLanguage = LanguageCode(options.SourceLanguage) == LanguageCode(options.TargetLanguage);
        var cacheHits = 0;
        var apiCalls = 0;
        var completedBatches = 0;

        using var providerImpl = TranslationProviderFactory.Create(provider);
        var parallel = Math.Clamp(provider.Concurrency, 1, 8);

        await Parallel.ForEachAsync(
            Enumerable.Range(0, batches.Length),
            new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct },
            async (batchNo, token) =>
            {
                var batch = batches[batchNo];
                var pending = new List<SubtitleCue>();
                var local = new Dictionary<int, string>();

                foreach (var cue in batch)
                {
                    var key = TranslationCache.MakeKey(provider, options, cue.Text);
                    var cached = options.CacheEnabled ? _cache.Get(key) : null;
                    if (!string.IsNullOrEmpty(cached))
                    {
                        local[cue.Index] = cached;
                        Interlocked.Increment(ref cacheHits);
                    }
                    else
                    {
                        pending.Add(cue);
                    }
                }

                if (pending.Count > 0)
                {
                    var attempts = Math.Clamp(options.RetryCount, 0, 4) + 1;
                    var stillPending = pending;
                    for (var attempt = 1; attempt <= attempts && stillPending.Count > 0; attempt++)
                    {
                        Interlocked.Increment(ref apiCalls);
                        var userPrompt = BuildUserPrompt(stillPending, document, options);
                        if (attempt > 1)
                            userPrompt = "上次回复遗漏了部分条目，请务必严格按 id 逐条补齐，只输出 JSON：\n\n" + userPrompt;

                        try
                        {
                            var raw = await providerImpl.TranslateBatchAsync(systemPrompt, userPrompt, token);
                            var parsed = ParseResponse(raw);
                            var nextPending = new List<SubtitleCue>();
                            var valid = new List<(string Key, string Provider, string Model, string Source, string Translated)>();

                            foreach (var cue in stillPending)
                            {
                                if (parsed.TryGetValue(cue.Index, out var translation) &&
                                    IsValidTranslation(cue.Text, translation, sameLanguage))
                                {
                                    local[cue.Index] = translation;
                                    valid.Add((TranslationCache.MakeKey(provider, options, cue.Text),
                                        provider.Type.ToString(), provider.Model, cue.Text, translation));
                                }
                                else
                                {
                                    nextPending.Add(cue);
                                }
                            }

                            if (valid.Count > 0 && options.CacheEnabled)
                                _cache.SetMany(valid);

                            stillPending = nextPending;
                            if (stillPending.Count == 0 || attempt == attempts)
                            {
                                log($"翻译批次 {batchNo + 1}/{batches.Length}：{pending.Count} 条，成功 {pending.Count - stillPending.Count} 条" +
                                    (stillPending.Count > 0 ? $"，{stillPending.Count} 条保留原文" : ""));
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                        catch (Exception ex) when (ex is TranslationHttpException or HttpRequestException or TaskCanceledException or SocketException)
                        {
                            var msg = $"翻译引擎「{provider.Name}」连接或认证失败：{MediaProbeService.ClassifyError(ex.Message, "无法连接服务")}";
                            log(msg);
                            throw new InvalidOperationException(msg, ex);
                        }
                        catch (Exception ex)
                        {
                            if (attempt == attempts)
                            {
                                var msg = $"翻译批次 {batchNo + 1} 失败（{MediaProbeService.ClassifyError(ex.Message, "模型调用异常")}），{stillPending.Count} 条保留原文";
                                log(msg);
                                lock (result.Warnings) result.Warnings.Add(msg);
                            }
                            else
                            {
                                await Task.Delay(400 * attempt, token);
                            }
                        }
                    }

                    if (stillPending.Count > 0)
                    {
                        var msg = $"批次 {batchNo + 1} 有 {stillPending.Count} 条译文未通过校验（漏条/空译文/超长/未翻译），已保留原文";
                        lock (result.Warnings) result.Warnings.Add(msg);
                    }
                }
                else
                {
                    log($"翻译批次 {batchNo + 1}/{batches.Length}：全部命中缓存");
                }

                foreach (var cue in batch)
                    translatedByIndex[cue.Index - 1] = local.TryGetValue(cue.Index, out var t) ? t : cue.Text;

                var done = Interlocked.Increment(ref completedBatches);
                onProgress?.Invoke(done * 100.0 / batches.Length);
            });

        result.Translated = document.Cues.Select((c, i) => new SubtitleCue
        {
            Index = c.Index,
            Start = c.Start,
            End = c.End,
            Text = translatedByIndex[i] ?? c.Text
        }).ToList();
        result.CacheHits = cacheHits;
        result.ApiCalls = apiCalls;

        var overflows = ApplyLineLimits(result, options);
        if (overflows > 0)
            result.Warnings.Add($"{overflows} 条译文超过语速上限 {options.MaxCps:0.#} 字/秒，建议人工校对或调小每行字数");

        log($"翻译完成：{document.Cues.Count} 条 · 缓存 {cacheHits} · 模型调用 {apiCalls} 次 · 警告 {result.Warnings.Count} 条");
        return result;
    }

    /// <summary>按「每行字数 / 每行行数」重排译文，返回超出语速上限的条目数。</summary>
    public static int ApplyLineLimits(TranslationResult result, TranslationOptions options)
    {
        if (options.MaxCharsPerLine <= 0) return 0;
        return SubtitleLineBreaker.ApplyToResult(result, options);
    }

    /// <summary>
    /// 依次尝试多个引擎：主引擎连接/认证失败或整批失败时自动回退到下一个已启用引擎，
    /// 已成功的条目已写入缓存，回退不会重复计费。
    /// </summary>
    public async Task<TranslationResult> TranslateWithFallbackAsync(
        SubtitleDocument document,
        TranslationOptions options,
        IReadOnlyList<TranslationProviderConfig> providers,
        Action<string> log,
        Action<double>? onProgress,
        CancellationToken ct)
    {
        if (providers.Count == 0)
            throw new InvalidOperationException("未配置翻译引擎，请先打开「翻译设置」添加 Ollama 或云端接口");

        Exception? last = null;
        for (var i = 0; i < providers.Count; i++)
        {
            var provider = providers[i];
            try
            {
                var result = await TranslateAsync(document, options, provider, log, onProgress, ct);
                if (i > 0)
                    log($"已回退到引擎「{provider.Name}」完成翻译");
                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                if (i == providers.Count - 1) break;
                log($"引擎「{provider.Name}」失败：{ex.Message}");
                log($"自动回退到下一个引擎「{providers[i + 1].Name}」");
            }
        }

        throw last ?? new InvalidOperationException("所有翻译引擎均不可用");
    }

    private static bool IsValidTranslation(string source, string translated, bool sameLanguage)
    {
        if (string.IsNullOrWhiteSpace(translated)) return false;
        if (translated.Length > Math.Max(source.Length * 3 + 30, 120)) return false;
        if (!sameLanguage && source.Length >= 8 &&
            string.Equals(source.Replace(" ", ""), translated.Replace(" ", ""), StringComparison.Ordinal))
            return false;
        return true;
    }

    public static SubtitleDocument ApplyBilingual(SubtitleDocument original, TranslationResult result, TranslationOptions options)
    {
        var doc = new SubtitleDocument { PlayResX = original.PlayResX, PlayResY = original.PlayResY };
        for (var i = 0; i < original.Cues.Count; i++)
        {
            var src = original.Cues[i].Text;
            var dst = i < result.Translated.Count ? result.Translated[i].Text : src;
            var text = !options.Bilingual || string.Equals(src, dst, StringComparison.Ordinal)
                ? dst
                : options.TranslationFirst ? $"{dst}\n{src}" : $"{src}\n{dst}";
            doc.Cues.Add(new SubtitleCue
            {
                Index = original.Cues[i].Index,
                Start = original.Cues[i].Start,
                End = original.Cues[i].End,
                Text = text
            });
        }
        return doc;
    }

    private static string LanguageCode(string value)
    {
        var v = (value ?? "auto").Trim().ToLowerInvariant();
        return v switch
        {
            "auto" => "auto",
            "zh-hans" or "zh" or "zh-cn" or "简体中文" or "中文" => "zh",
            "zh-hant" or "zh-tw" or "繁體中文" => "zh-hant",
            "en" or "en-us" or "英语" => "en",
            "ja" or "jp" or "日语" => "ja",
            "ko" or "kr" or "韩语" => "ko",
            _ => v
        };
    }

    private static string LanguageName(string value) => LanguageCode(value) switch
    {
        "auto" => "自动检测的语言",
        "zh" or "zh-hans" => "简体中文",
        "zh-hant" => "繁体中文",
        "en" => "英文",
        "ja" => "日文",
        "ko" => "韩文",
        "fr" => "法文",
        "de" => "德文",
        "es" => "西班牙文",
        "ru" => "俄文",
        _ => string.IsNullOrWhiteSpace(value) ? "自动检测的语言" : value
    };
}
