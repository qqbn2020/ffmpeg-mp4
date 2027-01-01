global using System.IO;
using System.Text;
using SubtitleStudio.Models;
using SubtitleStudio.Services;

// 逻辑层自检：SRT 解析 / 清洗 / 偏移 / 断行 / 参数拼接 / 输出路径。
// 运行：dotnet run --project tests\SrtTests\SrtTests.csproj -c Release

int pass = 0, fail = 0;
void Check(string name, bool ok, string? detail = null)
{
    if (ok) { pass++; Console.WriteLine($"  PASS  {name}"); }
    else { fail++; Console.WriteLine($"  FAIL  {name}" + (detail == null ? "" : $"  → 实际: {detail}")); }
}

var tmp = Path.Combine(Path.GetTempPath(), "ss-tests-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(tmp);

// ---------- 1. SRT 解析：BOM / 首行前空行 / 不规则空行 ----------
Console.WriteLine("[1] SrtService.Parse");
var raw = "\ufeff\n\n1\n00:00:01,000 --> 00:00:03,000\n第一条  字幕\n\n2\n00:00:03,500 --> 00:00:05,250\n- A: hi\n- B: yo\n\n3\n00:00:10,000 --> 00:00:12,000\n<i>标签</i> [音乐] (注) ♪清理♪\n";
var f1 = Path.Combine(tmp, "a.srt");
File.WriteAllText(f1, raw, new UTF8Encoding(true));
var list = SrtService.Parse(f1);
Check("首条字幕未因 BOM/前置空行丢失", list.Count == 3, $"条数={list.Count}");
Check("时间解析正确（1.0s ~ 3.0s）",
    list[0].Start == new TimeSpan(0, 0, 0, 1, 0) && list[0].End == new TimeSpan(0, 0, 0, 3, 0),
    $"{list[0].Start} ~ {list[0].End}");
Check("3 秒不会被解析成 3 分钟", list[0].End.TotalSeconds == 3.0, list[0].End.ToString());
Check("序号行/空行不产生条目", list.TrueForAll(e => e.Index == list.IndexOf(e) + 1), string.Join(",", list.ConvertAll(e => e.Index)));
Check("连续空白折叠", list[0].Lines[0] == "第一条 字幕", $"[{list[0].Lines[0]}]");
Check("对话行拆成两行", list[1].Lines.Count == 2, $"行数={list[1].Lines.Count} → [{string.Join(" | ", list[1].Lines)}]");
Check("标签/括号/♪ 清洗", list[2].Lines.Count >= 1 && !list[2].Lines[0].Contains('<') && !list[2].Lines[0].Contains('♪')
      && !list[2].Lines[0].Contains('[') && !list[2].Lines[0].Contains('('), $"[{string.Join("|", list[2].Lines)}]");

var empty = Path.Combine(tmp, "empty.srt");
File.WriteAllText(empty, "no time line here\n", new UTF8Encoding(false));
Check("无时间行的文件解析为 0 条（不崩）", SrtService.Parse(empty).Count == 0);
Check("不存在的文件解析为 0 条（不崩）", SrtService.Parse(Path.Combine(tmp, "none.srt")).Count == 0);

// ---------- 2. 写出 / 再读回 ----------
Console.WriteLine("[2] SrtService.Write 往返");
var f2 = Path.Combine(tmp, "b.srt");
SrtService.Write(f2, list);
var back = SrtService.Parse(f2);
Check("写出后条数一致", back.Count == list.Count, $"{back.Count} vs {list.Count}");
Check("写出后时间一致", back[0].Start == list[0].Start && back[2].End == list[2].End, $"{back[0].Start}");
Check("写出文件无 BOM", !File.ReadAllText(f2, Encoding.UTF8).StartsWith('\ufeff'));
var long1 = new List<SrtEntry> { new() { Start = new TimeSpan(0, 105, 0, 0, 0), End = new TimeSpan(0, 105, 0, 5, 0) } };
long1[0].Lines.Add("超长时间戳");
var f3 = Path.Combine(tmp, "c.srt");
SrtService.Write(f3, long1);
Check("超过 99 小时仍输出合法时间行", SrtService.Parse(f3).Count == 1, File.ReadAllText(f3).Replace("\n", "\\n"));

// ---------- 3. 时间轴偏移 ----------
Console.WriteLine("[3] SrtService.Shift");
var slist = SrtService.Parse(f1);
SrtService.Shift(slist, -2.0);
Check("负偏移不越界到负数", slist[0].Start == TimeSpan.Zero, slist[0].Start.ToString());
Check("偏移后 end>start（补 400ms）", slist[0].End > slist[0].Start, slist[0].End.ToString());
var s2 = SrtService.Parse(f1);
SrtService.Shift(s2, 1.5);
Check("正偏移 1.5s 生效", s2[0].Start == new TimeSpan(0, 0, 0, 2, 500), s2[0].Start.ToString());

// ---------- 4. 断行（显示宽度：中文算 2） ----------
Console.WriteLine("[4] SrtService.Width / Wrap");
Check("宽度：中文=2 英文=1", SrtService.Width("你好ab") == 6, SrtService.Width("你好ab").ToString());
Check("未超宽不拆行", SrtService.Wrap("短句", 50).Count == 1);
var longLine = "这是一段非常长的中文字幕需要被自动断行否则画面会溢出屏幕边缘所以必须断成两行才对呢";
var wrapped = SrtService.Wrap(longLine, 40);
Check("超宽自动断行", wrapped.Count > 1, $"行数={wrapped.Count}");
Check("断行后每行不超宽", wrapped.TrueForAll(w => SrtService.Width(w) <= 40),
    string.Join(" | ", wrapped.ConvertAll(w => $"{SrtService.Width(w)}:{w}")));
Check("断行内容不丢字", string.Concat(wrapped).Replace(" ", "") == longLine, string.Concat(wrapped));
var punct = SrtService.Wrap("一二三四五六七八九十一，二三四五六七八九十一二三四五六七八九十", 30);
Check("优先在标点处断行", punct.Count > 1 && punct[0].EndsWith("，"), $"[{punct[0]}]");

// ---------- 5. 源轨道选择 ----------
Console.WriteLine("[5] 轨道判定与选源");
Check("繁体判定", SubtitleTrack.Detect("chi", "Chinese (Traditional)") == "zh-t", SubtitleTrack.Detect("chi", "Chinese (Traditional)"));
Check("简体判定", SubtitleTrack.Detect("zho", "") == "zh-s", SubtitleTrack.Detect("zho", ""));
Check("英文判定", SubtitleTrack.Detect("eng", "English (CC)") == "en", SubtitleTrack.Detect("eng", "English (CC)"));
Check("法文不应被判成英文（fr/French）", SubtitleTrack.Detect("fre", "French") != "en", SubtitleTrack.Detect("fre", "French"));
Check("标题含 machine 不应被判成中文", SubtitleTrack.Detect("eng", "Closed captions (machine)") == "en",
    SubtitleTrack.Detect("eng", "Closed captions (machine)"));
var tracks = new List<SubtitleTrack>
{
    new() { Index = 3, Language = "eng", Title = "English (SDH)" },
    new() { Index = 2, Language = "eng", Title = "English (CC)" },
    new() { Index = 4, Language = "chi", Title = "Chinese (Traditional)" },
};
Check("预览优先级：繁体 > 英文", SrtService.Predict(tracks)?.Index == 4, SrtService.Predict(tracks)?.Display ?? "null");
var enOnly = new List<SubtitleTrack>
{
    new() { Index = 3, Language = "eng", Title = "English (SDH)" },
    new() { Index = 2, Language = "eng", Title = "English (CC)" },
};
Check("同为英文时跳过 SDH 轨", SrtService.Predict(enOnly)?.Index == 2, SrtService.Predict(enOnly)?.Display ?? "null");
var files = new List<string> { tmp + "\\2_eng_English_CC.srt", tmp + "\\4_chi_Chinese_Traditional.srt" };
foreach (var f in files) File.WriteAllText(f, "1\n00:00:01,000 --> 00:00:02,000\nx\n");
var srt = new SrtService(ToolPaths.Resolve(new AppSettings()));
var (tr, file, kind) = srt.PickSource(tracks, files, -1);
Check("自动选源走繁体（无简体时）", kind == "zh-t" && tr?.Index == 4, $"{kind}/{tr?.Index}");
var (tr2, _, kind2) = srt.PickSource(tracks, files, 2);
Check("手动指定轨道生效", tr2?.Index == 2 && kind2 == "en", $"{kind2}/{tr2?.Index}");
var (tr3, _, kind3) = srt.PickSource(tracks, files, 99);
Check("手动指定不存在的轨道时回退自动", tr3 != null && kind3 != "none", $"{kind3}/{tr3?.Index}");

// ---------- 6. 额外参数切分 ----------
Console.WriteLine("[6] EncodeService.SplitExtra");
var sp = EncodeService.SplitExtra("-movflags +faststart -metadata title=\"a b c\" -tune film");
Check("引号内空格不拆分", sp.Count == 6 && sp.Contains("title=a b c"), string.Join(" / ", sp));
var sp2 = EncodeService.SplitExtra("-metadata comment='hello world' -an");
Check("单引号与粘连参数同样支持", sp2.Count == 3 && sp2[1] == "comment=hello world", string.Join(" / ", sp2));
Check("空串返回空列表", EncodeService.SplitExtra("   ").Count == 0);

// ---------- 7. 输出路径 ----------
Console.WriteLine("[7] EncodeService.BuildOutputPath");
var enc = new EncodeService(ToolPaths.Resolve(new AppSettings()));
var cfg = new AppSettings { OutputDir = tmp + "\\out", IncludeSubDirs = true };
var srcDir = tmp + "\\show\\s01";
Directory.CreateDirectory(srcDir);
var srcFile = Path.Combine(srcDir, "Ep.01.mkv");
File.WriteAllText(srcFile, "x");
var job = new JobItem(cfg, srcFile, tmp + "\\show");
var outPath = enc.BuildOutputPath(job, cfg);
Check("镜像子目录 + 换后缀", outPath == tmp + "\\out\\s01\\Ep.01.mp4", outPath);
var job2 = new JobItem(cfg, srcFile, tmp + "\\show") { TargetFormat = ".MKV" };
Check("后缀大小写与前导点归一", enc.BuildOutputPath(job2, cfg).EndsWith(".mkv"), enc.BuildOutputPath(job2, cfg));
var cfgSame = new AppSettings { OutputDir = "", IncludeSubDirs = false };
var jobSame = new JobItem(cfgSame, srcFile, srcDir) { TargetFormat = "mkv" };
Check("输出与源完全同路径时改投 已转换\\ 避免自我覆盖",
    enc.BuildOutputPath(jobSame, cfgSame).Contains("已转换"), enc.BuildOutputPath(jobSame, cfgSame));
var jobSame2 = new JobItem(cfgSame, srcFile, srcDir) { TargetFormat = "mp4" };
Console.WriteLine("  INFO  同目录改后缀时直接写在源旁（不建 已转换\\）：" + Path.GetFileName(enc.BuildOutputPath(jobSame2, cfgSame)));
var jobOv = new JobItem(cfg, srcFile, tmp + "\\show") { OutputOverride = tmp + "\\special" };
Check("单条输出目录覆盖优先", enc.BuildOutputPath(jobOv, cfg) == tmp + "\\special\\Ep.01.mp4", enc.BuildOutputPath(jobOv, cfg));

// ---------- 8. 单条参数继承与覆盖 ----------
Console.WriteLine("[8] JobItem 参数分层");
var g = new AppSettings { Crf = 24, BatchSize = 8, ContextLines = 3, TargetFormat = "mkv", SubFontSize = 18 };
var j = new JobItem(g, srcFile, srcDir);
Check("入队时继承全局默认", j.Crf == 24 && j.TargetFormat == "mkv" && j.SubFontSize == 18);
Check("未单独设置时跟随全局批量", j.EffBatch(g) == 8 && j.EffContext(g) == 3);
j.BatchSize = 1;
Check("单独覆盖后不再跟随全局", j.EffBatch(g) == 1 && j.EffContext(g) == 3, j.EffBatch(g).ToString());
j.BatchSize = null;
Check("清空覆盖后恢复跟随全局", j.EffBatch(g) == 8);
j.BatchSize = 500;
Check("批量上限夹到 500", j.BatchSize == 500, j.BatchSize?.ToString() ?? "null");
j.ApplyDefaults(g);
Check("重置后清除自定义标记", j.IsCustom == false && j.BatchSize == null);

// ---------- 9. 繁简词典 ----------
Console.WriteLine("[9] ZhConvert 内置词典");
Console.WriteLine($"  INFO  词典可用={ZhConvert.Available} 单字={ZhConvert.CharCount} 词组={ZhConvert.PhraseCount}");
if (ZhConvert.Available)
{
    Check("頭髮→头发", ZhConvert.ToSimple("他頭髮很長") == "他头发很长", ZhConvert.ToSimple("他頭髮很長"));
    Check("發現→发现", ZhConvert.ToSimple("後面發現汽車") == "后面发现汽车", ZhConvert.ToSimple("後面發現汽車"));
    Check("乾坤的乾保持不变", ZhConvert.ToSimple("乾坤乾淨") == "乾坤干净", ZhConvert.ToSimple("乾坤乾淨"));
    Check("乾紅→干紅", ZhConvert.ToSimple("乾紅") == "干紅", ZhConvert.ToSimple("乾紅"));
    Check("纯英文不改动", ZhConvert.ToSimple("Hello 123 !") == "Hello 123 !");
    Check("DiffCount 统计", ZhConvert.DiffCount("头发", "頭髮") == 2, ZhConvert.DiffCount("头发", "頭髮").ToString());
}
else
{
    Console.WriteLine("  SKIP  当前构建未嵌入词典（Assets\\zht2s.bin 缺失，属瘦身版）");
}

Console.WriteLine();
Console.WriteLine($"合计：通过 {pass}，失败 {fail}");
try { Directory.Delete(tmp, true); } catch { }
return fail == 0 ? 0 : 1;
