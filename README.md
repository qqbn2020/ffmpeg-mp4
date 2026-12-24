# 视频字幕批量工作台

Windows 单文件 exe 的视频批量转换 + 字幕处理后压制 + AI 字幕翻译工具。运行时不依赖任何外部安装（FFmpeg / ffprobe 内嵌）。

## 功能

- **批量转换**：批量导入文件/文件夹，1~4 路并发，失败隔离、单项重试、暂停/取消，队列自动持久化与启动恢复。
- **编码与画质**：MP4/MKV（H.264 / H.265）、无损重封装（Remux）、高/均衡/紧凑三档质量、1080p/720p/480p 缩放；NVENC / AMF 硬件编码，不可用时自动回退软件编码。
- **码率与体积**：固定 CRF，或按目标体积自动算码率（软件编码两遍编码，passlog 自动清理）；编码 preset 可选（veryfast / fast / medium / slow，NVENC 映射 p1/p3/p4/p6，AMF 映射 speed/balanced/quality）。
- **音轨**：原样复制或转 AAC（96~320 kbps 可选）；可按语言白名单只保留指定音轨（如 `chi,eng`，中文/两位码/三位码均可写），无匹配时回落默认音轨并在日志提示；目标容器不支持复制时自动转 AAC。
- **元数据与裁剪**：保留原始元数据与章节；按秒裁剪片段（起点/终点），进度与码率按裁剪后时长计算。
- **字幕**：五种方案——仅提取内嵌字幕、内嵌字幕直压、外挂字幕硬压、外挂字幕软封装、无字幕；文本字幕（SRT/VTT/ASS/SSA，自动识别 UTF-8/GB18030/BIG5/Shift_JIS）与位图字幕（PGS/DVD，走 overlay 直压）；字体/字号/颜色/描边/阴影/位置/边距，抽帧预览。
- **AI 翻译**：Ollama `/api/chat` 与 OpenAI 兼容 `/chat/completions` 双协议，分批 + JSON 结构化输出、按 id 回填时间码零漂移、SQLite 增量缓存与断点续翻、双语字幕、术语表，译文可人工校对后重新压制。
- **字幕校对增强**：字幕时间轴整体偏移（正数延后/负数提前，外挂字幕、翻译源与预览统一生效）；译文按每行字数自动断行（中英混排按视觉宽度计，标点/空格优先断点）、每行行数上限、语速上限（字/秒）超限告警。
- **翻译鲁棒性**：主引擎连接/认证失败时自动按顺序回退到其它已启用引擎（已成功条目落缓存，回退不重复计费）；缓存支持 TTL（保留天数）+ LRU（最大条数）自动清理与 VACUUM 收缩。
- **命令行（headless）**：`--convert` 支持目录递归、格式/preset/目标体积/缩放/裁剪/音轨语言/字幕偏移/翻译等全套参数，可输出 CSV 报告与 webhook 通知，适合脚本与定时任务。
- **单任务独立设置**：每个已加入的视频都能单独设置——「转换设置」改格式/画质/目标体积/preset/分辨率/音轨与语言/元数据/裁剪，「本任务字幕」改字幕方案、样式、时间轴偏移与翻译覆盖；卡片芯片显示各自摘要，可一键「跟随全局设置」还原，也可把当前设置同时应用到所有未开始的任务。
- **队列操作**：卡片/列表双视图（列表为表格，含参数列与右键菜单）、勾选多选后「开始选中 / 挂起选中 / 批量转换设置 / 移除选中」、单任务「开始 / 挂起」、拖拽调整队列顺序。
- **画质与体积预估**：状态栏显示预计剩余时间与输出体积（含已完成真实大小与按历史压缩比推算的预计值）；「画质对比」按当前设置真实编码 2 秒样本，与原始画面同帧左右对比。
- **命名预设**：内置 B站 1080p / 手机 720p / 高画质收藏 / 归档重封装 四套，可另存自定义预设（只套用转换参数，不动输出目录与命名）、随时删除。
- **硬件编码探测**：设置窗口直接显示本机 NVENC / AMF / QSV 是否编入且驱动可用（0.2 秒真实试编码验证），失败原因一并显示。
- **界面（方案 B：顶部工具栏 + 右侧详情抽屉）**：顶部标题栏（引擎状态、深浅色、全局设置、关于）→ 主操作工具栏（开始全部/暂停派发/恢复/取消/重试失败 + 并发）→ 次工具栏（添加、对选中操作、视图切换、默认字幕/翻译、清单与报告）→ 左侧任务表格 + 右侧 330px 任务详情抽屉。选中任意任务，右侧抽屉直接改该任务的输出格式（分段按钮）、CRF 滑块、目标体积、分辨率、音频、裁剪起止，并可进入「本任务字幕/翻译」与完整设置；底部「保存到本任务 / 跟随全局 / 只跑这个」。默认就是列表（表格）视图；浅色/深色主题、托盘、快捷键（空格、Ctrl+A、Del、Ctrl+O、F5、Esc）、拖拽排序、日志窗口一键「搜索此错误」、可指定外部 FFmpeg 目录。
  界面截图：[浅色](docs/ui-scheme-b-light.png) / [深色](docs/ui-scheme-b-dark.png)。
