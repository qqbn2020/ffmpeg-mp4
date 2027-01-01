# 字幕压制工作台（SubtitleStudio）

Windows 桌面工具，把「视频 → 提字幕 / 选本地字幕 → 翻译成你要的语言 → 压制并烧录硬字幕」这条流水线做成可视化界面：**批量 MKV/MP4 → 提取内封字幕或手动选择本地字幕 → 同语言不翻译、其他语言 AI 翻译 → 可选双语字幕 → x264 压制并烧录硬字幕**。

界面采用「顶部工具栏 + 任务卡片列表 + 右侧详情抽屉」，**默认浅色主题、可切深色**。小白也能用：把视频拖进窗口 → 选好目标语言和分辨率 → 点「全部开始」。窗口默认尺寸会按屏幕可用区域自动收窄，笔记本小屏不会超出屏幕；窗口四边都可以拖动自由拉伸大小。

## 零安装：FFmpeg 与繁简词典都在 exe 里

拿一个 `publish\SubtitleStudio.exe` 双击就能用，不需要装 FFmpeg、不需要装 OpenCC、不需要配 PATH。

- **内置 FFmpeg**：`ffmpeg.exe` / `ffprobe.exe` 用 Brotli 压缩后作为托管资源嵌进 exe（210MB → 76MB）。首次运行时释放到
  `%LOCALAPPDATA%\SubtitleStudio\bin\`，之后直接复用。GUI 在窗口打开后异步释放并在状态栏显示进度（释放完成前「开始」按钮不可点）；CLI 同步释放。
- **查找顺序**：设置/命令行显式指定 → 程序目录及上层目录的 `tools\` → **内置释放目录** → 系统 PATH。
  也就是说：想升级到更新的 FFmpeg，只要把新的 `ffmpeg.exe`/`ffprobe.exe` 丢进 exe 旁边的 `tools\` 目录，内置版本会自动让位。
- **内置繁简词典**：繁→简不再依赖 `opencc.exe`。词典是 OpenCC 官方对照表（源表 `TSCharacters` 3512 条 + `TSPhrases` 477 条，去掉自映射与多字条目后**实际生效 3156 单字 + 351 词组**；Apache-2.0，见根目录 `NOTICE-OpenCC-Data.txt`），压缩后仅 22KB，直接打进 exe，内存查表毫秒完成，**绝对不会改动字幕行数**。词组表专门解决一对多歧义：`頭髮→头发`、`發現→发现`，但 `乾坤`/`乾隆` 里的「乾」保持不变。
- **三种繁转简方式**（抽屉「翻译」页 / 设置页 / `--zh-mode`）：
  | 方式 | 说明 |
  |---|---|
  | `builtin`（默认） | 内置词典，零依赖、瞬时、行数绝对安全 |
  | `opencc` | 已安装 OpenCC 时用它（地区词表更全）；不可用自动回退内置词典 |
  | `ai` | 交给大模型，顺句更自然、能顺手把粤语口语写成普通话，但慢且需要 Ollama 在跑 |

重新生成内置资源（改完 FFmpeg 版本后执行一次；`.bin` 不入库，GitHub 有 100MB 单文件限制）：

```powershell
$asm = "C:\ai\ffmpeg-mp4\src\SubtitleStudio\Assets"; New-Item -ItemType Directory -Force -Path $asm | Out-Null
Add-Type -AssemblyName System.IO.Compression
foreach ($n in 'ffmpeg','ffprobe') {
  $in = [IO.File]::OpenRead("C:\ai\ffmpeg-mp4\tools\$n.exe"); $out = [IO.File]::Create("$asm\$n.bin")
  $br = New-Object IO.Compression.BrotliStream($out, [IO.Compression.CompressionMode]::Compress, $true)
  $in.CopyTo($br); $br.Dispose(); $out.Dispose(); $in.Dispose()
}
# Assets 下有 .bin 时 csproj 会自动嵌入；没有就是不含引擎的瘦身版（仍走 tools\/PATH）
```


## 功能

- **队列化批量**：拖拽或选择文件 / 文件夹（可递归），同一目录结构镜像到输出目录；输出已存在自动跳过。
- **单条独立设置**：抽屉里按视频单独覆盖格式、编码器、CRF、输出分辨率、目标体积（两遍编码）、双语字幕、目标语言、本地字幕、音轨、裁剪、额外参数。
- **全局设置与单条设置分离**：所有能设的东西都在「设置」（窗口右上角齿轮，全局默认，保存到 `%APPDATA%\SubtitleStudio\settings.json`）里有一份；同时在每条视频的右侧抽屉里能单独覆盖。**单条覆盖全局**，抽屉底部「重置为全局默认」一键还原。
- **字幕来源三种**：
  1. 自动提取内封字幕轨（默认按 `简体 → 繁体 → 英文(非 SDH) → 其他最大文件` 选源，也可在字幕页手动指定轨道）；
  2. **手动选择本地电脑上的字幕文件**（字幕页「选择本地字幕…」，支持 `.srt / .ass / .ssa / .vtt`，非 SRT 自动转 SRT）；
  3. 设置页可指定一个「默认本地字幕文件」，所有视频共用（未单独指定时生效）。
- **目标语言可选 15 种**：简体中文、繁體中文、English、日本語、한국어、Español、Français、Deutsch、Русский、Português、Italiano、العربية、ไทย、Tiếng Việt、Türkçe（默认简体中文）。
- **同语言不翻译**：自动识别源字幕语言（内封轨标签 + 文件名/内容启发式），**源语言与目标语言一致时直接跳过 AI 翻译**，日志/卡片提示「已是X，无需翻译」。繁→简在目标为简体时走本地繁简词典（秒级、免费），不调用 AI。
- **双语字幕**：可开「双语字幕」，副标题保留原文；顺序可选 **目标语言在上（默认）或原文在上**。主/副字幕分别有颜色、字号差（副标题小 3 号），可设描边颜色与粗细、距底部边距。双语时主副各自按显示宽度断行。
- **输出分辨率可设**：`原视频分辨率（不缩放）`、`4K·2160p`、`2K·1440p`、`1080p（推荐，默认）`、`720p`、`480p`；也可在设置里用「最大宽/高」自定义上限。**不放大**：原片比目标小则保持原尺寸（例如 1920×800 的片子选 1080p 仍是 1920×800，选 720p 得到 1280×532）。
- **翻译批量与上下文**（可只改当前这条视频，留空跟随全局）：
  - **在线 OpenAI 兼容 API**：默认每次最多 2000 行且 60,000 原文字符，行数与字符任一达到上限才分包；`单批最大字符数` 可在设置页调整（1000~100000），**尽量一次翻译最多字幕、减少接口调用次数**。实测整片 888 行/26,690 字符只发 1 个主请求 + 1 次缺行补漏。
  - **本地 Ollama**：为低配机器固定逐行翻译，即使把批量值调大也不会并发或整批发送。
  - `上下文（前后各 N 行）`：每次请求把目标行前后 N 行原文作为语境参考，解决代词、称谓断层；填 0 不带。
  - 批量请求强制按「1. 2. 3.」编号回写，解析按编号回填；在线缺行合并为一次补漏请求，整批失败自动二分；缓存键含引擎、端点、模型、原文与批量/上下文指纹及目标语言。
- **关闭思考模式**：Ollama `/api/generate` 固定 `think=false`；ModelScope/Qwen 请求同时发送 `enable_thinking=false` 与 `chat_template_kwargs.enable_thinking=false`。在线推荐 `Qwen/Qwen3.8-Flash-Next`。
- **压制**：`libx264/libx265/nvenc/copy`、preset、CRF、`scale` 等比缩放 + `yuv420p`、`ass` 滤镜烧录（字体/字号/颜色/描边/边距/双语样式）、AAC/复制音轨、`+faststart`、元数据/章节开关、两遍编码目标体积。
- **进度与日志**：实时进度与速度、剩余时间；日志面板可一键复制，同时落盘。
- **批量结束动作**：提示 / 打开输出目录 / 关机 / 退出 / 无。

## 实测：在线翻译（ModelScope API-Inference）

环境：本机 i5-8250U / 16GB；模型 `Qwen/Qwen3.8-Flash-Next`（非思考），`enable_thinking=false`；`BatchSize=2000`、`MaxBatchChars=60000`、`Temperature=0.1`、上下文前后各 2 行、失败回退原文。测试素材为 `C:\迅雷下载` 下的 `d.mkv`（1920×800，50:38，内封 1 条英文字幕）与 `h.mkv`（2378×1080，01:02:45，内封 42 条字幕）。

| 视频 | 字幕行数 / 原文字符 | 实际请求数 | 耗时 | 结果 |
|---|---|---|---|---|
| `d.mkv`（整轨） | 888 行 / 26,690 字符 | 2 次 HTTP（1 主批 887 行 + 1 次补漏 1 行） | 99.76s | 888/888 行返回，886 行中文，0 回退 |
| `h.mkv`（整轨） | 945 行 / 23,172 字符 | 1 次 HTTP（单批 945 行） | 102.89s | 945/945 行全中文 |
| `d.mkv` 90 秒片段（本地 SRT，843 行待译） | 843 行 / 31,999 字符 | 1 主批 842 行 + 1 次补漏 14 行 | 89.3s + 1.9s | 843/843 行完成，生成 833 条双语硬字幕 |

> 说明：`h.mkv` 的 42 条字幕轨里实际选中的一条共 945 行（`d.mkv` 整轨 888 行）；上表数据来自 `tests/results/ms-*.json` 实测记录（`tests/AiProbe` 工具）。减少调用次数的关键就是**把在线批量上限调大**（默认 2000 行 / 60000 字符），整片只需一次请求。

**缓存**：命中缓存的行不再请求。第二次跑同一片子（换了片段但有大量重复行）时实测命中 840 行，只剩 47 行发请求（5.7s 完成）。

## 实测：端到端压制（双语 + 硬字幕 + 缩放）

用 CLI 在同一片段上跑完整流水线（`--sub-file` 指定本地字幕、`--target-lang zh-Hans`、`--bilingual`、`--resolution 720`）：

- 输出 `1280×532`（720p 等比、未放大），双语硬字幕烧录成功：中文在上（`{\fs..}` 小一号）、英文原文在下，画面确认。
- 未开启缩放（选 1080p）时 1920×800 的源片保持 `1920×800`（不放大）；选「原视频分辨率（不缩放）」则不做 scale 滤镜。
- 双语字幕为 ASS 样式文件：PlayResX/PlayResY=512×288，主行 `Default` 样式，副行在 `\N` 后追加内联字号与颜色标签，主/副颜色来自设置。

## 本地混元翻译模型（Ollama）

推荐 **Hy-MT3-7B**（腾讯混元第三代翻译专用模型，102 种语言，7.5B、Q4_K_M 约 5.15GB）。
Ollama 官方库里没有它，需要从魔搭下载官方 GGUF 后手动导入：

```powershell
# 1) 下载 GGUF（魔搭直连，约 5.15GB，本机约 1 分钟）
curl.exe -L -o Hy-MT3-7B-Q4_K_M.gguf `
  "https://modelscope.cn/models/Tencent-Hunyuan/Hy-MT3-7B-GGUF/resolve/master/Hy-MT3-7B-Q4_K_M.gguf"
# SHA256 应为 e08a5098918c6615e1a84fbe714637237bfdc832e17761bdde4bb65878eb17c9

# 2) 写 Modelfile 并导入 Ollama（导入时直接用 GGUF，不重复占磁盘）
@"
FROM ./Hy-MT3-7B-Q4_K_M.gguf
PARAMETER top_p 0.6
PARAMETER top_k 20
PARAMETER repeat_penalty 1.05
PARAMETER temperature 0.7
PARAMETER num_predict 4096
"@ | Set-Content .\Modelfile -Encoding UTF8
& "$env:LOCALAPPDATA\Programs\Ollama\ollama.exe" create hy-mt3:7b-q4_K_M -f Modelfile
& "$env:LOCALAPPDATA\Programs\Ollama\ollama.exe" list
```

