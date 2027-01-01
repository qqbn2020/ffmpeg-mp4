# 工作笔记（字幕压制软件改造）— 实现方案 v2

## 进度（已完成的编辑）
- [x] 新建 `Models/LanguageCatalog.cs`：LanguageOption/Choice；LanguageCatalog.All(15语言)、BilingualTops、Normalize、Display、PromptName、Same、IsZhHans/IsZhHant、FromTrack；ResolutionPresets.All(source/2160/1440/1080/720/480)、Normalize、Size、Label、Default="1080"。
- [x] `Models/AppSettings.cs`：+ResolutionPreset="1080"、TargetLanguage="zh-Hans"、Bilingual=false、BilingualTop="primary"、ExternalSubtitlePath=""；BatchSize 默认 2000、MaxBatchChars 默认 60000。
- [x] `Models/JobItem.cs`：+ResolutionPreset、TargetLanguage、Bilingual、BilingualTop、ExternalSubtitlePath、HasExternalSubtitle；EffTargetLanguage；EffResolution()->(W,H)；EffBatch 回退 2000；ApplyDefaults/RaiseAll 已同步。
- [x] `Services/TranslationService.cs`：TranslateLinesAsync 末尾新增可选参数 `string targetLanguage="zh-Hans"`；cacheScope 含 `|to={target}`；缓存 target 用目标码；默认 batch 2000/maxChars 60000；BuildPrompt(lines,before,after,target) 用 LanguageCatalog.PromptName；RequestWithFallback 增 target 参数；Ping 用 cfg.TargetLanguage。

## 进度续（已完成）
- [x] SrtService：新增 `AssStyle` record、`AssLine` 类、`WriteAss(file, List<AssLine>, AssStyle, bool bilingual)`（PlayRes 512×288、WrapStyle 2、Style Default+内联 \fs/\c 副行）、`DetectLanguageFromFile(path)`、`DetectLanguageFromText(text)`、`EnsureSrtAsync(source, tempDir, ct)`（非 srt 用 ffmpeg 转 external.srt）。ToAss 颜色从 #RRGGBB → &H00BBGGRR。
- [x] JobRunner：字幕段重写（本地字幕优先、源语言 FromTrack 或文件识别、DescribeMode()、目标 ass 文件 `{name}.{lang}.ass`）；BuildTargetSrtAsync(job, sourceLang, sourceFile, targetLang, target, ui, ct)：同语言跳过、繁→简本地、AI 翻译带 targetLang、双语 originals/primaryTexts 比对、Wrap 后写 ASS；已删除旧 ZhConvertFile 调用（保留方法）。EncodeService：BuildVideoFilter 用 `(w,h)=job.EffResolution()` + `ass='esc'` 滤镜（不再 force_style）。
- [x] AppSettings/JobItem：新增 SubPrimaryColor="#FFFFFF"、SubSecondaryColor="#FFE066"、SubOutlineColor="#000000"、SubOutlineWidth=2、SubMarginV=28（ApplyDefaults/RaiseAll 已同步）。
- [x] MainViewModel：`AfterDoneOptions` 加 "shutdown"、`AfterDoneChoices`（中文标签）、`AfterDoneLabel`、`TargetLanguages`、`ResolutionPresets`、`BilingualTops`、`PickSubtitleFileCmd`、`ClearSubtitleFileCmd`、`ApplySubtitleFile(job,path)`、DescribeSubs 重写、OnJobChanged 监听新字段、SettingNames 补齐；AfterDone() case "shutdown" → 弹窗 + `shutdown.exe /s /t 60`。
- [x] Converters.cs：新增 `HexToBrushConverter`（#RRGGBB→SolidColorBrush）。

## 进度 v3（22:20 12-31 已做完）
- [x] MainWindow.xaml：注册 Hex2Brush；Badge 改“任意视频 · 字幕翻译 · 双语硬字幕压制”；快捷条压缩宽度加“分辨率”ComboBox(Width108→102, DisplayMemberPath=Label, SelectedValuePath=Code, SelectedValue Settings.ResolutionPreset)，“AI 翻译”→“翻译字幕”，按钮“默认参数同步到全部任务”→“同步到全部任务”(ToolTip 说明)；EmptyState 文案改通用；Drawer Width 406→438；字幕 tab 全量重写：内封字幕轨道、本地字幕文件区(路径卡+选择本地字幕按钮+清除按钮)、烧录字幕/翻译字幕开关、目标语言下拉(TargetLanguages/Display/Code/SelectedJob.TargetLanguage)、双语开关+上下顺序(BilingualTops)、偏移/断行、字体/字号、主色/副色/描边色(带 Hex2Brush 预览块)/描边粗细/底部边距、颜色格式说明；输出 tab 加 输出分辨率 ComboBox + 说明文字，删除旧“限制最大分辨率”CheckBox（MaxWidth 标签改“最大宽（自定义分辨率）”，已去掉 LimitResolution 勾选）；高级 tab AfterDone 改 AfterDoneChoices(DisplayMemberPath=Label, SelectedValuePath=Code, SelectedValue Settings.AfterDone)。
- [x] SettingsWindow.xaml：编码卡片加 ResBox 输出分辨率下拉(1080 默认说明)+保留最大宽/高+说明文字；字幕卡片加 双语字幕勾选、TargetLangBox/BiTopBox、字符上限文案“默认 60000”、主/副/描边颜色、描边粗细、底部边距、默认本地字幕文件(ExternalSubtitlePath 浏览 OnBrowseSub)。SettingsWindow.xaml.cs：新增 BindChoice(box,items,path,displayPath="Label")，绑定 AfterBox(AfterDoneChoices)、ResBox(ResolutionPresets.All)、TargetLangBox(LanguageCatalog.All,"Display")、BiTopBox(BilingualTops)；新增 OnBrowseSub。MainViewModel 新增 `public static IReadOnlyList<Choice> AfterDoneChoices`。
- [x] Cli.cs：加 --target-lang/--bilingual/--bilingual-top/--resolution/--sub-file + 帮助行。
- [x] 全量编译通过（0 警告 0 错误）。注意：Edit 工具曾把 C# 字符串引号自动替换成中文弯引号（“”）导致 CS1055 等错误——已用 python 脚本恢复；以后编辑 C# 需用 `grep -nP '[\x{201c}\x{201d}]'` 检查（grep 不支持 \x{201c}，用 python 检查脚本 /tmp/findq.py）。
- [x] 截图 tests/results/ui-v4 生成并查看过（ui-light 修复后无重叠；ui-dark 也看过；ui-settings 只看到上半部）。

