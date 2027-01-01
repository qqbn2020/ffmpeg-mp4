using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SubtitleStudio.Models;

namespace SubtitleStudio.Services;

/// <summary>
/// 大模型字幕翻译：Ollama(/api/generate) 与 OpenAI 兼容(/chat/completions) 两种协议。
///
/// 批量与上下文（每条任务可单独覆盖全局默认）：
/// - BatchSize：一次请求提交多少行字幕。1 = 逐行翻译。
/// - ContextLines：给模型带上目标行「前面 N 行 + 后面 N 行」原文作语境，解决代词、称谓、时态断层。
/// - 批量请求要求模型按「1. 2. 3.」编号回写，解析时按编号回填；在线缺行合并补漏，
///   不会因为模型吞行/串行导致整批字幕错位。
/// - 缓存键包含模型、原文、批量与上下文指纹，改了这些参数不会命中旧结果。
/// </summary>
public sealed class TranslationService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly TranslationCache _cache = new();

    public int CacheHits => _cache.Hits;
    public int HttpRequestCount { get; private set; }
    public int PlannedBatchCount { get; private set; }
    public int LargestPlannedBatchLines { get; private set; }
    public int LargestPlannedBatchCharacters { get; private set; }

    public void SaveCache() => _cache.Flush(force: 1);

    private static readonly Regex NumLine = new(@"^\s*[\[\(]?(\d{1,3})[\]\)\.\-、:：]\s*(.*)$", RegexOptions.Compiled);

    /// <summary>翻译一整批字幕，返回与入参等长的译文数组。</summary>
    public async Task<List<string>> TranslateLinesAsync(
        IReadOnlyList<string> lines, AppSettings cfg, JobItem? job,
        IProgress<(int done, int total)>? progress, CancellationToken ct, string targetLanguage = "zh-Hans")
    {
        HttpRequestCount = 0;
        PlannedBatchCount = 0;
        LargestPlannedBatchLines = 0;
        LargestPlannedBatchCharacters = 0;
        var target = LanguageCatalog.Normalize(targetLanguage) is { Length: > 0 } tc ? tc : LanguageCatalog.Default;
        bool singleLine = cfg.TranslateEngine == "ollama";
        // 在线端点按字符预算切批即可，行数只做上限保护；否则 888 行 SDH 字幕会被硬拆成两次请求。
        int batch = singleLine ? 1
            : Math.Clamp(job != null ? job.EffBatch(cfg) : (cfg.BatchSize > 0 ? cfg.BatchSize : 2000), 1, 2000);
        int maxChars = singleLine ? int.MaxValue
            : cfg.MaxBatchChars > 0 ? Math.Clamp(cfg.MaxBatchChars, 1000, 100000) : 60000;
        int ctxN = job != null ? job.EffContext(cfg) : Math.Max(0, cfg.ContextLines);
        // v3：提示词模板升级（混元官方模板 + 带语境背景信息），旧缓存不再复用
        string cacheScope = $"{cfg.TranslateEngine}|{cfg.AiEndpoint}|{cfg.AiModel}|chars={maxChars}|to={target}|p3";

        var result = new string[lines.Count];
        var todo = new List<int>();

        for (int i = 0; i < lines.Count; i++)
        {
            var src = SrtService.Clean(lines[i]);
            if (src.Length == 0) { result[i] = ""; continue; }

            var key = TranslationCache.Key(cacheScope, target, src, Fp(lines, i, ctxN, batch));
            var hit = _cache.Get(key, 90);
            // 旧版本会把失败后的英文原文写进缓存；命中这种脏数据必须丢弃并重翻。
            if (hit != null && !string.Equals(hit.Trim(), src, StringComparison.Ordinal)) result[i] = hit;
            else { result[i] = src; todo.Add(i); }
        }

        Logger.Info($"字幕 {lines.Count} 行，目标语言 {LanguageCatalog.Display(target)}，缓存命中 {lines.Count - todo.Count} 行，需请求 {todo.Count} 行" +
                    (singleLine
                        ? $"（Ollama 低负载模式：强制每次 1 行，上下文前后各 {ctxN} 行）"
                        : $"（在线大批量：每次最多 {batch} 行 / {maxChars} 字符，上下文前后各 {ctxN} 行）"));

        if (cfg.TranslateEngine == "off" || string.IsNullOrWhiteSpace(cfg.AiEndpoint))
        {
            Logger.Warn("翻译引擎已关闭，字幕保持原文");
            return result.ToList();
        }

        int done = lines.Count - todo.Count;
        var pending = new Queue<List<int>>();
        var current = new List<int>(Math.Min(batch, 2000));
        int currentChars = 0;
        foreach (var lineIndex in todo)
        {
            // 编号、换行和提示余量也计入，避免 6 万原文之外再膨胀一大截。
            int chars = SrtService.Clean(lines[lineIndex]).Length + 8;
            if (current.Count > 0 && (current.Count >= batch || currentChars + chars > maxChars))
            {
                pending.Enqueue(current);
                current = new List<int>(Math.Min(batch, 2000));
                currentChars = 0;
            }
            current.Add(lineIndex);
            currentChars += chars;
        }
        if (current.Count > 0) pending.Enqueue(current);
        PlannedBatchCount = pending.Count;
        if (pending.Count > 0)
        {
            LargestPlannedBatchLines = pending.Max(x => x.Count);
            LargestPlannedBatchCharacters = pending.Max(x => x.Sum(i => SrtService.Clean(lines[i]).Length + 8));
        }
        if (!singleLine && pending.Count > 0)
            Logger.Info($"已按行数与字符双上限组成 {pending.Count} 个请求" +
                        $"（最大单批 {pending.Max(x => x.Count)} 行 / {pending.Max(x => x.Sum(i => SrtService.Clean(lines[i]).Length + 8))} 字符）");

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var idx = pending.Dequeue();
            var asks = idx.Select(i => SrtService.Clean(lines[i])).ToList();
            var before = Ctx(lines, idx[0] - ctxN, idx[0]);
            var after = Ctx(lines, idx[^1] + 1, Math.Min(lines.Count, idx[^1] + 1 + ctxN));

            var got = await RequestWithFallback(asks, before, after, cfg, target, ct).ConfigureAwait(false);

            // 整批失败常见于超长、限流或输出截断。先自动二分，避免 400 行失败后
            // 退化成 400 次单行请求，也避免把整批原文误当译文。
            if (idx.Count > 1 && got.All(x => string.IsNullOrWhiteSpace(x)))
            {
                int half = idx.Count / 2;
                pending.Enqueue(idx.GetRange(0, half));
                pending.Enqueue(idx.GetRange(half, idx.Count - half));
                Logger.Warn($"本批 {idx.Count} 行未取回译文，自动拆成 {half} + {idx.Count - half} 行重试");
                continue;
            }

            var answers = got.Select(x => x?.Trim() ?? "").ToArray();

            // 在线模型吞行时，把所有缺行集中成一个补漏请求；不要 10 行缺失就再调用 10 次。
            // Ollama 本来就是单行模式，且这里不重复发送刚刚失败的同一行。
            if (!singleLine)
            {
                var missing = Enumerable.Range(0, idx.Count).Where(k => answers[k].Length == 0).ToList();
                if (missing.Count > 0)
                {
                    Logger.Info($"本批缺 {missing.Count} 行，合并为一次补漏请求");
                    var retry = await RequestWithFallback(
                        missing.Select(k => asks[k]).ToList(), new List<string>(), new List<string>(), cfg, target, ct).ConfigureAwait(false);
                    for (int r = 0; r < missing.Count; r++)
                        if (!string.IsNullOrWhiteSpace(retry[r])) answers[missing[r]] = retry[r]!.Trim();
                }
            }

            for (int k = 0; k < idx.Count; k++)
            {
                var a = ScrubAnswer(answers[k], asks[k], target);
                if (a.Length == 0)
                {
                    if (!cfg.FallbackOriginal)
                        throw new InvalidOperationException($"第 {idx[k] + 1} 行字幕翻译失败，且未开启“失败时回退原文”");
                    result[idx[k]] = asks[k];
                    Logger.Warn($"第 {idx[k] + 1} 行翻译失败，本次回退原文（不写入翻译缓存）");
                }
                else
                {
                    result[idx[k]] = a;
                    _cache.Put(TranslationCache.Key(cacheScope, target, asks[k], Fp(lines, idx[k], ctxN, batch)), a);
                }
            }

            done += idx.Count;
            progress?.Report((done, lines.Count));
            if (done == lines.Count || done % Math.Max(1, batch * 10) < idx.Count)
                Logger.Info($"翻译进度 {done}/{lines.Count}");
        }

        return result.ToList();
    }

    /// <summary>缓存指纹：同一行在不同批量切分/不同上下文下算不同条目，改参数不会命中旧结果。</summary>
    private static string Fp(IReadOnlyList<string> lines, int i, int ctxN, int batch)
    {
        var sb = new StringBuilder();
        sb.Append(batch).Append('|').Append(ctxN).Append('|');
        for (int k = Math.Max(0, i - ctxN); k < i; k++) sb.Append('\u0002').Append(SrtService.Clean(lines[k]));
        for (int k = i + 1; k <= Math.Min(lines.Count - 1, i + ctxN); k++) sb.Append('\u0002').Append(SrtService.Clean(lines[k]));
        return sb.ToString();
    }

    private static List<string> Ctx(IReadOnlyList<string> lines, int from, int to)
    {
        var list = new List<string>();
        for (int i = Math.Max(0, from); i < Math.Min(lines.Count, to); i++)
        {
            var s = SrtService.Clean(lines[i]);
            if (s.Length > 0) list.Add(s);
        }
        return list;
    }

    /// <summary>混元 hy-mt 系列是翻译专用模型，只认官方模板，多余的中文说明会让它直接输出空串。</summary>
    private static bool IsHunyuan(AppSettings cfg) =>
        cfg.AiModel.Contains("hy-mt", StringComparison.OrdinalIgnoreCase) ||
        cfg.AiModel.Contains("hunyuan", StringComparison.OrdinalIgnoreCase);

    private static string BuildPrompt(IReadOnlyList<string> lines, List<string> before, List<string> after, string target, bool hunyuan = false)
    {
        if (hunyuan)
        {
            // 混元官方模板（英文）：原文放在指令之后；有前后语境时用官方的「背景信息」模板。
            // 中文指令会触发中文输出但仍建议英文指令以稳定复现，语境只作为参考不影响单行对应。
            var langEn = LanguageCatalog.EnglishName(target);
            var body = string.Join('\n', lines.Select(l => SrtService.Clean(l)).Where(l => l.Length > 0));
            if (before.Count > 0 || after.Count > 0)
            {
                var bg = new StringBuilder();
                if (before.Count > 0) bg.Append("Previous subtitle: ").AppendJoin(" / ", before).Append('\n');
                if (after.Count > 0) bg.Append("Next subtitle: ").AppendJoin(" / ", after).Append('\n');
                return $"[Background Information]\n{bg}Please translate the following text into {langEn}, taking the provided background information into consideration.\n\n[Source Text]\n{body}";
            }
            return $"Translate the following text into {langEn}. Note that you should only output the translated result without any additional explanation:\n\n{body}";
        }

        var sb = new StringBuilder();
        bool numbered = lines.Count > 1;
        var lang = LanguageCatalog.PromptName(target);

        if (before.Count > 0 || after.Count > 0)
        {
            sb.Append("【语境参考，不要翻译这部分】\n");
            if (before.Count > 0) sb.Append("上一段字幕：\n").AppendJoin('\n', before).Append('\n');
            if (after.Count > 0) sb.Append("下一段字幕：\n").AppendJoin('\n', after).Append('\n');
            sb.Append('\n');
        }

        sb.Append("把下面").Append(numbered ? $" {lines.Count} 行" : "这段").Append($"文本翻译成{lang}，只输出译文，不要解释、不要加引号。\n");
        sb.Append("要求：保持口语与剧情语境，人名地名前后一致；不合并、不拆分、不遗漏任何一行。\n");
        if (numbered) sb.Append("每行按原编号输出，格式为「编号. 译文」，行数必须与输入一致。\n");
        else sb.Append("直接输出译文本身，独占一行。\n");

        sb.Append("\n【待翻译】\n");
        if (numbered)
        {
            for (int i = 0; i < lines.Count; i++) sb.Append(i + 1).Append(". ").Append(lines[i]).Append('\n');
        }
        else
        {
            sb.Append(lines[0]);
        }
        return sb.ToString();
    }

    /// <summary>返回与 asks 等长的数组，元素为 null 表示该行没拿到译文（由调用方降级处理）。</summary>
    private async Task<string?[]> RequestWithFallback(
        List<string> asks, List<string> before, List<string> after, AppSettings cfg, string target, CancellationToken ct)
    {
        var prompt = BuildPrompt(asks, before, after, target, IsHunyuan(cfg));

        var got = await Once(cfg.AiEndpoint, cfg.AiModel, cfg.AiApiKey, cfg.TranslateEngine, prompt, asks.Count, cfg, ct).ConfigureAwait(false);
        if (got != null) return Fill(got, asks.Count);

        if (!string.IsNullOrWhiteSpace(cfg.BackupEndpoint))
        {
            Logger.Warn("主翻译端点失败，切换备用端点");
            got = await Once(cfg.BackupEndpoint, cfg.BackupModel, cfg.AiApiKey, "openai", prompt, asks.Count, cfg, ct).ConfigureAwait(false);
            if (got != null) return Fill(got, asks.Count);
        }

        Logger.Warn(asks.Count == 1 ? "该行翻译失败，回退原文" : $"本批 {asks.Count} 行翻译失败，自动拆批或回退原文");
        return new string?[asks.Count];
    }

    private static string?[] Fill(List<string> parts, int n)
    {
        var arr = new string?[n];
        for (int i = 0; i < n; i++) arr[i] = i < parts.Count ? parts[i] : null;
        return arr;
    }

    private async Task<List<string>?> Once(string endpoint, string model, string apiKey, string style,
        string prompt, int expectLines, AppSettings cfg, CancellationToken ct)
    {
        // 输出预算按行数放大：旧版固定封顶 3072 tokens，100 行以上必然容易截断。
        // OpenAI 兼容端点通常支持 16K~32K 输出；Ollama 的上下文也同步扩到 32K。
        int predict = Math.Min(32768, Math.Max(style == "openai" ? 4096 : 512, expectLines * 112 + 256));
        int numCtx = Math.Min(32768, Math.Max(4096, 1600 + expectLines * 240));
        // 本地 Ollama 首次请求要把模型读进内存，20 秒默认值在 7B/5GB 上会直接超时，故单独给足时间
        int timeout = style == "ollama"
            ? Math.Min(900, Math.Max(cfg.TimeoutSec, 180))
            : Math.Min(900, Math.Max(cfg.TimeoutSec, expectLines * Math.Max(10, cfg.TimeoutSec / 2)));

        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                string body, url = endpoint.TrimEnd();
                if (style == "openai")
                {
                    if (url.EndsWith("/")) url = url[..^1];
                    if (!url.Contains("/chat/completions")) url += "/chat/completions";
                    var payload = new Dictionary<string, object?>
                    {
                        ["model"] = model,
                        ["messages"] = new[] { new { role = "user", content = prompt } },
                        ["stream"] = false,
                        ["temperature"] = cfg.Temperature,
                        ["max_tokens"] = predict,
                    };
                    // ModelScope/Qwen 用硬开关关闭思考，不能只靠提示词里的“不要解释”。
                    if (url.Contains("modelscope", StringComparison.OrdinalIgnoreCase) ||
                        model.StartsWith("Qwen/", StringComparison.OrdinalIgnoreCase))
                    {
                        payload["enable_thinking"] = false;
                        payload["chat_template_kwargs"] = new { enable_thinking = false };
                    }
                    body = JsonSerializer.Serialize(payload);
                }
                else
                {
                    if (url.EndsWith("/")) url = url[..^1];
                    if (!url.Contains("/api/generate")) url += "/api/generate";
                    body = JsonSerializer.Serialize(new
                    {
                        model,
                        prompt,
                        stream = false,
                        think = false,
                        keep_alive = "10m",
                        options = new
                        {
                            temperature = cfg.Temperature,
                            top_p = 0.6,
                            top_k = 20,
                            repeat_penalty = 1.05,
                            num_predict = predict,
                            num_ctx = numCtx,
                        },
                    });
                }

                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                if (!string.IsNullOrWhiteSpace(apiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(timeout));

                var t0 = Environment.TickCount64;
                HttpRequestCount++;
                var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    var err = SafeRead(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    Logger.Warn($"翻译服务 HTTP {(int)resp.StatusCode}（第 {attempt} 次）{err}");
                    continue;
                }

                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var text = style == "openai" ? PickOpenAi(json) : PickOllama(json);
                text = StripReasoning(text);
                if (string.IsNullOrWhiteSpace(text))
                {
                    Logger.Warn($"翻译响应无内容（第 {attempt} 次）");
                    continue;
                }

                var cost = (Environment.TickCount64 - t0) / 1000.0;
                var parts = Parse(text, expectLines);
                int okCount = parts.Count(p => !string.IsNullOrWhiteSpace(p));
                Logger.Info($"翻译 {expectLines} 行耗时 {cost:0.0}s，取回 {okCount} 行");

                if (okCount == 0) continue;
                return parts;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Logger.Warn($"翻译请求超时 {timeout}s（第 {attempt} 次）");
            }
            catch (Exception ex)
            {
                Logger.Warn($"翻译请求异常（第 {attempt} 次）：{ex.Message}");
            }

            await Task.Delay(400, ct).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>MiniMax / DeepSeek 等模型可能把推理段和答案一起放在 content 里。</summary>
    private static string? StripReasoning(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        var clean = Regex.Replace(text, "(?is)<think>.*?</think>", "\n").Trim();
        // 推理段没闭合通常表示 max_tokens 在思考阶段就耗尽了，不能拿来回填字幕。
        if (clean.StartsWith("<think>", StringComparison.OrdinalIgnoreCase)) return null;
        return clean;
    }

    private static string SafeRead(string s)
    {
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 160 ? s[..160] : s;
    }

    /// <summary>优先按编号回填；模型没编号时退回按物理行位置对齐。</summary>
    private static List<string> Parse(string text, int expect)
    {
        var map = new Dictionary<int, StringBuilder>();
        var plain = new List<string>();
        int last = 0;

        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            var m = NumLine.Match(line);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n >= 1 && n <= expect + 2)
            {
                last = n;
                if (!map.TryGetValue(n, out var sb)) map[n] = sb = new StringBuilder();
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(m.Groups[2].Value.Trim());
            }
            else if (last > 0 && map.TryGetValue(last, out var sb2))
            {
                sb2.Append(' ').Append(line);        // 模型把一行折成两物理行
            }
            else
            {
                plain.Add(line);
            }
        }

        if (expect == 1)
        {
            var one = map.TryGetValue(1, out var s1) ? s1.ToString()
                      : map.Count > 0 ? string.Join(" ", map.Values.Select(v => v.ToString()))
                      : string.Join(" ", plain);
            return new List<string> { one };
        }

        if (map.Count >= Math.Max(1, (int)(expect * 0.6)))
        {
            var outList = new List<string>();
            for (int i = 1; i <= expect; i++) outList.Add(map.TryGetValue(i, out var v) ? v.ToString() : "");
            return outList;
        }

        if (plain.Count == expect) return plain;

        Logger.Warn($"译文行数 {map.Count}/{plain.Count} 与请求 {expect} 行不一致，缺失行将合并补漏");
        var fix = new List<string>();
        for (int i = 0; i < expect; i++) fix.Add(i < plain.Count ? plain[i] : "");
        return fix;
    }

    private static string? PickOllama(string json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            return d.RootElement.TryGetProperty("response", out var r) ? r.GetString() : null;
        }
        catch { return null; }
    }

    private static string? PickOpenAi(string json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            if (d.RootElement.TryGetProperty("choices", out var c) && c.GetArrayLength() > 0)
            {
                var msg = c[0].TryGetProperty("message", out var m) ? m : c[0];
                if (msg.TryGetProperty("content", out var cc)) return cc.GetString();
            }
            return null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 本地小模型偶尔会把 &lt;|hy_...|&gt; 一类特殊标记、角色扮演内容或整段中文长文混进译文，
    /// 这类结果直接烧进字幕会很难看。这里统一清洗：去掉标记后若剩余内容不可用，
    /// 就退回到「只保留原译文里像译文的片段」，仍不可用则返回空串让调用方回退原文。
    /// </summary>
    private static string ScrubAnswer(string raw, string source, string target)
    {
        var s = raw ?? string.Empty;
        if (s.Length == 0) return string.Empty;

        // 去掉 3b/7b 模型误输出的内部标记，如 <|hy_User|>、<｠hy_end▁of▁sentence｜>、<ａ｜hy Link｜>、</a>
        var noTag = Regex.Replace(s, @"<[^>]{0,40}hy[^>]{0,40}>", " ");
        noTag = Regex.Replace(noTag, @"<\s*/?\s*a\s*>", " ");
        noTag = Regex.Replace(noTag, @"[\uff5c\uff5b\uff5d\uff5e|]", " ");
        noTag = Regex.Replace(noTag, @"\s+", " ").Trim(' ', '。', '，', '、');
        s = noTag;

        // 还残留半截尖括号/方括号，多半是标记被截断，直接从那里切掉，避免把乱码烧进字幕
        int cut = s.IndexOfAny(new[] { '<', '>', '{', '}' });
        if (cut >= 0) s = s[..cut].Trim();

        // 角色扮演/漏出长句：含换行或明显长于原文的引导词，往往是模型跑题
        if (Regex.IsMatch(raw ?? "", @"\n")) s = s.Split('\n')[0].Trim();
        var maxLen = Math.Max(12, source.Length * 4 + 8);
        if (s.Length > maxLen) return string.Empty;
        if (s.Contains("我明白您的") || s.Contains("帮我把这份文件") || s.Contains("我找不到对应的翻译") ||
            s.Contains("我会帮忙把") || s.Contains("我肯定能做到") || s.Contains("从这里开始") ||
            s.Contains("括号内为") || s.Contains("仅出现一次"))
            return string.Empty;

        // 目标是对中文而译文几乎没有中文（模型把原文原样吐回或吐了英文），按未翻译处理
        if (target.StartsWith("zh") && !Regex.IsMatch(s, "[\u4e00-\u9fff]") && Regex.IsMatch(source, "[A-Za-z]"))
            return string.Empty;

        return s.Trim();
    }

    public async Task<(bool ok, string msg)> Ping(AppSettings cfg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.AiEndpoint)) return (false, "未填写翻译端点");
        var lang = LanguageCatalog.PromptName(cfg.TargetLanguage);
        var pingPrompt = IsHunyuan(cfg)
            ? $"Translate the following segment into {LanguageCatalog.EnglishName(cfg.TargetLanguage)}, without additional explanation.\n\nHello, welcome to the demonstration."
            : $"把下面文本翻译成{lang}，只输出译文：\nHello, welcome to the demonstration.";
        var got = await Once(cfg.AiEndpoint, cfg.AiModel, cfg.AiApiKey, cfg.TranslateEngine,
            pingPrompt, 1, cfg, ct).ConfigureAwait(false);
        return got == null || string.IsNullOrWhiteSpace(got[0])
            ? (false, "端点无响应或模型不可用：" + cfg.AiModel)
            : (true, "连接正常，译文：" + got[0]);
    }
}