轻量替代：`kaelri/hy-mt2:1.8b-q4_K_M`（1.1GB，`ollama pull` 可直接拉）在纯 CPU 上更快，但译文准确度不如 Hy-MT3-7B。

**提示词要按混元官方模板来**：这类翻译专用模型只认官方指令，软件已自动适配（模型名含 `hy-mt`/`hunyuan` 时启用）：
无上下文时 `Translate the following text into Simplified Chinese. Note that you should only output the translated result without any additional explanation:`，有前后语境时用官方「Background Information / Source Text」模板；**中文指令或带编号的批量指令会让它直接输出空串**。

本机实测（i5-8250U / 16G / 核显，纯 CPU，`think=false`，`num_ctx=8192`）：

| 模型 | 单行（热） | 端到端 | 结果 |
|---|---|---|---|
| `hy-mt2:7b-q4_K_M` | 3.3~19.8s，12 行里 7 行空响应/超时 | 12 行需 2m49s，7 行回退原文 | 中文指令与带上下文提示词下大量输出空串、残留 `｜hy_...｜` 标记 |
| `hy-mt3:7b-q4_K_M`（官方英文模板 + 带语境） | 4.0~8.4s | 12 行 1m42s，12/12 成功、0 回退 | 译文通顺，双语硬字幕烧录确认（中文在上/英文下） |