## 当前未完成需求（最新用户引导 22:2x）
- 用户：软件默认弹窗高度超过笔记本屏幕高度，要调低默认高度；并询问能否自由拉伸窗口大小。
- 待做：MainWindow.xaml Height 880→自适应工作区（如 Min(880, WorkArea.Height-40)），MinHeight 660→约 560、MinWidth 1080→约 960；WindowChrome ResizeBorderThickness=6 已支持拉伸（ResizeMode 默认 CanResize，可显式写 ResizeMode="CanResize" 并确保 DragOver 不挡）。SettingsWindow 同样自适应高度（Height 720→Min(720,WorkArea.Height-60)、MinHeight 520→420），可拉大。
- App.xaml.cs 截图模式 `win.Width=1340; win.Height=880;` 要改成同样 clamp（不超过工作区），否则小屏截图裁切。
- 待办：实测 ModelScope（Qwen/Qwen3.8-Flash-Next，key `<MS_API_KEY 环境变量>` 放环境变量 MS_API_KEY，可在 with_additional_permissions network 下跑 tests/AiProbe 或 CLI）；Ollama 模型 kaelri/hy-mt2:7b-q4_K_M 仍未下完（blobs 里只 1 个 4.6G partial 文件，manifest 空，ollama list 空；server.log 有 "models path not accessible, using default" 但目录存在），未能实测，需在文档如实写「本地 Ollama 实测待补/受阻」或再次尝试。
- README 全面更新；git add/commit/push（remote git@github.com:qqbn2020/ffmpeg-mp4.git main，HEAD e1738c2）；最后 `shutdown /s /t 30`（用户明确要求）。

## 窗口尺寸改动（进行中）
- MainWindow.xaml 已改：Height 800 Width 1280 MinHeight 560 MinWidth 940 ResizeMode="CanResize"。
- SettingsWindow.xaml 已改：Height 640 Width 760 MinHeight 420 MinWidth 560 ResizeMode="CanResize"。
- 还差：1) MainWindow.xaml.cs / App.xaml.cs 里按 SystemParameters.WorkArea 做启动 clamp（Load 前把 Height/Width 压到工作区 92%/86%，居中）；App.xaml.cs 截图模式 `win.Width=1340; win.Height=880;` 也要 clamp（或改为 1280/800）；2) 编 译+重拍截图验证；3) 文档中说明窗口可自由拉伸。

## 命令速查
- 编译：`cd /c/ai/ffmpeg-mp4 && dotnet build src/SubtitleStudio/SubtitleStudio.csproj -c Release -v q`
- 运行 exe：`src/SubtitleStudio/bin/Release/net10.0-windows/SubtitleStudio.exe`
- 截图：`rm -rf tests/results/ui-v4 && "src/SubtitleStudio/bin/Release/net10.0-windows/SubtitleStudio.exe" --shot "tests/results/ui-v4" --demo "C:/迅雷下载"`（输出 ui-empty/ui-light/ui-dark/ui-translate-tab/ui-output-tab/ui-settings .png）
- Python：`"/c/Users/admin/AppData/Local/Qianwen/User Data/qwen-agent/resources/runtimes/python/3.14.6/python.exe"`
- ffmpeg：`C:/ai/ffmpeg-mp4/tools/ffmpeg.exe`
- 翻译测试工具 tests/AiProbe：参数 --engine openai --endpoint https://api-inference.modelscope.cn/v1 --model Qwen/Qwen3.8-Flash-Next --api-key-env MS_API_KEY --srt tests/results/d-canonical-en.srt --batch 2000 --batch-chars 60000 --out tests/results/xxx.json
- 测试视频：C:\迅雷下载\d.mkv（1920×800, 50:38, 1 条字幕轨 [2]英文）、h.mkv（2378×1080, 1:02:45, 42 条字幕轨）

## 待办（已被覆盖，见上）

## 上轮待办（已被覆盖，保留作参考）
1. ~~SrtService~~ 2. ~~JobRunner~~ 3. ~~EncodeService~~ 4. ~~MainViewModel~~ 5-8 见上。

