using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using SubtitleStudio.Models;
using SubtitleStudio.Mvvm;
using SubtitleStudio.Services;

namespace SubtitleStudio.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private static readonly string[] VideoExt =
        { ".mkv", ".mp4", ".avi", ".ts", ".webm", ".mov", ".m4v", ".mpg", ".mpeg", ".m2ts", ".flv", ".wmv", ".vob" };

    private readonly Dispatcher _ui = Application.Current.Dispatcher;
    private JobRunner _runner;
    private ToolPaths _tools;
    private readonly ThumbnailService _thumbs = new();
    private SemaphoreSlim _gate = new(1);
    private CancellationTokenSource? _batchCts;
    private int _active;
    private bool _loadingJob;
    private readonly DispatcherTimer _saveTimer;

    public MainViewModel(AppSettings settings)
    {
        Settings = settings;
        _tools = ToolPaths.Resolve(settings);
        _runner = new JobRunner(settings, _tools);

        AddFilesCmd = new RelayCommand(_ => PickFiles());
        AddFolderCmd = new RelayCommand(_ => PickFolder());
        RemoveCmd = new RelayCommand(_ => RemoveSelected(), _ => SelectedJob != null);
        ClearFinishedCmd = new RelayCommand(_ => ClearFinished());
        StartSelectedCmd = new RelayCommand(o => { if (o is JobItem j) StartOne(j); },
            o => o is JobItem j && j.CanStart && !IsRunning && !EngineBusy);
        StartAllCmd = new RelayCommand(_ => StartAll(), _ => !IsRunning && !EngineBusy && Jobs.Any(j => j.CanStart));
        StopAllCmd = new RelayCommand(_ => StopAll(), _ => IsRunning);
        StopSelectedCmd = new RelayCommand(o => { if (o is JobItem j) j.Cts?.Cancel(); }, o => o is JobItem j && j.IsBusy);
        OpenOutputCmd = new RelayCommand(o => OpenOutput(o as JobItem), o => o is JobItem j && j.Status == JobStatus.Done);
        OpenSourceCmd = new RelayCommand(o => ShellOpen(Path.GetDirectoryName((o as JobItem)?.FilePath ?? "") ?? ""));
        ResetJobCmd = new RelayCommand(_ => ResetSelected(), _ => SelectedJob != null);
        ApplyToAllCmd = new RelayCommand(_ => ApplyDefaultsToAll());
        TestAiCmd = new RelayCommand(_ => TestAi());
        PickOutputCmd = new RelayCommand(_ => PickOutputDir());
        OpenToolDirCmd = new RelayCommand(_ => ShellOpen(AppContext.BaseDirectory));

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Settings.Save(); };

        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.DarkTheme)) Raise(nameof(IsDark));
            if (e.PropertyName == nameof(AppSettings.ShowLogPanel)) Raise(nameof(LogVisible));
            if (e.PropertyName is nameof(AppSettings.MaxParallel) or nameof(AppSettings.FfmpegPath)
                or nameof(AppSettings.FfprobePath) or nameof(AppSettings.OpenccPath) or nameof(AppSettings.OpenccConfig))
                RebuildRuntime();
            _saveTimer.Stop();
            _saveTimer.Start();
        };
    }

    // ---------------- 绑定数据 ----------------
    public AppSettings Settings { get; }

    public ObservableCollection<JobItem> Jobs { get; } = new();

    public static IReadOnlyList<string> Formats { get; } = new[] { "mp4", "mkv", "avi", "webm", "mov", "m4v", "ts" };
    public static IReadOnlyList<string> Codecs { get; } = new[] { "libx264", "libx265", "h264_nvenc", "hevc_nvenc", "copy" };
    public static IReadOnlyList<string> Presets { get; } = new[] { "ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow" };
    public static IReadOnlyList<string> AudioModes { get; } = new[] { "aac", "copy", "mp3", "ac3", "none" };
    public static IReadOnlyList<string> Engines { get; } = new[] { "ollama", "openai", "off" };
    public static IReadOnlyList<string> AfterDoneOptions { get; } = new[] { "none", "toast", "openFolder", "exit" };

    public bool IsDark
    {
        get => Settings.DarkTheme;
        set { Settings.DarkTheme = value; Raise(); }
    }

    public Visibility LogVisible => Settings.ShowLogPanel ? Visibility.Visible : Visibility.Collapsed;

    private JobItem? _selectedJob;
    public JobItem? SelectedJob
    {
        get => _selectedJob;
        set
        {
            if (!Set(ref _selectedJob, value)) return;
            _loadingJob = true;
            if (value != null) { DrawerOpen = true; Hook(value); }
            _loadingJob = false;
            Raise(nameof(HasSelection));
            Raise(nameof(SubTrackOptions));
            Raise(nameof(AudioTrackOptions));
            Raise(nameof(SelectedSubTrack));
            Raise(nameof(SelectedAudioTrack));
            RemoveCmd.Refresh();
        }
    }

    public bool HasSelection => _selectedJob != null;

    private bool _drawerOpen;
    public bool DrawerOpen { get => _drawerOpen; set { if (Set(ref _drawerOpen, value)) { Raise(nameof(DrawerVis)); Raise(nameof(ScrimVis)); } } }

    public Visibility DrawerVis => _drawerOpen && HasSelection ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ScrimVis => _drawerOpen && HasSelection ? Visibility.Visible : Visibility.Collapsed;

    private int _drawerTab;
    public int DrawerTab { get => _drawerTab; set => Set(ref _drawerTab, value); }

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; set { if (Set(ref _isRunning, value)) { Raise(nameof(RunningText)); StartAllCmd.Refresh(); StartSelectedCmd.Refresh(); StopAllCmd.Refresh(); } } }

    public string RunningText => IsRunning ? $"正在处理 {_active} 个" : "空闲";

    private string _aiStatus = "翻译端未检测";
    public string AiStatus { get => _aiStatus; set => Set(ref _aiStatus, value); }

    public string ToolSummary => _tools.Describe().Replace("\n", "   ·   ");

    // ---------------- 内置引擎释放状态 ----------------
    private bool _engineBusy;
    public bool EngineBusy
    {
        get => _engineBusy;
        set
        {
            if (!Set(ref _engineBusy, value)) return;
            StartAllCmd.Refresh();
            StartSelectedCmd.Refresh();
        }
    }

    private string _engineStatus = "";
    public string EngineStatus { get => _engineStatus; set => Set(ref _engineStatus, value); }

    public System.Windows.Visibility EngineStatusVisible =>
        string.IsNullOrEmpty(_engineStatus) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    /// <summary>
    /// 外部没有 ffmpeg/ffprobe 时，把 exe 里内嵌的引擎解压到本地目录（首次几秒，之后秒过）。
    /// 小白用户只要拿到一个 exe 就能直接用。
    /// </summary>
    public async System.Threading.Tasks.Task EnsureEngineAsync()
    {
        if (_tools.HasFfmpeg && _tools.HasFfprobe)
        {
            SetEngineStatus(_tools.Ffmpeg.StartsWith(Services.BundledTools.Dir, StringComparison.OrdinalIgnoreCase)
                ? "已使用内置 FFmpeg（" + Services.BundledTools.Dir + "）" : "");
            return;
        }

        if (!Services.BundledTools.HasPayload)
        {
            SetEngineStatus("未找到 FFmpeg：把 ffmpeg.exe / ffprobe.exe 放进程序目录的 tools 子目录，或在设置里指定路径");
            Logger.Warn("未找到 ffmpeg，且本程序为不含内置引擎的瘦身版");
            return;
        }

        EngineBusy = true;
        SetEngineStatus("正在释放内置 FFmpeg…");
        try
        {
            await System.Threading.Tasks.Task.Run(() =>
                Services.BundledTools.Ensure(new Progress<string>(s => _ui.Invoke(() => SetEngineStatus(s)))));

            RebuildRuntime();
            if (_tools.HasFfmpeg && _tools.HasFfprobe)
            {
                SetEngineStatus("内置 FFmpeg 已就绪：" + Services.BundledTools.Dir);
                Logger.Ok("内置 FFmpeg 已就绪");
                // 引擎就绪前加进来的视频没探到信息，这里补探一次
                foreach (var j in Jobs.Where(x => !x.Probed).ToList())
                    await FillMetaAsync(j);
            }
            else
            {
                SetEngineStatus("内置 FFmpeg 释放失败，请在设置里手动指定路径");
                Logger.Err("内置 FFmpeg 释放后仍不可用");
            }
        }
        catch (Exception ex)
        {
            SetEngineStatus("内置 FFmpeg 释放失败：" + ex.Message);
            Logger.Err("内置 FFmpeg 释放失败：" + ex);
        }
        finally { EngineBusy = false; }
    }

    private void SetEngineStatus(string s)
    {
        _engineStatus = s;
        Raise(nameof(EngineStatus));
        Raise(nameof(EngineStatusVisible));
    }

    public int DoneCount { get { lock (Jobs) return Jobs.Count(j => j.Status == JobStatus.Done); } }
    public int FailedCount { get { lock (Jobs) return Jobs.Count(j => j.Status == JobStatus.Failed); } }
    public int QueuedCount { get { lock (Jobs) return Jobs.Count(j => !j.IsFinished); } }

    public double OverallProgress
    {
        get
        {
            JobItem[] snap;
            lock (Jobs) snap = Jobs.ToArray();
            if (snap.Length == 0) return 0;
            return snap.Sum(j => j.Status == JobStatus.Done ? 100 : j.Progress) / snap.Length;
        }
    }

    public string GlobalEta
    {
        get
        {
            var busy = Jobs.Where(j => j.IsBusy && j.EtaText.StartsWith("剩余")).ToList();
            return busy.Count == 0 ? "" : string.Join("  ", busy.Select(j => Path.GetFileNameWithoutExtension(j.FileName) + " " + j.EtaText));
        }
    }

    // ---------------- 抽屉里的轨道选择 ----------------
    public List<string> SubTrackOptions
    {
        get
        {
            var list = new List<string> { "自动（简体 → 繁体 → 英文）" };
            if (_selectedJob != null) list.AddRange(_selectedJob.SubtitleTracks.Select(t => t.Display));
            return list;
        }
    }

    public List<string> AudioTrackOptions
    {
        get
        {
            var list = new List<string> { "自动（第一条音轨）" };
            if (_selectedJob != null) list.AddRange(_selectedJob.AudioTracks.Select(t => t.Display));
            return list;
        }
    }

    public int SelectedSubTrack
    {
        get => (_selectedJob?.SubTrackIndex ?? -1) + 1;
        set { if (_selectedJob != null) { _selectedJob.SubTrackIndex = value - 1; Touch(); } }
    }

    public int SelectedAudioTrack
    {
        get => (_selectedJob?.AudioTrackIndex ?? -1) + 1;
        set { if (_selectedJob != null) { _selectedJob.AudioTrackIndex = value - 1; Touch(); } }
    }

    // ---------------- 命令 ----------------
    public RelayCommand AddFilesCmd { get; }
    public RelayCommand AddFolderCmd { get; }
    public RelayCommand RemoveCmd { get; }
    public RelayCommand ClearFinishedCmd { get; }
    public RelayCommand StartSelectedCmd { get; }
    public RelayCommand StartAllCmd { get; }
    public RelayCommand StopAllCmd { get; }
    public RelayCommand StopSelectedCmd { get; }
    public RelayCommand OpenOutputCmd { get; }
    public RelayCommand OpenSourceCmd { get; }
    public RelayCommand ResetJobCmd { get; }
    public RelayCommand ApplyToAllCmd { get; }
    public RelayCommand TestAiCmd { get; }
    public RelayCommand PickOutputCmd { get; }
    public RelayCommand OpenToolDirCmd { get; }

    // ---------------- 添加 ----------------
    private void PickFiles()
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = "选择视频文件",
            Filter = "视频文件|*.mkv;*.mp4;*.avi;*.ts;*.webm;*.mov;*.m4v|所有文件|*.*",
        };
        if (dlg.ShowDialog() == true) AddPaths(dlg.FileNames);
    }

    private void PickFolder()
    {
        var dlg = new OpenFolderDialog { Title = "选择包含视频的文件夹" };
        if (dlg.ShowDialog() == true) AddPaths(new[] { dlg.FolderName }, dlg.FolderName);
    }

    private void PickOutputDir()
    {
        var dlg = new OpenFolderDialog { Title = "选择输出目录" };
        if (dlg.ShowDialog() == true) Settings.OutputDir = dlg.FolderName;
    }

    /// <summary>支持拖入文件与文件夹混合；root 决定输出目录是否镜像子目录结构。</summary>
    public void AddPaths(IEnumerable<string> paths, string? root = null)
    {
        var added = new List<JobItem>();

        foreach (var p in paths)
        {
            if (!File.Exists(p) && !Directory.Exists(p)) continue;

            if (Directory.Exists(p))
            {
                var opt = Settings.IncludeSubDirs
                    ? new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }
                    : new EnumerationOptions { IgnoreInaccessible = true };

                foreach (var f in Directory.EnumerateFiles(p, "*", opt))
                    if (IsVideo(f)) added.Add(NewJob(f, p));
            }
            else if (IsVideo(p))
            {
                added.Add(NewJob(p, root ?? Path.GetDirectoryName(p) ?? p));
            }
        }

        if (added.Count == 0) return;

        lock (Jobs)
        {
            var exist = new HashSet<string>(Jobs.Select(j => j.FilePath), StringComparer.OrdinalIgnoreCase);
            foreach (var j in added)
            {
                if (!exist.Add(j.FilePath)) continue;
                Hook(j);
                Jobs.Add(j);
            }
        }

        if (!string.IsNullOrEmpty(root))
        {
            Settings.RecentFolders.RemoveAll(x => string.Equals(x, root, StringComparison.OrdinalIgnoreCase));
            Settings.RecentFolders.Insert(0, root);
            while (Settings.RecentFolders.Count > 8) Settings.RecentFolders.RemoveAt(Settings.RecentFolders.Count - 1);
        }

        Logger.Info($"加入队列 {added.Count} 个视频");
        foreach (var j in added.Take(24)) _ = FillMetaAsync(j);
        if (added.Count > 24) Logger.Info($"其余 {added.Count - 24} 个视频的探测将逐个排队进行");
        Stats();
    }

    private static bool IsVideo(string f) => VideoExt.Contains(Path.GetExtension(f).ToLowerInvariant());

    private JobItem NewJob(string file, string root) => new(Settings, file, root);

    private void Hook(JobItem j)
    {
        j.PropertyChanged -= OnJobChanged;
        j.PropertyChanged += OnJobChanged;
    }

    /// <summary>先探一次媒体信息与封面，卡片立刻有信息，不用等开跑。</summary>
    private async Task FillMetaAsync(JobItem job)
    {
        try
        {
            var media = await new ProbeService(_tools).ProbeAsync(job.FilePath, CancellationToken.None);
            if (!media.Ok) return;

            _ui.Invoke(() =>
            {
                job.Probed = true;
                job.DurationSec = media.DurationSec;
                job.Resolution = media.Resolution;
                job.SourceCodec = media.VideoCodec;
                job.SubtitleTracks = media.Subtitles;
                job.AudioTracks = media.Audios;
                job.RaiseMeta();
                job.SubHint = DescribeSubs(job);
                if (ReferenceEquals(job, SelectedJob))
                {
                    Raise(nameof(SubTrackOptions));
                    Raise(nameof(AudioTrackOptions));
                }
            });

            var png = await _thumbs.GetAsync(_tools.Ffmpeg, job.FilePath, media.DurationSec, CancellationToken.None);
            if (png != null) _ui.Invoke(() => job.ThumbPath = png);
        }
        catch { /* 探测失败不阻塞 */ }
    }

    /// <summary>抽屉顶部的字幕概览：几条轨、默认选哪条、走哪条路径。</summary>
    private string DescribeSubs(JobItem j)
    {
        if (j.SubtitleTracks.Count == 0) return "该视频没有内封字幕轨，将只做转码压制";

        var pick = Services.SrtService.Predict(j.SubtitleTracks);
        if (pick == null) return $"{j.SubtitleTracks.Count} 条字幕轨";

        if (!j.BurnSubtitle && !j.TranslateSubtitle)
            return $"{j.SubtitleTracks.Count} 条字幕轨 · 当前未开启烧录，仅转码";

        string mode = pick.Kind switch
        {
            "zh-s" => "简体直出",
            "zh-t" => Settings.ZhMode switch
            {
                "ai" => "大模型繁转简",
                "opencc" => _tools.HasOpencc ? "OpenCC 繁转简" : "内置词典繁转简（未找到 OpenCC）",
                _ => Services.ZhConvert.Available ? "内置词典繁转简" : (_tools.HasOpencc ? "OpenCC 繁转简" : "AI 翻译（无本地词典）"),
            },
            "en" => j.TranslateSubtitle ? "AI 翻译为简体中文" : "英文原样烧录",
            _ => j.TranslateSubtitle ? "AI 翻译为简体中文" : "原样烧录",
        };
        return $"{j.SubtitleTracks.Count} 条字幕轨 · 默认「{pick.Display}」→ {mode}";
    }

    private void OnJobChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JobItem.Status) || e.PropertyName == nameof(JobItem.Progress))
            Stats();

        if (e.PropertyName == nameof(JobItem.EtaText))
            Raise(nameof(GlobalEta));

        // 影响字幕路径的开关变了，概览要跟着改口径
        if (sender is JobItem jj && ReferenceEquals(jj, SelectedJob) &&
            (e.PropertyName == nameof(JobItem.BurnSubtitle) || e.PropertyName == nameof(JobItem.TranslateSubtitle)
             || e.PropertyName == nameof(JobItem.SubTrackIndex)))
            jj.SubHint = DescribeSubs(jj);

        if (_loadingJob || sender is not JobItem j || !ReferenceEquals(j, SelectedJob)) return;

        // 用户在抽屉里改了参数 → 打上「已自定义」
        if (SettingNames.Contains(e.PropertyName ?? "") && !j.IsCustom) j.IsCustom = true;
    }

    private static readonly HashSet<string> SettingNames = new()
    {
        nameof(JobItem.TargetFormat), nameof(JobItem.VideoCodec), nameof(JobItem.Preset), nameof(JobItem.Crf),
        nameof(JobItem.LimitResolution), nameof(JobItem.MaxWidth), nameof(JobItem.MaxHeight), nameof(JobItem.TargetSize),
        nameof(JobItem.AudioMode), nameof(JobItem.AudioBitrateK), nameof(JobItem.TwoPassEnabled),
        nameof(JobItem.FaststartEnabled), nameof(JobItem.KeepMetadata), nameof(JobItem.KeepChapters),
        nameof(JobItem.BurnSubtitle), nameof(JobItem.TranslateSubtitle), nameof(JobItem.SubFont),
        nameof(JobItem.SubFontSize), nameof(JobItem.WrapWidth), nameof(JobItem.SubOffsetSec),
        nameof(JobItem.BatchSize), nameof(JobItem.ContextLines),
        nameof(JobItem.VideoTrackIndex), nameof(JobItem.AudioTrackIndex), nameof(JobItem.SubTrackIndex),
        nameof(JobItem.ClipStart), nameof(JobItem.ClipDuration), nameof(JobItem.ExtraArgs), nameof(JobItem.OutputOverride),
    };

    private void Touch()
    {
        if (_selectedJob != null && !_loadingJob) _selectedJob.IsCustom = true;
    }

    private void Stats()
    {
        Raise(nameof(DoneCount));
        Raise(nameof(FailedCount));
        Raise(nameof(QueuedCount));
        Raise(nameof(OverallProgress));
        Raise(nameof(GlobalEta));
        StartAllCmd.Refresh();
    }

    // ---------------- 运行 ----------------
    private void StartAll()
    {
        RebuildRuntime();
        if (!_tools.HasFfmpeg)
        {
            _ = EnsureEngineAsync();   // 顺手再试一次内置引擎释放
            MessageBox.Show("内置 FFmpeg 还没准备好，正在释放，完成后点开始即可。\r\n\r\n若这是不含内置引擎的瘦身版：请把 ffmpeg.exe / ffprobe.exe 放到程序目录的 tools 文件夹，或在设置里指定路径。",
                "引擎未就绪", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var pending = Jobs.Where(j => j.CanStart).ToList();
        if (pending.Count == 0) return;

        _batchCts = new CancellationTokenSource();
        _gate = new SemaphoreSlim(Math.Max(1, Settings.MaxParallel));
        _active = 0;
        IsRunning = true;
        Logger.Info($"===== 开始批量处理 {pending.Count} 个视频（并发 {Settings.MaxParallel}）=====");

        _ = Task.Run(async () =>
        {
            var tasks = pending.Select(async j =>
            {
                await _gate.WaitAsync();
                try
                {
                    if (_batchCts!.IsCancellationRequested) { _ui.Invoke(() => j.Status = JobStatus.Canceled); return; }
                    j.Cts = CancellationTokenSource.CreateLinkedTokenSource(_batchCts.Token);
                    Interlocked.Increment(ref _active);
                    _ui.Invoke(() => Raise(nameof(RunningText)));
                    await _runner.RunAsync(j, a => _ui.Invoke(a), j.Cts.Token);
                }
                catch (Exception ex)
                {
                    Logger.Err($"{j.FileName} 异常：{ex.Message}");
                    _ui.Invoke(() => { j.Status = JobStatus.Failed; j.Message = ex.Message; });
                }
                finally
                {
                    Interlocked.Decrement(ref _active);
                    _gate.Release();
                    _ui.Invoke(() => Raise(nameof(RunningText)));
                }
            });

            await Task.WhenAll(tasks);
            _runner.Translator.SaveCache();
            _ui.Invoke(() => { IsRunning = false; Stats(); });
            Logger.Info("===== 批量任务结束 =====");
            AfterDone();
        });
    }

    private void StartOne(JobItem? job)
    {
        if (job == null) return;
        RebuildRuntime();
        job.Cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync();
            try { await _runner.RunAsync(job, a => _ui.Invoke(a), job.Cts.Token); }
            finally { _gate.Release(); }
        });
    }

    private void StopAll()
    {
        _batchCts?.Cancel();
        foreach (var j in Jobs) j.Cts?.Cancel();
        Logger.Warn("已请求停止，正在结束当前任务…");
    }

    private void RebuildRuntime()
    {
        _tools = ToolPaths.Resolve(Settings);
        _runner = new JobRunner(Settings, _tools);
        Raise(nameof(ToolSummary));
    }

    private void AfterDone()
    {
        switch (Settings.AfterDone)
        {
            case "toast":
                _ui.Invoke(() => MessageBox.Show(
                    $"完成 {DoneCount} 个，失败 {FailedCount} 个。", "字幕压制工作台",
                    MessageBoxButton.OK, MessageBoxImage.Information));
                break;
            case "openFolder":
                var dir = Jobs.LastOrDefault(j => j.Status == JobStatus.Done)?.OutputPath;
                if (!string.IsNullOrEmpty(dir)) ShellOpen(Path.GetDirectoryName(dir) ?? dir);
                break;
            case "exit":
                _ui.Invoke(() => Application.Current.Shutdown());
                break;
        }
    }

    // ---------------- 列表操作 ----------------
    private void RemoveSelected()
    {
        var j = SelectedJob;
        if (j == null) return;
        j.Cts?.Cancel();
        lock (Jobs) Jobs.Remove(j);
        SelectedJob = null;
        Stats();
    }

    private void ClearFinished()
    {
        lock (Jobs)
        {
            foreach (var j in Jobs.Where(x => x.IsFinished).ToList())
            {
                j.PropertyChanged -= OnJobChanged;
                Jobs.Remove(j);
            }
        }
        Stats();
    }

    private void ResetSelected()
    {
        var j = SelectedJob;
        if (j == null) return;
        _loadingJob = true;
        j.ApplyDefaults(Settings);
        _loadingJob = false;
        Raise(nameof(SelectedSubTrack));
        Raise(nameof(SelectedAudioTrack));
        Logger.Info($"{j.FileName} 已重置为全局默认");
    }

    private void ApplyDefaultsToAll()
    {
        _loadingJob = true;
        foreach (var j in Jobs) j.ApplyDefaults(Settings);
        _loadingJob = false;
        Logger.Info($"已把全局默认应用到 {Jobs.Count} 个任务");
    }

    private void OpenOutput(JobItem? j)
    {
        if (j == null) return;
        var p = j.OutputPath;
        if (string.IsNullOrEmpty(p)) return;
        if (File.Exists(p))
            ProcessStart("explorer.exe", "/select,\"" + p + "\"");
        else ShellOpen(Path.GetDirectoryName(p) ?? "");
    }

    private static void ShellOpen(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        ProcessStart("explorer.exe", "\"" + dir + "\"");
    }

    private static void ProcessStart(string file, string args)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args) { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Warn("打开失败：" + ex.Message); }
    }

    // ---------------- AI 自检 ----------------
    private async void TestAi()
    {
        AiStatus = "正在测试翻译端…";
        var r = await _runner.Translator.Ping(Settings, CancellationToken.None);
        AiStatus = r.ok ? "翻译端正常" : "翻译端异常";
        MessageBox.Show(r.msg, "翻译服务自检", MessageBoxButton.OK, r.ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    public void Shutdown()
    {
        _batchCts?.Cancel();
        Settings.Save();
        _runner.Translator.SaveCache();
    }
}