补充：Hy-MT3-7B 冷启动首行约 25s；`hy-mt3` 在“只有上文一句”的官方背景信息模板下比不带语境更贴原文（如 `Survived by her loving husband…` 从“幸存下来”改为“抚养长大”）。软件对本地 Ollama **固定逐行**发送（`batch=1`）并把单请求超时放宽到 180s，避免 7B 冷加载被 20s 默认超时打断。

跑一遍完整流水线：

```powershell
C:\ai\ffmpeg-mp4\publish\SubtitleStudio.exe --cli --input D:\mkv --out D:\mp4 `
  --engine ollama --model hy-mt3:7b-q4_K_M --batch 1 --context 2
```

## 目录

```
src/SubtitleStudio/          WPF 工程
  Themes/Theme.Light.xaml     浅色主题令牌
  Themes/Theme.Dark.xaml      深色主题令牌（与浅色同 key，换肤只换字典）
  Themes/Controls.xaml        控件样式（按钮/输入/下拉/开关/进度条/滚动条/卡片列表）
  Models/AppSettings.cs       全局默认可绑定设置
  Models/JobItem.cs           单条任务（覆盖全局）
  Models/LanguageCatalog.cs   语言清单（15 种）、双语顺序、分辨率预设
  Services/                   ToolPaths / BundledTools / ZhConvert / Probe / Srt / Translation / Encode / JobRunner / Logger
  Assets/                     内置资源（*.bin，构建期生成、不入库）：ffmpeg、ffprobe、繁简词典
  ViewModels/MainViewModel.cs 队列、并发闸门、统计、命令
  Cli.cs                      无界面模式
  SettingsWindow.xaml         全局设置（工具 / 输出与容器 / 编码 / 字幕与烧录 / AI 翻译 / 界面与结束动作）