## 状态（22:03 12-31）
- Ollama 正在合并 7B blob（4624648896 字节 partial 已写满，ollama list 仍为空）。拉取进程 proc_43 仍 running。需轮询 `ollama.exe list`。
- 代码尚未开始改新功能；工作区 16 文件未提交（前期改造）。HEAD e1738c2。

## 已确认的代码签名（可直接引用，无需重读）
- ObservableObject: `protected void Raise([CallerMemberName] string? name=null)`, `protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name=null)`.
- RelayCommand(Action<object?> exec, Predicate<object?>? can); `Refresh()`.
- ProcessEx.CaptureAsync(exe, args, ct) -> ProcResult(Code, StdOut, StdErr)；StreamAsync(exe,args,onLine,ct)->int。参数数组走 ArgumentList。
- ProbeService.ProbeAsync(file, ct) -> MediaInfo；仅在无 ffprobe 时 return Error，否则 Ok=true。字幕 stream 解析：Index/Codec/Language(默认"unknown")/Title。
- SubtitleTrack: Index, Language, Title, Codec, Kind(=>Detect), Display; static Detect(lang,title)->"zh-s"/"zh-t"/"en"/"other"; static LanguageName(code)（chi/zho/zh 中文, eng/en 英文, jpn/ja 日文, kor/ko 韩文, fra/fr 法文, deu/de 德文, spa/es 西文, rus/ru 俄文, ""/unknown 未标注，其他原样）。另需扩展 LanguageName 支持 pt/it/ar/th/vi/tr/pl/nl 等（可选）。
- TranslationService.TranslateLinesAsync(IReadOnlyList<string> lines, AppSettings cfg, JobItem? job, IProgress<(int done,int total)>? progress, CancellationToken ct) -> List<string>。内部 BuildPrompt(lines,before,after) 固定写“翻译成简体中文”；cacheScope = $"{engine}|{endpoint}|{model}|chars={maxChars}"；缓存 target 固定 "zh"；Ping(cfg, ct)->(bool ok,string msg) 固定“翻译成简体中文”。
- TranslationCache.Key(model, target, text, salt)。
- SrtService.Parse(file)->List<SrtEntry>; Write(file, entries); Shift(entries, seconds); Clean(line); Wrap(line,maxWidth); Width(s); Sanitize(s); DeleteTree(dir); ExtractAsync(video,outDir,tracks,ct); Predict(tracks); PickSource(tracks,files,manualIndex)；OpenccAsync(input,output,ct)；内部 TimeRegex/TimeSpan Ts。SrtEntry{Index,Start,End,Lines(List<string>)}。
- EncodeService.BuildOutputPath(job,cfg)；RunAsync(job, media, string? srtFile, output, IProgress<EncodeProgress>?, ct)。BuildCommon(job,media,srtFile→实际是字幕路径, out videoArgs,out audioArgs,out muxArgs)；BuildVideoFilter(job,burn,srtFile)：scale min(w,iw):min(h,ih):force_original_aspect_ratio=decrease:flags=lanczos + scale=trunc(iw/2)*2:trunc(ih/2)*2 + format=yuv420p + `subtitles='<esc>':force_style='FontName=..,FontSize=..'`。字幕路径 esc：`/`，替换 `\`->`\\`,`'`->`\'`,`:`->`\:`,空格->`\ `,`,`->`\,`,`[`->`\[`,`]`->`\]`。无 ASS 分支；如需 ass 滤镜须处理路径转义差异（可复用同样 esc）。
- JobRunner.RunAsync(job, Action<Action> ui, CancellationToken ct)：probe → output path → skipExisting → if((job.BurnSubtitle||job.TranslateSubtitle)&&media.Subtitles.Count>0) 提取→PickSource→BuildTargetSrtAsync→ 编码。BuildTargetSrtAsync(job, kind, sourceFile, target, ui, ct)。ZhConvertFile(src,dst)。Logger.Info/Warn/Err/Ok。
- AppSettings：默认 AiModel="kaelri/hy-mt2:7b-q4_K_M"、BatchSize=500、MaxBatchChars=20000、ContextLines=3、ZhMode="builtin"、LimitResolution=true MaxWidth=1920 MaxHeight=1080、SubFont="KaiTi" SubFontSize=20 WrapWidth=50、TargetFormat mp4、VideoCodec libx264、EncodePreset medium、Crf 20、TwoPass true、AudioMode aac、AudioBitrateK 192、Faststart true、KeepMetadata true、Background 等；AfterDone 默认 "toast"，注释说 none/toast/openFolder/sleep/exit（实际 MainViewModel.AfterDoneOptions = none/toast/openFolder/exit）。StorePath = %APPDATA%\SubtitleStudio\settings.json。属性都是 Set(ref _x, value)。
- JobItem：见原文件（331行）。ApplyDefaults(s) 手写字段拷贝 + _isCustom=false + RaiseAll()。RaiseAll 里罗列所有属性名。SettingNames 在 MainViewModel 中列出全部可自定义字段名（用于 IsCustom）。ClampBatch ≤2000；EffBatch(s)（s.BatchSize>0? :500）；EffContext(s)。
- MainViewModel：静态列表 Formats{mp4,mkv,avi,webm,mov,m4v,ts}、Codecs{libx264,libx265,h264_nvenc,hevc_nvenc,copy}、Presets{ultrafast..veryslow}、AudioModes{aac,copy,mp3,ac3,none}、Engines{ollama,openai,off}、AfterDoneOptions{none,toast,openFolder,exit}。SubTrackOptions: 首项"自动（简体 → 繁体 → 英文）"+ tracks.Display；SelectedSubTrack = index+1；AudioTrackOptions 同理。DescribeSubs(j) 生成 SubHint（含 zh-s/zh-t/en/other 分支与目标语言）。OnJobChanged：当 BurnSubtitle/TranslateSubtitle/SubTrackIndex 变时刷新 SubHint。StartAll/StartOne 调 runner.RunAsync，AfterDone() 处理 toast/openFolder/exit（需加 shutdown）。Touch() 设置 IsCustom。PickOutputDir/ PickFiles（OpenFileDialog Filter 视频）。TestAi 调 Ping。
- SettingsWindow.xaml.cs：Bind(FmtBox,Formats,nameof(TargetFormat)); Bind(CodecBox,Codecs,nameof(VideoCodec)); Bind(PresetBox,Presets,nameof(EncodePreset)); Bind(EngineBox,Engines,nameof(TranslateEngine)); Bind(AfterBox,AfterDoneOptions,nameof(AfterDone))。OnBrowseExe 用 Tag 区分；OnSave/OnClose。
- SettingsWindow.xaml 结构：工具/输出与容器/编码默认/字幕与烧录/AI 翻译/界面与批量结束 六个卡片。字幕卡片有“烧录字幕”“翻译成中文”开关，字体/字号/断行宽度/偏移；AI 卡片有引擎/端点/模型/Key、ContextLines/BatchSize/TimeoutSec、MaxBatchChars（文案"默认 20000"）、FallbackOriginal、备用端点/模型；“界面与批量结束”有深色/日志/AfterBox(Width 118)。
- MainWindow.xaml 结构：JobCard 模板；标题栏（AccentGradient 图标+标题+"MKV · 字幕翻译 · 硬字幕压制" Badge；右侧 ThemeBtn/设置/最小化/最大化/关闭）；主工具栏（添加视频/添加文件夹/移除/清空已完成；输出 Dir/浏览/停止/全部开始）；默认参数快捷条（全局默认 Badge + 格式/编码/预设/CRF slider/烧录字幕/AI 翻译/递归子目录 + "默认参数同步到全部任务"）；队列 ListBox + EmptyState（文案"自动提取内封字幕 → 繁体走 OpenCC、其他语言走本地大模型翻译 → x264 压制并硬字幕烧录"过时）+ Drawer(Width 406，4 tab：字幕/翻译/输出/高级)。字幕 tab：SubHint 提示卡、字幕轨道 ComboBox、烧录字幕/翻译成简体中文开关、时间轴偏移/断行宽度、字幕字体/字号、说明文字。翻译 tab：繁体转简体、引擎、端点、模型、每次翻译行数/上下文、caption、Temperature/超时、失败回退原文、测试连接。输出 tab：目标格式/视频编码/编码预设+CRF/限制最大分辨率开关+最大宽/高/目标体积+两遍/faststart/保留元数据/章节/音轨。高级 tab：裁剪/额外参数/本条输出目录/并发/批量结束后/说明。
- MainWindow.xaml.cs：ApplyTheme 设 ThemeBtn.Content 为 dark?"\u2600":"\u263E"；OnToggleTheme；OnOpenSettings；tab 事件 OnTab0..3；OnDrop 拖入；OnDetailClick；RefreshMaxGlyph。EmptyState.Visibility 由 UpdateEmptyState 控制。
- App.xaml.cs --shot：输出 ui-empty.png / ui-light.png / ui-dark.png / ui-translate-tab.png / ui-output-tab.png / ui-settings.png；--demo 目录；--dark 参数。Shot.Save(window,path)。
- Cli.cs：Parse(args) 支持 --key value 与 --flag；已有 --input/--out/--format/--crf/--preset/--parallel/--no-translate/--no-burn/--overwrite/--no-recursive/--ffmpeg/--ffprobe/--engine/--model/--endpoint/--batch/--batch-chars/--context/--zh-mode。用 AppSettings.Load() 复制，最后不回写。JobItem job = new(settings, f, root) 后直接 RunAsync。
- tests/AiProbe/Program.cs：用 SrtService.Parse/Write、TranslationService.TranslateLinesAsync(lines,cfg,null,new Progress<(int,int)>,ct)；cfg = new AppSettings{TranslateEngine=engine,AiEndpoint, AiModel, AiApiKey, BatchSize, MaxBatchChars, ContextLines, TimeoutSec, Temperature=0.1, FallbackOriginal=true, BackupEndpoint=""}。此调用签名必须保持兼容（可在末尾追加可选参数，不能破坏现有调用）。
- Themes: Accent 浅 #2563EB/深 #4C8DFF；控件字体 UiFont="Microsoft YaHei UI, Microsoft YaHei, Segoe UI"；IconFont="Segoe MDL2 Assets"；CaptionButton 在 Controls.xaml 171 行，CloseButton 192 行，SegmentTab 386 行。
- README.md 139行：描述旧默认（500 行/20000 字符、默认 1.8B、空状态等），需要全面更新。

