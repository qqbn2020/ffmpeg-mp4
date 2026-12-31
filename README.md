# 字幕压制工作台（SubtitleStudio）

Windows 桌面工具，把 `fy.php` 那条命令行流水线做成可视化界面：**批量 MKV → 提取内封字幕 → 繁体走内置繁简词典 / 其他语言走本地大模型翻译 → x264 压制并硬字幕烧录**。

界面采用「方案 B：顶部工具栏 + 任务卡片列表 + 右侧详情抽屉」，每个视频可以单独设置字幕、翻译、转码参数。**默认浅色主题**。

## 零安装：FFmpeg 与繁简词典都在 exe 里

拿一个 `publish\SubtitleStudio.exe` 双击就能用，不需要装 FFmpeg、不需要装 OpenCC、不需要配 PATH。

- **内置 FFmpeg**：`ffmpeg.exe` / `ffprobe.exe` 用 Brotli 压缩后作为托管资源嵌进 exe（210MB → 76MB）。首次运行时释放到
  `%LOCALAPPDATA%\SubtitleStudio\bin\`，之后直接复用。GUI 在窗口打开后异步释放并在状态栏显示进度（释放完成前「开始」按钮不可点）；CLI 同步释放。
- **查找顺序**：设置/命令行显式指定 → 程序目录及上层目录的 `tools\` → **内置释放目录** → 系统 PATH。
  也就是说：想升级到更新的 FFmpeg，只要把新的 `ffmpeg.exe`/`ffprobe.exe` 丢进 exe 旁边的 `tools\` 目录，内置版本会自动让位。
- **内置繁简词典**：繁→简不再依赖 `opencc.exe`。词典是 OpenCC 官方对照表（源表 `TSCharacters` 3512 条 + `TSPhrases` 477 条，去掉自映射与多字条目后**实际生效 3156 单字 + 351 词组**；Apache-2.0，见根目录 `NOTICE-OpenCC-Data.txt`），压缩后仅 22KB，直接打进 exe，内存查表毫秒完成，**绝对不会改动字幕行数**。词组表专门解决一对多歧义：`頭髮→头发`、`發現→发现`、但 `乾坤`/`乾隆` 里的「乾」保持不变。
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
- **单条独立设置**：抽屉里按视频单独覆盖格式、编码器、CRF、分辨率上限、目标体积（两遍编码）、音轨、裁剪、额外参数。
- **字幕流水线**：ffprobe 列出全部字幕轨 → 按 `简体 → 繁体 → 英文(非 SDH) → 其他最大文件` 选源（也可手动指定轨道）→ 清洗标签/`♪`/`[](){}` → 繁转简（默认内置词典，见上表）→ 翻译 → 按显示宽度自动断行 → 时间轴偏移。
- **翻译批量与上下文**（抽屉「翻译」页，可只改当前这条视频，留空跟随全局）：
  - `每次翻译行数`：一次请求提交 N 行字幕，填 1 即逐行翻译。批量越大越快，实测 1.8B 模型 5 行 6.3s、1000 行字幕约 20 分钟（纯 CPU）。
  - `上下文（前后各 N 行）`：每次请求都把目标行**前面 N 行 + 后面 N 行**原文作为语境参考，解决代词、称谓、时态断层；填 0 表示不带。
  - 批量请求强制模型按「1. 2. 3.」编号回写，解析按编号回填；某行缺失或模型吞行时**只单独重试那一行**，不会整批错位。
  - 缓存键包含模型 + 原文 + 批量/上下文指纹，改了这些参数不会命中旧结果；同参数重跑几乎零耗时（实测 6.1s → 2.1s）。
- **AI 翻译**：Ollama `/api/generate`（`think=false` 关思考）与 OpenAI 兼容 `/chat/completions` 双协议；重试、备用端点回退、失败回退原文；本地缓存（TTL + 容量清理）。

## 本地混元翻译模型（已验证）

```powershell
# 1) 起服务（Ollama 托盘程序在跑时自动已有服务）
& "$env:LOCALAPPDATA\Programs\Ollama\ollama.exe" list