tools/                        可选：想用自己版本的 ffmpeg/ffprobe/opencc 才放这里（不入库）
samples/                      测试素材：season01 带英文内封字幕、tw 带繁体内封字幕
tests/AiProbe/                翻译批量/单次请求测试工具
tests/SrtTests/               SRT 解析、断行、繁简等单元测试
tests/results/                实测结果（JSON/SRT/截图）
```

## 构建

```powershell
# 开发运行
dotnet run --project src\SubtitleStudio\SubtitleStudio.csproj

# 自包含发布（免装 .NET）
dotnet publish src\SubtitleStudio\SubtitleStudio.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -o publish
```

技术栈：WPF / .NET 10（`net10.0-windows`），零第三方 NuGet 依赖，单文件自包含发布。

## 窗口尺寸

- 主窗口默认 `1280×800`（最小 `940×560`），启动时按当前屏幕「工作区」自动收敛：宽不超过工作区 94%、高不超过工作区 90%，并居中，**笔记本小屏不会超出屏幕**。
- 设置窗口默认 `760×640`（最小 `560×420`），同样按工作区上限收窄。
- 两个窗口都是 `ResizeMode=CanResize`，四边/四角可自由拖动拉伸，标题栏右上角有最大化/还原/最小化/关闭；最大化时自动留出工作区边距避免卡片被裁。

## ffmpeg 与 OpenCC

程序按 `程序目录 tools\ → 上层目录 tools\ → 系统 PATH → 设置里手填路径` 的顺序找 `ffmpeg.exe` / `ffprobe.exe`。
OpenCC 可选：装了 `opencc.exe + t2s.json` 时可用更完整的地区词表；未安装时默认使用 exe 内置繁简词典，只有词典资源缺失的瘦身版才会回退大模型。

## 命令行模式

```
SubtitleStudio.exe --cli --input <文件或目录> [--out 目录] [--format mp4]
                   [--crf 20] [--preset medium] [--parallel 1]
                   [--engine ollama|openai|off] [--model 名称] [--endpoint url]
                   [--batch 在线API最多行数] [--batch-chars 在线API单批字符] [--context 前后各N行]
                   [--api-key-env 环境变量名] [--zh-mode builtin|opencc|ai]
                   [--no-translate] [--no-burn] [--overwrite] [--no-recursive]
                   [--target-lang zh-Hans|en|ja|...] [--bilingual] [--bilingual-top primary|secondary]
                   [--sub-file 本地字幕文件] [--resolution 原视频|2160|1440|1080|720|480]
                   [--ffmpeg 路径] [--ffprobe 路径]