## 新功能实现方案（本次要全部落地）
1. 目标语言：新增 `TargetLanguage`（AppSettings 默认 "zh-Hans"；JobItem 可覆盖，null/空则跟随全局）。支持列表（简码供 UI/CLI）：zh-Hans 简体中文、zh-Hant 繁体中文、en English、ja 日本語、ko 한국어、es Español、fr Français、de Deutsch、ru Русский、pt Português、it Italiano、ar العربية、th ไทย、vi Tiếng Việt、tr Türkçe。TranslationService.BuildPrompt 加入目标语言名（“翻译成{目标语言}”），cacheScope/缓存 target 含目标语言；Ping 用目标语言。需要语言名映射工具类（可放 Models/LanguageCatalog.cs 或 TranslationService 内静态映射）。
2. 语言一致跳过翻译：判断源字幕语言（SubtitleTrack.Kind / Language 码 / 手动外部字幕文件的语言判定）是否与目标语言一致。规则：目标 zh-Hans → 源 zh-s 视为一致，跳过翻译（仍可用内置词典处理 zh-t→zh-Hans？注意：若目标 zh-Hans 而源 zh-t 且关闭了翻译，则繁转简走内置词典）；目标 zh-Hant → 源 zh-t 一致；目标 en → 源 en 一致；其他目标语言 → 源 language 码以目标主码开头（如 ja/jpn、ko/kor、es/spa…）则一致。一致时 UI 提示“源字幕已经是目标语言，无需翻译”，JobRunner 跳过翻译直接原样（必要时繁简转换），并记录日志。
   - 外部字幕文件（本地 srt/ass）：按文件名/内容推断语言：解析文件名中 .zh/.chs/.cht/.en/.eng/.ja/.jp/.jpn/.ko/.kor…；或 SubtitleTrack.Detect 无法判 → 用文件名/内容（CJK 字符、假名、韩文、西里尔、拉丁）简单启发式。若无法判定且目标与推断不符 → 翻译。外部字幕无需提取 ffmpeg，直接把文件复制/解析（SRT 用 Parse；ASS/SSA 需转 srt：用 ffmpeg -i file.srt 也可，或内置简易 ASS 解析）。简化：本地文件支持 .srt 直接读；.ass/.ssa 用 ffmpeg 转 srt（ffmpeg -y -i input.ass output.srt）。