# 2) 拉模型（国内可直连 ollama.com；huggingface.co 被墙，别用 hf.co/ 前缀）
& "$env:LOCALAPPDATA\Programs\Ollama\ollama.exe" pull kaelri/hy-mt2:1.8b-q4_K_M   # 1.1GB，纯 CPU 推荐
# 想更高质量且有独显/大内存再上 7B：
# & "$env:LOCALAPPDATA\Programs\Ollama\ollama.exe" pull kaelri/hy-mt2:7b-q4_K_M   # 约 4.7GB
```

`kaelri/hy-mt2` 用的是腾讯官方 GGUF 权重 + Ollama 适配模板，Hy-MT2 是「快思考」翻译模型（无 thinking 段），支持 33 种语言互译。要更准可换第三代 `tencent/Hy-MT3-7B-GGUF`。

本机实测（i5-8250U / 16G / 核显，纯 CPU；同一段 8 行英文字幕，`num_ctx=2048`）：

| 模型 | 冷启动 | 热跑 | 速度 | 结果 |
|---|---|---|---|---|
| `1.8b-q4_K_M` | 20.0s（加载 5.9s） | 9.6s | 11.9 → 14.0 tok/s | 编号整齐，8/8 对齐，译文自然 |
| `7b-q4_K_M` | 57.7s（加载 18.7s） | 28.3s | 4.2 tok/s | 个别措辞更顺，但把 8 行连成一整段并加了「已为您完成翻译」前言，还出现生僻错字（「我们」→「戄亦」） |

**默认保持 1.8B**：纯 CPU 上 7B 慢约 3 倍，1000 行字幕约 1 小时，收益不成比例。7B 更适合有独显、或单条精修时手动切换。
7B 那种「整段不带换行」的输出会被编号解析拆回去，拆不出来的行按逐行单独重试（带该行自己的前后上下文），因此不会整批错位，只是更慢。


跑一遍完整流水线：

```powershell
C:\ai\ffmpeg-mp4\publish\SubtitleStudio.exe --cli --input D:\mkv --out D:\mp4 `
  --engine ollama --model kaelri/hy-mt2:1.8b-q4_K_M --batch 8 --context 3
```

- **压制**：`libx264/libx265/nvenc/copy`、preset、CRF、`scale` 限分辨率 + `yuv420p`、`subtitles` 滤镜烧录（字体字号可调）、AAC/复制音轨、`+faststart`、元数据/章节开关。
- **进度与日志**：解析 ffmpeg `-progress pipe:1` 实时进度与速度、剩余时间；底部日志面板保留完整命令，可一键复制；日志同时落盘。
- **命令行模式**：`SubtitleStudio.exe --cli --input D:\mkv --out D:\mp4`，便于挂计划任务。命令行参数**只对本次运行生效，不会回写 GUI 的默认设置**；完整参数见 `--cli` 无 `--input` 时的用法提示（含 `--zh-mode`、`--batch`、`--context`、`--endpoint`）。

## 目录

```
src/SubtitleStudio/          WPF 工程
  Themes/Theme.Light.xaml     浅色主题令牌
  Themes/Theme.Dark.xaml      深色主题令牌（与浅色同 key，换肤只换字典）
  Themes/Controls.xaml        控件样式（按钮/输入/下拉/开关/进度条/滚动条/卡片列表）
  Models/                     AppSettings（可绑定的全局默认）、JobItem（单条任务）
  Services/                   ToolPaths / BundledTools / ZhConvert / Probe / Srt / Translation / Encode / JobRunner / Logger
  Assets/                     内置资源（*.bin，构建期生成、不入库）：ffmpeg、ffprobe、繁简词典
  ViewModels/MainViewModel.cs 队列、并发闸门、统计、命令
  Cli.cs                      无界面模式
tools/                        可选：想用自己版本的 ffmpeg/ffprobe/opencc 才放这里（不入库）
samples/                      测试素材：season01 带英文内封字幕、tw 带繁体内封字幕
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

## ffmpeg 与 OpenCC

程序按 `程序目录 tools\ → 上层目录 tools\ → 系统 PATH → 设置里手填路径` 的顺序找 `ffmpeg.exe` / `ffprobe.exe`。
OpenCC 可选：装了 `opencc.exe + t2s.json` 时繁体字幕本地秒转简体，没装则自动改走大模型。

## 命令行模式

```
SubtitleStudio.exe --cli --input <文件或目录> [--out 目录] [--format mp4]
                   [--crf 20] [--preset medium] [--parallel 1]
                   [--engine ollama|openai|off] [--model 名称] [--endpoint url]
                   [--batch 每次翻译行数] [--context 前后各N行]
                   [--no-translate] [--no-burn] [--overwrite] [--no-recursive]
                   [--ffmpeg 路径] [--ffprobe 路径]
```

## 界面自检截图

没有远程桌面时也能看到界面：程序自己把窗口绘制成 PNG。

```
SubtitleStudio.exe --shot C:\ai\ffmpeg-mp4\docs --demo C:\ai\ffmpeg-mp4\samples
```

输出 `ui-empty.png`（空状态）、`ui-light.png`（浅色 + 抽屉字幕页）、`ui-dark.png`（深色）、`ui-output-tab.png`（抽屉输出页）。

## 运行数据

配置与缓存都在 `%APPDATA%\SubtitleStudio\`：`settings.json`、`run.log`（含完整 ffmpeg 命令）、`translate-cache.json`、`thumbs\`（视频封面）。

## 已知限制

- Windows 10 上 Mica 材质不可用，自动退回纯色背景；标题栏自绘，深浅色跟随主题切换。
- 图标依赖系统自带的 `Segoe MDL2 Assets` / `Segoe UI Symbol`，未内嵌字体文件。
- 翻译需要本机 Ollama（默认 `http://localhost:11434/api/generate`）或 OpenAI 兼容端点；连不上时自动回退原文烧录，不会中断任务。
