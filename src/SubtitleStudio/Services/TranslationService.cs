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
/// - 批量请求要求模型按「1. 2. 3.」编号回写，解析时按编号回填；某行缺失只单独重试那一行，
///   不会因为模型吞行/串行导致整批字幕错位。
/// - 缓存键包含模型、原文、批量与上下文指纹，改了这些参数不会命中旧结果。
/// </summary>
public sealed class TranslationService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly TranslationCache _cache = new();

    public int CacheHits => _cache.Hits;

    public void SaveCache() => _cache.Flush(force: 1);

    private static readonly Regex NumLine = new(@"^\s*[\[\(]?(\d{1,3})[\]\)\.\-、:：]\s*(.*)$", RegexOptions.Compiled);

    /// <summary>翻译一整批字幕，返回与入参等长的译文数组。</summary>
    public async Task<List<string>> TranslateLinesAsync(
        IReadOnlyList<string> lines, AppSettings cfg, JobItem? job,
        IProgress<(int done, int total)>? progress, CancellationToken ct)
    {
        int batch = job != null ? job.EffBatch(cfg) : Math.Max(1, cfg.BatchSize);
        int ctxN = job != null ? job.EffContext(cfg) : Math.Max(0, cfg.ContextLines);

        var result = new string[lines.Count];
        var todo = new List<int>();

        for (int i = 0; i < lines.Count; i++)
        {
            var src = SrtService.Clean(lines[i]);
            if (src.Length == 0) { result[i] = ""; continue; }

            var hit = _cache.Get(TranslationCache.Key(cfg.AiModel, "zh", src, Fp(lines, i, ctxN, batch)), 90);
            if (hit != null) result[i] = hit;
            else { result[i] = src; todo.Add(i); }
        }

        Logger.Info($"字幕 {lines.Count} 行，缓存命中 {lines.Count - todo.Count} 行，需请求 {todo.Count} 行" +
                    $"（每次 {batch} 行，上下文前后各 {ctxN} 行）");

        if (cfg.TranslateEngine == "off" || string.IsNullOrWhiteSpace(cfg.AiEndpoint))
        {
            Logger.Warn("翻译引擎已关闭，字幕保持原文");
            return result.ToList();
        }

        int done = lines.Count - todo.Count;

        for (int s = 0; s < todo.Count; s += batch)
        {
            ct.ThrowIfCancellationRequested();
            var take = Math.Min(batch, todo.Count - s);
            var idx = todo.GetRange(s, take);

            var asks = idx.Select(i => SrtService.Clean(lines[i])).ToList();
            var before = Ctx(lines, idx[0] - ctxN, idx[0]);
            var after = Ctx(lines, idx[^1] + 1, Math.Min(lines.Count, idx[^1] + 1 + ctxN));

            var got = await RequestWithFallback(asks, before, after, cfg, ct).ConfigureAwait(false);

            for (int k = 0; k < idx.Count; k++)
            {
                var a = got[k]?.Trim() ?? "";

                // 批量里缺的行：单独带该行前后文再试一次，仍失败才回退原文
                if (a.Length == 0)
                {
                    var solo = await RequestWithFallback(
                        new List<string> { asks[k] },
                        Ctx(lines, idx[k] - ctxN, idx[k]),
                        Ctx(lines, idx[k] + 1, Math.Min(lines.Count, idx[k] + 1 + ctxN)),
                        cfg, ct).ConfigureAwait(false);
                    a = solo[0]?.Trim() ?? "";
                }

                result[idx[k]] = string.IsNullOrWhiteSpace(a) ? asks[k] : a;
                _cache.Put(TranslationCache.Key(cfg.AiModel, "zh", asks[k], Fp(lines, idx[k], ctxN, batch)), result[idx[k]]);
            }

            done += idx.Count;
            progress?.Report((done, lines.Count));
            if (s == 0 || s / batch % 10 == 0) Logger.Info($"翻译进度 {done}/{lines.Count}");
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

    private static string BuildPrompt(IReadOnlyList<string> lines, List<string> before, List<string> after)
    {
        var sb = new StringBuilder();
        bool numbered = lines.Count > 1;

        if (before.Count > 0 || after.Count > 0)
        {
            sb.Append("【语境参考，不要翻译这部分】\n");
            if (before.Count > 0) sb.Append("上一段字幕：\n").AppendJoin('\n', before).Append('\n');
            if (after.Count > 0) sb.Append("下一段字幕：\n").AppendJoin('\n', after).Append('\n');
            sb.Append('\n');
        }

        sb.Append("把下面").Append(numbered ? $" {lines.Count} 行" : "这段").Append("文本翻译成简体中文，只输出译文，不要解释、不要加引号。\n");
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
        List<string> asks, List<string> before, List<string> after, AppSettings cfg, CancellationToken ct)
    {
        var prompt = BuildPrompt(asks, before, after);

        var got = await Once(cfg.AiEndpoint, cfg.AiModel, cfg.AiApiKey, cfg.TranslateEngine, prompt, asks.Count, cfg, ct).ConfigureAwait(false);
        if (got != null) return Fill(got, asks.Count);

        if (!string.IsNullOrWhiteSpace(cfg.BackupEndpoint))
        {
            Logger.Warn("主翻译端点失败，切换备用端点");
            got = await Once(cfg.BackupEndpoint, cfg.BackupModel, cfg.AiApiKey, "openai", prompt, asks.Count, cfg, ct).ConfigureAwait(false);
            if (got != null) return Fill(got, asks.Count);
        }

        Logger.Warn(asks.Count == 1 ? "该行翻译失败，回退原文" : $"本批 {asks.Count} 行翻译失败，逐行重试或回退原文");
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
        // 输出预算按行数给，避免批量时模型被截断
        int predict = Math.Min(3072, Math.Max(192, expectLines * 96 + 64));
        int numCtx = Math.Min(8192, Math.Max(2048, 900 + expectLines * 160));
        int timeout = Math.Min(900, Math.Max(cfg.TimeoutSec, expectLines * Math.Max(10, cfg.TimeoutSec / 2)));

        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                string body, url = endpoint.TrimEnd();
                if (style == "openai")
                {
                    if (url.EndsWith("/")) url = url[..^1];
                    if (!url.Contains("/chat/completions")) url += "/chat/completions";
                    body = JsonSerializer.Serialize(new
                    {
                        model,
                        messages = new[] { new { role = "user", content = prompt } },
                        stream = false,
                        temperature = cfg.Temperature,
                        max_tokens = predict,
                    });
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
                var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    var err = SafeRead(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    Logger.Warn($"翻译服务 HTTP {(int)resp.StatusCode}（第 {attempt} 次）{err}");
                    continue;
                }

                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var text = style == "openai" ? PickOpenAi(json) : PickOllama(json);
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

        Logger.Warn($"译文行数 {map.Count}/{plain.Count} 与请求 {expect} 行不一致，缺失行单独重试");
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

    public async Task<(bool ok, string msg)> Ping(AppSettings cfg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.AiEndpoint)) return (false, "未填写翻译端点");
        var got = await Once(cfg.AiEndpoint, cfg.AiModel, cfg.AiApiKey, cfg.TranslateEngine,
            "把下面文本翻译成简体中文，只输出译文：\nHello, welcome to the demonstration.", 1, cfg, ct).ConfigureAwait(false);
        return got == null || string.IsNullOrWhiteSpace(got[0])
            ? (false, "端点无响应或模型不可用：" + cfg.AiModel)
            : (true, "连接正常，译文：" + got[0]);
    }
}