3. 双语字幕：新增 `BilingualSubtitle`（默认 false）、`BilingualTop`（默认 "primary" 即主/译文在上；可选 "secondary" 原文在上）、`BilingualSecondLanguage`（第二语言，默认 "en" 或 "auto=源语言"）。最简实现：主字幕 = 目标语言（翻译后或原样），副字幕 = 源语言原文（或第二语言译文）。输出为多行 SRT：每条时间轴，把两行文本按上下顺序作为两行 Lines（需确保 SRT 渲染器/ffmpeg 会按两行显示；libass 对 SRT 多行会显示两行，但字号相同）。更好的做法：生成 ASS 文件用样式区分主副字号/颜色（PrimaryColour/OutlineColour 方案），如摘要所述：ASS 样式 PrimaryColour=译文色、OutlineColour=原文色、Alignment=2、MarginV≈字号×1.9，原文以 \N 追加在译文下方（或反向）。为简化和稳妥：用 SRT 多行（2 行）即可，配合 Wrap 断行；但两者同字号，可接受。若时间允许可用 ASS。本次先做 SRT 多行，确保每行不超宽；主副顺序由 BilingualTop 决定。双语触发条件：BilingualSubtitle=true 且存在源文本与译文不同，即主=target、副=source(原文，经清洗) 或副=第二语言译文（若 BilingualSecondLanguage 非 auto 且非源语言，需再翻译一次，成本高；默认 auto=原文）。
   - UI：字幕 tab 增加“双语字幕”开关 + “第二语言（原文/English 等）”下拉 + “谁在上面”下拉（目标语言在上 / 原文在上）；翻译 tab 或字幕 tab 增加目标语言下拉。