- **完成后动作**：批量结束后桌面提示、打开输出目录、单任务成功后定位输出文件、POST JSON webhook。
- **交付物**：任务清单 JSON 导入/导出、CSV 汇总报告、内置预览播放器、运行日志。

## 命令行用法

```powershell
# 示例：递归处理目录，转 720p H.264，音轨只留中文，裁剪 1~3 分钟，硬压外挂字幕并整体延后 1.5 秒
publish\VideoSubtitleStudio.exe --convert D:\in --recursive --outdir D:\out `
    --format mp4h264 --quality balanced --preset medium --resolution 720p `
    --audio copy --audio-lang chi --trim 60-180 `
    --sub D:\in\movie.srt --sub-mode burn --offset 1.5 `
    --report D:\out\report.csv --webhook https://example.com/hook --notify

# 查看全部参数
publish\VideoSubtitleStudio.exe --help
```

退出码：`0` 全部成功、`1` 有失败、`2` 参数错误。

## 构建

需要 .NET 8 SDK。

```powershell
# 1. 准备内嵌引擎资源（仅在更换 FFmpeg 版本时需要重新生成）
pwsh -File tools/pack-engine.ps1

# 2. 发布单文件 exe（输出 publish\VideoSubtitleStudio.exe）
& C:\dev\dotnet\dotnet.exe publish src\VideoSubtitleStudio\VideoSubtitleStudio.csproj `
    -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

首次运行会把内嵌引擎释放到 `%LOCALAPPDATA%\VideoSubtitleStudio\runtime\engine-<资源哈希前 12 位>\`，
约 20 秒；目录名与资源内容绑定，换引擎后自动失效重建，不会误用旧版本。

## 自检

```powershell
publish\VideoSubtitleStudio.exe --selftest      # 引擎释放 / 探测 / 批量转换 / 坏文件隔离
publish\VideoSubtitleStudio.exe --selftest2     # 字幕解析 / 提取 / 直压 / 软封装 / 预览帧
publish\VideoSubtitleStudio.exe --selftest3     # 配置加密 / 双协议连通 / 分批翻译 / 缓存 / 流水线
publish\VideoSubtitleStudio.exe --selftest4     # 清单往返 / 调度恢复 / CSV / 预览窗口
publish\VideoSubtitleStudio.exe --selftest5     # 硬件回退 / 真实 PGS 位图轨（含 1080p→720p）
publish\VideoSubtitleStudio.exe --selftest6     # 音轨语言过滤/复制 / 元数据章节 / preset / 裁剪 / 目标体积两遍编码
publish\VideoSubtitleStudio.exe --selftest7     # 字幕偏移 / 译文断行与语速 / 引擎回退 / 缓存 TTL-LRU
publish\VideoSubtitleStudio.exe --selftest8     # CLI 转换与参数校验 / webhook 与批量完成动作
publish\VideoSubtitleStudio.exe --selftest9     # 单任务独立设置（同批次各自格式/分辨率/裁剪互不影响）
publish\VideoSubtitleStudio.exe --selftest10    # 单任务启动/挂起、队列排序、预设、主题、画质对比取样、硬件探测
publish\VideoSubtitleStudio.exe --uicheck       # 各窗口渲染 + 列表行数 + 详情抽屉保存
publish\VideoSubtitleStudio.exe --startupcheck  # 主窗口启动
publish\VideoSubtitleStudio.exe --uidump <png>  # 把主窗口内容渲染成 PNG（截屏排错用）
publish\VideoSubtitleStudio.exe --e2etest       # 真实 Ollama 模型端到端（需本机 11434 可用）
```

结果写入 `%TEMP%\vss-*-result.txt`，退出码 0 表示通过。

## 目录结构

```
src/VideoSubtitleStudio/
  Models/      数据模型（设置、任务、字幕、翻译）
  Services/    探测、FFmpeg 执行、转换、字幕、翻译、调度、持久化、内嵌引擎
  ViewModels/  MVVM 视图模型与命令
  *.xaml       主看板 / 字幕设置 / 翻译设置 / 校对 / 预览 / 关于 / 日志
  Resources/   engine.bin.xz（内嵌引擎）、GPL-3.0.txt
tools/pack-engine.ps1   生成内嵌引擎资源
```

## 许可

内嵌的 FFmpeg 为 GPL v3 构建（含 libx264/libx265），分发时需遵守 GPL。程序内「关于」页提供许可证全文、源码获取地址与合规声明。