```

- `--api-key-env MS_API_KEY`：从环境变量读 API Key，**不写进 settings.json、也不进命令行历史**。
- 命令行参数只对本次运行生效，**不会回写 GUI 默认设置**。

## 界面自检截图

没有远程桌面时也能看到界面：程序自己把窗口绘制成 PNG。

```
SubtitleStudio.exe --shot C:\ai\ffmpeg-mp4\tests\results\ui-v6 --demo C:\迅雷下载
```

输出 `ui-empty.png`（空状态）、`ui-light.png`（浅色 + 抽屉字幕页）、`ui-dark.png`（深色）、`ui-translate-tab.png`（翻译页）、`ui-output-tab.png`（输出页）、`ui-settings.png`（全局设置）。

## 运行数据

配置与缓存都在 `%APPDATA%\SubtitleStudio\`：`settings.json`、`run.log`（含完整 ffmpeg 命令）、`translate-cache.json`、`thumbs\`（视频封面）。

## 已知限制

- Windows 10 上 Mica 材质不可用，自动退回纯色背景；标题栏自绘，深浅色跟随主题切换。
- 图标依赖系统自带的 `Segoe MDL2 Assets` / `Segoe UI Symbol`，未内嵌字体文件。
- 翻译需要本机 Ollama（默认 `http://localhost:11434/api/generate`）或 OpenAI 兼容端点；连不上时自动回退原文烧录，不会中断任务。
- 分辨率是「上限」语义：目标比原片小时等比缩小，比原片大时**不放大**；要严格固定尺寸（含放大）请用「最大宽/高」自定义或选比原片小的档位。
- 双语字幕依赖 ASS 样式，副标题小一号；如需两行完全同色同字号可自行改 `SrtService.WriteAss`。