4. 分辨率：已有 LimitResolution/MaxWidth/MaxHeight（默认 1920x1080）。新增 `ResolutionPreset`（AppSettings & JobItem）：值 "source"（原画不限）/ "2160"/"1440"/"1080"/"720"/"480"，默认 "1080"。当 LimitResolution=true 且 preset != source 时令 MaxWidth/MaxHeight 为对应值（1080→1920x1080；720→1280x720；480→854x480；1440→2560x1440；2160→3840x2160）。UI：输出 tab 与快捷条加“分辨率”下拉（原画/4K/2K/1080p/720p/480p，默认1080p）；设置页同步。保持 LimitResolution/MaxWidth/MaxHeight 兼容（预设变化时写回或运行时解析）。在 EncodeService/JobRunner 用 EffWidth/EffHeight 计算（若 preset 非 source 用表值）。简单：JobItem 加 `ResolutionPreset` 字符串；EncodeService.BuildVideoFilter 里计算 w/h：preset 优先于 MaxWidth/MaxHeight。
5. 外部本地字幕文件：JobItem 加 `ExternalSubtitlePath`（默认空）；AppSettings 加 `ExternalSubtitlePath` 默认空（全局默认可选，但一般单条设置）。UI 字幕 tab 加“字幕来源”区域：显示当前外部文件路径 + “选择本地字幕…”按钮 + “清除”按钮（用 OpenFileDialog 过滤 *.srt;*.ass;*.ssa;*.vtt）。JobRunner：若 job.ExternalSubtitlePath 非空且文件存在 → 跳过 ffmpeg 提取与 PickSource，直接用该文件；语言由文件名/内容推断；否则原逻辑。CLI 加 --sub-file。MainViewModel 加命令 PickSubtitleFile / ClearSubtitleFile，需要 MainWindow.xaml.cs 或 vm 里 OpenFileDialog（vm 已 using Microsoft.Win32）。
6. AfterDone 加 "shutdown"（关机）：MainViewModel.AfterDoneOptions 加 "shutdown"；AfterDone() case "shutdown" → 执行 shutdown.exe /s /t 60（或直接 /s /t 0？给用户 60 秒缓冲并提示）。System.Diagnostics.Process.Start("shutdown", "/s /t 60 /c \"字幕压制工作台：任务已全部完成，60 秒后关机\""）。README 说明。
7. 默认在线批量调大：AppSettings 默认 BatchSize=2000、MaxBatchChars=60000（Ollama 不受影响仍逐行）；SettingsWindow 文案“默认 20000”→“默认 60000”；MainWindow ToolTip 同步；README 同步。JobItem EffBatch 默认回退 500→2000。
8. UI 美化/简化：
   - 空状态文案改为“自动提取内封字幕或使用你的字幕文件 → 中文/日文/英文等目标语言 AI 翻译 → 压制并烧录硬字幕”之类准确文案。
   - 深色主题月亮图标 ThemeBtn：用 Accent 色/更亮颜色，或 OnToggleTheme 中同时设 Foreground；也可在 ApplyTheme 改 Content 为 \uE706/\uE793 类。至少设 Foreground="{DynamicResource Text1Brush}" 提升对比。
   - 默认参数快捷条加入“分辨率”下拉（默认1080p），保持简洁；“AI 翻译”改“翻译字幕”；说明文字精简。
   - 翻译/字幕 tab 文案精简，减少密集长说明（用户要功能简单）。
   - 可能调整 Accent 深色为更亮 #5B9BFF；保持浅色。
9. CLI 新增：--target-lang <code>、--bilingual（flag 或 --bilingual on/off? 简单 flag 开）、--bilingual-top primary|secondary、--bilingual-lang auto|en|…、--resolution 1080|720|480|2160|1440|source、--sub-file 路径。
10. 文档：README 全面更新（新功能、默认值 2000/60000、实测数据表：ModelScope Qwen3.8 888行1批2HTTP 99.76s、945行1批1HTTP 102.89s；Ollama hy-mt2 7B 逐行实测数据（待测）、截图 ui-v4）。
11. 构建：dotnet build src/SubtitleStudio/SubtitleStudio.csproj -c Release；测试 tests/AiProbe 也要能编译。
12. --shot 截图到 tests/results/ui-v4/；Read 查看并核对 UI。
13. git add 相关文件（不含 Assets/*.bin、tests/results 大文件除非需要？tests/ 目前 ?? 未跟踪；可把 tests/AiProbe 与 work-notes 也提交？之前 tests/ 未跟踪；查 .gitignore 再决定）+ commit + push（git@github.com:qqbn2020/ffmpeg-mp4.git main）。
14. 关机：任务最后执行 `shutdown /s /t 60`（需先确保 push 成功；告知用户即将关机）。注意用户可能不希望等很久；用 `/s /t 30`。

## 语言名映射（建议放 Models/LanguageCatalog.cs）
code -> (中文名, 英文名, 主码)
zh-Hans: 简体中文 / Simplified Chinese / zh
zh-Hant: 繁體中文 / Traditional Chinese / zh-Hant
en: English / English / en
ja: 日本語 / Japanese / ja
ko: 한국어 / Korean / ko
es: Español / Spanish / es
fr: Français / French / fr
de: Deutsch / German / de
ru: Русский / Russian / ru
pt: Português / Portuguese / pt
it: Italiano / Italian / it
ar: العربية / Arabic / ar
th: ไทย / Thai / th
vi: Tiếng Việt / Vietnamese / vi
tr: Türkçe / Turkish / tr
UI 显示可用 "简体中文"、"English"、"日本語" 等本地名；内部 code 用上表。

## 源语言判定与一致规则
- 内部源语言码：由 track.Kind：zh-s→zh-Hans，zh-t→zh-Hant，en→en；other→ track.Language 码规范（jpn→ja, kor→ko, spa→es, fra→fr, deu→de, rus→ru, por→pt, ita→it, ara→ar, tha→th, vie→vi, tur→tr；无标签→按标题/unknown）。
- 一致：规范后源码 == 目标码；或同主码（zh-Hans 与 zh-Hant 不算一致，因为简体/繁体不同 → 需要转换/翻译）。目标 zh-Hans 且源 zh-t：若 ZhMode=builtin/opencc 则本地繁转简后视为一致（不需 AI 翻译）；若 ZhMode=ai 则交给大模型翻译（其实只是转简）。
- 一致时：不调用 AI，日志“源字幕已是目标语言，跳过翻译”。
- 不一致且 TranslateSubtitle=false：保持原文烧录（现有行为）。
- 不一致且 TranslateSubtitle=true：AI 翻译到目标语言。
- 外部字幕：用 `ExternalSubtitleLanguage` 自动判定（文件名/内容启发式），若判为 und 则视为不一致（翻译）。若目标 zh-Hans 且判定 zh-t：走本地繁转简。
- 双语：主文=目标语言文本；副文=原文（源语言）；顺序 BilingualTop：primary(默认，目标在上) / secondary(原文在上)。双语时断行分别对主副各自 Wrap。每 SrtEntry.Lines 先放 top 行再放 bottom 行（原文/译文保持整条）。若主副相同（源==目标）则不做双语（避免重复）。

## 需要修改的文件清单
1. src/SubtitleStudio/Models/LanguageCatalog.cs（新建）
2. src/SubtitleStudio/Models/AppSettings.cs：TargetLanguage="zh-Hans"、Bilingual=false、BilingualTop="primary"、ResolutionPreset="1080"、ExternalSubtitlePath=""、AfterDone 注释加 shutdown；默认 BatchSize=2000（或保留500? 用户要减少调用次数→2000）、MaxBatchChars=60000；加 IsZhTarget 辅助（JsonIgnore）。
3. src/SubtitleStudio/Models/JobItem.cs：加 TargetLanguage?/Bilingual/BilingualTop/ResolutionPreset/ExternalSubtitlePath/EffTargetLanguage(s)/EffResolution(s)/EffBilingual(s)/EffBilingualTop(s)；ApplyDefaults 拷贝；RaiseAll 加入属性名；ClampBatch 默认回退2000。
4. src/SubtitleStudio/Services/TranslationService.cs：BuildPrompt 接 targetLanguage 参数；cacheScope 与缓存 target 含目标语言；TranslateLinesAsync 末尾可选 targetLanguage（默认 "zh-Hans"）以兼容 AiProbe；Ping 使用 cfg.TargetLanguage。
5. src/SubtitleStudio/Services/SrtService.cs：新增 DetectLanguageFromFile(path, text?) 和 ASS→SRT 转换（用 ffmpeg 或内置解析）；BuildBilingual 合并辅助；Wrap 已够用。
6. src/SubtitleStudio/Services/JobRunner.cs：外部字幕分支；语言判定与一致跳过；目标语言传递；双语输出；繁转简仅在 zh-Hant→zh-Hans 时；更新 SubHint。
7. src/SubtitleStudio/Services/EncodeService.cs：分辨率 preset 计算；字幕路径仍 SRT 即可（双语多行 SRT 由 libass 渲染两行）；可选 ASS 样式。注意 JobItem.EffWidth/Height 或 Encode 内计算。
8. src/SubtitleStudio/ViewModels/MainViewModel.cs：新增选项集合 TargetLanguages(显示名+code)、ResolutionPresets、BilingualLangs、BilingualTops；命令 PickSubtitleFile/ClearSubtitleFile；AfterDoneOptions 加 shutdown；DescribeSubs 更新（目标语言、跳过、双语、分辨率）；OnJobChanged 监听新属性刷新 SubHint；SettingNames 加入新字段；StartAll/StartOne 前对 JobItem 应用 target？(Eff 即可)。
9. src/SubtitleStudio/MainWindow.xaml：快捷条加分辨率下拉；Drawer 字幕 tab 加目标语言、双语开关/上下顺序/第二语言、本地字幕选择；输出 tab 分辨率 preset；简化旧文案；EmptyState 文案更新；ThemeBtn 颜色修正；翻译 tab 文案更新（默认 60000）。
10. src/SubtitleStudio/MainWindow.xaml.cs：允许本地字幕选择事件（若放 xaml.cs 则用 OpenFileDialog）；ThemeBtn foreground。
11. src/SubtitleStudio/SettingsWindow.xaml：字幕卡片加目标语言/双语/默认分辨率；AI 卡片 MaxBatchChars 文案“默认 60000”+ BatchSize 提示；界面卡片 AfterBox 自动含 shutdown。SettingsWindow.xaml.cs 绑定新 ComboBox（TargetLangBox/ResBox/BilingualLangBox/BilingualTopBox）。
12. src/SubtitleStudio/Cli.cs：新增参数。
13. tests/AiProbe/Program.cs：可选加 --target 参数，保持兼容。
14. README.md 更新。
15. Tests/results/work-notes.md 保持。

## 约束/环境
- Bash 前 unset 代理；联网需 with_additional_permissions network。
- Python: "/c/Users/admin/AppData/Local/Qianwen/User Data/qwen-agent/resources/runtimes/python/3.14.6/python.exe"
- 密钥仅环境变量，不写文件。
- 用户最终要求：搞完更新文档、推送代码、关机。
- UI 阶段截图用 `--shot tests/results/ui-v4 --demo C:/迅雷下载` 或 samples；用 Read 查看 PNG。
- ffmpeg 路径 C:/ai/ffmpeg-mp4/tools/ffmpeg.exe。

## 实测数据（已有，写 README）
- ModelScope Qwen/Qwen3.8-Flash-Next（enable_thinking=false）：d.mkv 888行/26690字符 → 计划1批（最大887行/33741字符）、实际2次HTTP（1主批+1次缺行补漏）、99.76s、返回888行、中文886行、回退0、译文约9018中文字符（0.338倍）、最长行28字符；h.mkv 945行/23172字符 → 1批、1次HTTP、102.89s、945行全中文。
- 参数：BatchSize=2000、MaxBatchChars=60000 才能在 d/h 上做到整片 1 批。
- Ollama hy-mt2 7B 实测待补（模型合并中）。

## 全部用户需求
1. 魔搭 API 测字幕翻译，尽量一次翻译最多字幕文字、减少接口调用次数。
2. 本地 Ollama hy-mt 7B 也测，机器差只能一行一行翻译。
3. 测试视频用 C:\迅雷下载 下 mkv 自带软字幕。
4. 模型适合翻译、关闭思考模式。
5. UI 配色重调、功能逻辑检查优化；UI 好看、功能简单。
6. 分辨率可设（默认1080）。
7. 双语字幕、可设上下顺序。
8. 可手动选本地字幕文件。
9. 目标翻译语言可选其他语言。
10. 源语言与目标一致跳过翻译。
11. 通用压制字幕软件，小白都会用。
12. 完成后更新文档、推送代码、关机。

## 进度 v4（22:35 12-31）
- [x] 窗口尺寸自适应：MainWindow.xaml Height=800 Width=1280 MinHeight=560 MinWidth=940 ResizeMode=CanResize；SettingsWindow.xaml Height=640 Width=760 MinHeight=420 MinWidth=560 ResizeMode=CanResize；MainWindow.xaml.cs 加 FitToWorkArea()（SourceInitialized 触发，宽≤工作区94%、高≤90%，居中）；SettingsWindow.xaml.cs 同（92%/86%）；App.xaml.cs 截图模式 1280×800。截图 ui-v6 验证正常。
- [x] Cli.cs 加 --api-key-env（从环境变量读 Key，不落盘）。
- [x] 分辨率选项文案：source 标签改“原视频分辨率（不缩放）”，Normalize 增加 原视频/原视频分辨率/same 别名；MainWindow.xaml 与 SettingsWindow.xaml 说明文案同步。
- [x] 端到端实测（魔搭 Qwen/Qwen3.8-Flash-Next）：
  - clip2（90秒，本地 SRT 843 行/31999 字符）：1 主批 842 行 89.3s + 补漏 14 行 1.9s → 843/843，生成 833 条双语 ASS，输出 1920×800（1080p 上限不放大）。
  - clip4（50秒，本地 SRT 944 行→888 待译，缓存命中 840 行，1 次请求 47 行 5.7s）：--resolution 720 → 输出 1280×532，双语硬字幕烧录确认（中文上/英文下），抽帧 out4/f_8.png 可见。
  - 教训：切片片段前 90 秒内封字幕多为“♪”，清洗后为空 → 日志“字幕解析后为空，将不烧录字幕”，属正常行为。
- [x] README.md 全面重写（新功能、实测表、窗口尺寸、CLI 参数、已知限制）。
- [x] .gitignore 增加 tests/**/bin|obj、tests/.runtime、tests/results/e2e、*.json、ui-*、h-probe、copy-fixed、audio-fixed。
- [ ] Ollama kaelri/hy-mt2:7b-q4_K_M：拉到 99% 卡住（partial 4624648896 字节，manifest 空，ollama list 空），proc_171 仍在跑；若最终未完成，README 已如实写“7B 逐行实测待补”。
- [ ] git add/commit/push + shutdown /s /t 30。

## 进度 v5（2026-01-01 10:30）
- [x] 按用户引导改装腾讯混元 Hy-MT3-7B-GGUF（魔搭 Tencent-Hunyuan/Hy-MT3-7B-GGUF）：
  - 下载 Hy-MT3-7B-Q4_K_M.gguf（5,145,531,232 字节，sha256 e08a5098918c6615e1a84fbe714637237bfdc832e17761bdde4bb65878eb17c9 与官方一致），经 Modelfile ollama create hy-mt3:7b-q4_K_M 注册成功（7.5B / Q4_K_M）。
- [x] 关键发现：hy-mt 系列只认官方模板，中文指令/编号批量指令→返回空串（eval_count=1）；官方英文 "Translate the following text into … Note that you should only output the translated result without any additional explanation:" 正常。带语境用官方 [Background Information]/[Source Text] 模板。
- [x] TranslationService.cs：+IsHunyuan()（模型名含 hy-mt/hunyuan 时走官方模板）；+带语境背景信息模板；Ollama 超时 Math.Max(cfg.TimeoutSec, 180)；+ScrubAnswer()（清 ｜hy_...｜ 标记/半截尖括号/角色扮演/未翻译英文）；cacheScope 末尾加 p3 提示词版本，旧缓存失效。
- [x] LanguageCatalog.cs：+EnglishName()。
- [x] 默认模型名：AppSettings _aiModel="hy-mt3:7b-q4_K_M"；SettingsWindow 推荐文案更新；settings.json 也改了 AiModel=hy-mt3:7b-q4_K_M、TimeoutSec=60。
- [x] 实测（ol-clip.mkv 17s/12 行，--bilingual --resolution 720）：
  - hy-mt2:7b（旧）：12 行里 7 行空响应/超时回退原文，2m49s；chinese prompt 空串。
  - hy-mt3:7b 无语境：12/12 成功 1m24s，首行 17.9s 冷加载。
  - hy-mt3:7b 官方背景信息模板带语境：12/12 成功 1m42s，4.0~8.4s/行，译文更贴原文；双语硬字幕烧录确认（中文上/英文下）。
- [x] README 更新（Hy-MT3-7B-GGUF 下载/导入命令、实测表、提示词说明、超时说明）。
- [x] git commit bfdf814 + push origin main 成功（git config user.name/email 设为 qqbn/1445023846@qq.com；push 要 HOME=/c/Users/admin 才能读到 .ssh）。
- [ ] shutdown /s /t 30。
