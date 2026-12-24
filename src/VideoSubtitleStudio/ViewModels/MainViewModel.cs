using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace VideoSubtitleStudio.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _sessionTimer;
    private RuntimePaths? _paths;
    private BatchScheduler? _scheduler;
    private string _runtimeStatus = "正在初始化内置引擎...";
    private string _statusFilter = "全部";
    private string _stageFilter = string.Empty;
    private string _statusMessage = "就绪";
    private JobItem? _selectedJob;
    private string _globalLog = string.Empty;
    private bool _isEngineReady;

    public MainViewModel()
    {
        _settings = AppSettings.Load();
        _isListView = _settings.UseListView;
        AddFilesCommand = new RelayCommand(AddFiles);
        AddFolderCommand = new RelayCommand(AddFolder);
        StartCommand = new RelayCommand(() => _scheduler?.Start(), () => IsEngineReady);
        PauseCommand = new RelayCommand(() => _scheduler?.Pause(), () => IsEngineReady);
        ResumeCommand = new RelayCommand(() => _scheduler?.Resume(), () => IsEngineReady);
        CancelAllCommand = new RelayCommand(() => _scheduler?.CancelAll(), () => IsEngineReady);
        RetryFailedCommand = new RelayCommand(() => _scheduler?.RetryFailed(), () => IsEngineReady);
        SettingsCommand = new RelayCommand(OpenSettings);
        SubtitleSettingsCommand = new RelayCommand(OpenSubtitleSettings);
        TranslationSettingsCommand = new RelayCommand(OpenTranslationSettings);
        EditJobSubtitleCommand = new RelayCommand(p => { if (p is JobItem j) EditJobSubtitle(j); });
        EditJobSettingsCommand = new RelayCommand(p => { if (p is JobItem j) EditJobSettings(j); });
        ProofreadCommand = new RelayCommand(p => { if (p is JobItem j) Proofread(j); });
        OpenRuntimeFolderCommand = new RelayCommand(EmbeddedRuntime.OpenRuntimeFolder);
        RemoveJobCommand = new RelayCommand(p => { if (p is JobItem j) _scheduler?.Remove(j); });
        RetryJobCommand = new RelayCommand(p => { if (p is JobItem j) _scheduler?.Retry(j); });
        CancelJobCommand = new RelayCommand(p => { if (p is JobItem j) _scheduler?.CancelJob(j); });
        ViewLogCommand = new RelayCommand(p => { if (p is JobItem j) ShowLog(j); });
        StartJobCommand = new RelayCommand(p => { if (p is JobItem j) { _scheduler?.StartSingle(j); RefreshSelectionState(); } });
        HoldJobCommand = new RelayCommand(p => { if (p is JobItem j) { _scheduler?.ToggleHold(j); RefreshSelectionState(); } });
        SelectAllCommand = new RelayCommand(p => SetSelection(p switch
        {
            bool b => b,
            string s when bool.TryParse(s, out var v) => v,
            _ => true
        }));
        StartSelectedCommand = new RelayCommand(StartSelected, () => SelectedCount > 0);
        HoldSelectedCommand = new RelayCommand(HoldSelected, () => SelectedCount > 0);
        RemoveSelectedCommand = new RelayCommand(RemoveSelected, () => SelectedCount > 0);
        EditSelectedSettingsCommand = new RelayCommand(EditSelectedSettings, () => SelectedCount > 0);
        CompareJobCommand = new RelayCommand(p => { if (p is JobItem j) OpenCompare(j); });
        ToggleThemeCommand = new RelayCommand(() =>
        {
            ThemeManager.Toggle();
            _settings.Theme = ThemeManager.Current;
            _settings.Save();
            StatusMessage = ThemeManager.Current == "Dark" ? "已切换到深色主题" : "已切换到浅色主题";
            AppendGlobalLog(StatusMessage);
        });
        SetViewCommand = new RelayCommand(p =>
        {
            IsListView = p is string s && s == "list";
            _settings.UseListView = IsListView;
            _settings.Save();
        });
        SetStatusFilterCommand = new RelayCommand(p => { if (p is string s) StatusFilter = s; });
        SetStageFilterCommand = new RelayCommand(p => { if (p is string s) StageFilter = s; });
        ClearCompletedCommand = new RelayCommand(() => _scheduler?.ClearCompleted());
        PreviewJobCommand = new RelayCommand(p => { if (p is JobItem j) Preview(j); });
        AboutCommand = new RelayCommand(() => new AboutWindow { Owner = Application.Current.MainWindow }.ShowDialog());
        ImportManifestCommand = new RelayCommand(ImportManifest);
        ExportManifestCommand = new RelayCommand(() => ExportFile(JobListSerializer.ExportManifest, "任务清单 JSON", "vss-jobs.json", "任务清单"));
        ExportReportCommand = new RelayCommand(() => ExportFile(JobListSerializer.ExportReport, "任务报告 CSV", "vss-report.csv", "任务报告"));

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _refreshTimer.Tick += (_, _) => RefreshAggregates();
        _refreshTimer.Start();
        _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _sessionTimer.Tick += (_, _) => SaveSession();
        _sessionTimer.Start();
    }

    public ObservableCollection<JobItem> Jobs => _scheduler?.Jobs ?? new ObservableCollection<JobItem>();

    private ICollectionView? _filteredJobs;

    /// <summary>界面绑定的任务视图；初始化时必须通知，否则绑定会一直停在 null（列表空白）。</summary>
    public ICollectionView? FilteredJobs
    {
        get => _filteredJobs;
        private set
        {
            _filteredJobs = value;
            OnPropertyChanged();
        }
    }

    public bool IsEngineReady
    {
        get => _isEngineReady;
        private set { if (Set(ref _isEngineReady, value)) RefreshCommands(); }
    }

    public int ConcurrencyIndex => Math.Clamp(_settings.Concurrency, 1, 4) - 1;

    public void SetConcurrency(int value)
    {
        var capped = Math.Clamp(value, 1, 4);
        _settings.Concurrency = capped;
        _settings.Save();
        _scheduler?.UpdateConcurrency(capped);
    }

    public string RuntimeStatus { get => _runtimeStatus; private set => Set(ref _runtimeStatus, value); }
    public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }
    public string GlobalLog { get => _globalLog; private set => Set(ref _globalLog, value); }
    public string StatusFilter { get => _statusFilter; set { if (Set(ref _statusFilter, value)) { ApplyFilter(); RefreshCommands(); } } }
    public string StageFilter { get => _stageFilter; set { if (Set(ref _stageFilter, value)) ApplyFilter(); } }
    public JobItem? SelectedJob { get => _selectedJob; set => Set(ref _selectedJob, value); }

    public int TotalCount => Jobs.Count;
    public bool HasNoJobs => TotalCount == 0;
    public int ImportedCount => Jobs.Count(j => j.Stage == JobStage.Imported);
    public int ProbingCount => Jobs.Count(j => j.Stage == JobStage.Probing);
    public int SubtitlesCount => Jobs.Count(j => j.Stage == JobStage.Subtitles);
    public int SubtitleStageCount => SubtitlesCount + TranslatingCount;
    public int TranslatingCount => Jobs.Count(j => j.Stage == JobStage.Translating);
    public int EncodingCount => Jobs.Count(j => j.Stage == JobStage.Encoding);
    public int CompletedCount => Jobs.Count(j => j.Stage == JobStage.Completed);
    public int FailedCount => Jobs.Count(j => j.Stage == JobStage.Failed);
    public int ActiveCount => ProbingCount + SubtitlesCount + TranslatingCount + EncodingCount;
    public double OverallProgress => TotalCount == 0 ? 0 : Jobs.Average(j => j.Stage == JobStage.Completed ? 100.0 : j.Progress);
    public bool IsRunning => _scheduler?.IsRunning ?? false;
    public bool IsPaused => _scheduler?.IsPaused ?? false;

    /// <summary>关闭窗口时是否最小化到托盘</summary>
    public bool MinimizeToTray => _settings.MinimizeToTray;

    /// <summary>当前全局设置（右侧详情面板用来显示"跟随全局"的取值）</summary>
    public AppSettings GlobalSettings => _settings;

    /// <summary>右侧详情面板「保存到本任务」</summary>
    public void ApplyDrawerSettings(JobItem job, AppSettings settings)
    {
        job.SettingsOverride = settings;
        job.AppendLog($"详情面板保存转换设置：{job.SettingsSummary}");
        StatusMessage = $"{job.FileName} 已保存独立转换设置：{job.SettingsSummary}";
        AppendGlobalLog(StatusMessage);
    }

    /// <summary>右侧详情面板「跟随全局」</summary>
    public void ClearJobSettings(JobItem job)
    {
        job.SettingsOverride = null;
        job.AppendLog("已清除独立转换设置，改为跟随全局");
        StatusMessage = $"{job.FileName} 已恢复跟随全局转换设置";
        AppendGlobalLog(StatusMessage);
    }

    public void OpenOutputDirectory()
    {
        var dir = _settings.OutputDirectory;
        if (string.IsNullOrWhiteSpace(dir))
        {
            var last = Jobs.LastOrDefault(j => !string.IsNullOrWhiteSpace(j.OutputPath) && File.Exists(j.OutputPath));
            if (last is not null) dir = Path.GetDirectoryName(last.OutputPath) ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            StatusMessage = "还没有可打开的输出目录：请先在「全局设置」里指定输出目录，或等一个任务完成";
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = "打开输出目录失败：" + ex.Message;
        }
    }

    /// <summary>预计剩余时间：运行中任务的 ETA + 未开始任务按已完成任务的平均耗时推算</summary>
    public string RemainingText
    {
        get
        {
            var active = Jobs.Where(j => j.IsActive).Select(j => ParseEta(j.Eta)).Where(v => v.HasValue).Sum(v => v!.Value);
            var avg = AverageJobSeconds();
            var pending = Jobs.Count(j => j.Stage == JobStage.Imported && !j.IsHeld);
            var est = active + (avg.HasValue ? avg.Value * pending : 0);
            if (est <= 0) return active > 0 ? "剩余 --" : "";
            var per = Math.Max(1, _settings.Concurrency);
            return $"剩余 ≈ {FormatSpan(est / per)}";
        }
    }

    /// <summary>输出体积汇总：已完成用真实大小，未开始按已完成任务的输出/输入比估算</summary>
    public string OutputSizeText
    {
        get
        {
            var done = Jobs.Where(j => j.Stage == JobStage.Completed && File.Exists(j.OutputPath)).ToList();
            long realSize = 0;
            foreach (var j in done)
            {
                try { realSize += new FileInfo(j.OutputPath).Length; } catch { }
            }
            var ratio = 0.0;
            if (done.Count > 0)
            {
                var inSum = done.Sum(j => (double)(j.MediaInfo?.FileSizeBytes ?? 0));
                if (inSum > 0) ratio = realSize / inSum;
            }
            var pendingIn = Jobs.Where(j => j.Stage == JobStage.Imported)
                .Sum(j => (double)(j.MediaInfo?.FileSizeBytes ?? 0));
            var estimated = ratio > 0 ? (long)(pendingIn * ratio) : 0;
            if (realSize == 0 && estimated == 0) return done.Count == 0 && Jobs.Count == 0 ? "" : "输出 --";
            var parts = new List<string>();
            if (realSize > 0) parts.Add($"已完成 {FormatSizeStatic(realSize)}");
            if (estimated > 0) parts.Add($"预计再出 {FormatSizeStatic(estimated)}");
            return "输出 " + string.Join(" · ", parts);
        }
    }

    private double? AverageJobSeconds()
    {
        var spans = Jobs.Where(j => j.StartedAt.HasValue && j.FinishedAt.HasValue)
            .Select(j => (j.FinishedAt!.Value - j.StartedAt!.Value).TotalSeconds)
            .Where(s => s > 0.5).ToList();
        return spans.Count == 0 ? null : spans.Average();
    }

    internal static double? ParseEta(string eta)
    {
        if (string.IsNullOrWhiteSpace(eta)) return null;
        var parts = eta.Split(':');
        if (parts.Length == 2 && int.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var s))
            return m * 60 + s;
        if (parts.Length == 3 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var mm) && int.TryParse(parts[2], out var ss))
            return h * 3600 + mm * 60 + ss;
        return null;
    }

    internal static string FormatSpan(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} 小时 {t.Minutes} 分" : t.TotalMinutes >= 1 ? $"{t.Minutes} 分 {t.Seconds} 秒" : $"{t.Seconds} 秒";
    }

    internal static string FormatSizeStatic(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / 1024.0 / 1024 / 1024:F2} GB",
        >= 1L << 20 => $"{bytes / 1024.0 / 1024:F1} MB",
        _ => $"{bytes / 1024.0:F0} KB"
    };

    public RelayCommand AddFilesCommand { get; }
    public RelayCommand AddFolderCommand { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand PauseCommand { get; }
    public RelayCommand ResumeCommand { get; }
    public RelayCommand CancelAllCommand { get; }
    public RelayCommand RetryFailedCommand { get; }
    public RelayCommand SettingsCommand { get; }
    public RelayCommand SubtitleSettingsCommand { get; }
    public RelayCommand TranslationSettingsCommand { get; }
    public RelayCommand EditJobSubtitleCommand { get; }
    public RelayCommand EditJobSettingsCommand { get; }
    public RelayCommand ProofreadCommand { get; }
    public RelayCommand OpenRuntimeFolderCommand { get; }
    public RelayCommand RemoveJobCommand { get; }
    public RelayCommand RetryJobCommand { get; }
    public RelayCommand CancelJobCommand { get; }
    public RelayCommand ViewLogCommand { get; }
    public RelayCommand SetStatusFilterCommand { get; }
    public RelayCommand SetStageFilterCommand { get; }
    public RelayCommand ClearCompletedCommand { get; }
    public RelayCommand PreviewJobCommand { get; }
    public RelayCommand AboutCommand { get; }
    public RelayCommand ImportManifestCommand { get; }
    public RelayCommand ExportManifestCommand { get; }
    public RelayCommand ExportReportCommand { get; }
    public RelayCommand StartJobCommand { get; }
    public RelayCommand HoldJobCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand StartSelectedCommand { get; }
    public RelayCommand HoldSelectedCommand { get; }
    public RelayCommand RemoveSelectedCommand { get; }
    public RelayCommand EditSelectedSettingsCommand { get; }
    public RelayCommand CompareJobCommand { get; }
    public RelayCommand ToggleThemeCommand { get; }
    public RelayCommand SetViewCommand { get; }

    public async Task InitializeAsync()
    {
        ThemeManager.Apply(_settings.Theme);
        try
        {
            var progress = new Progress<string>(msg =>
            {
                RuntimeStatus = msg;
                AppendGlobalLog(msg);
            });
            var paths = await EmbeddedRuntime.EnsureExtractedAsync(progress);
            _paths = paths;
            _scheduler = new BatchScheduler(paths, _settings);
            _scheduler.StatusChanged += (_, msg) =>
            {
                StatusMessage = msg;
                AppendGlobalLog(msg);
                Application.Current.Dispatcher.BeginInvoke(RefreshAggregates);
            };
            FilteredJobs = CollectionViewSource.GetDefaultView(Jobs);
            FilteredJobs.Filter = FilterPredicate;
            RuntimeStatus = "内置 FFmpeg 引擎已就绪（无需安装）";
            IsEngineReady = true;
            OnPropertyChanged(nameof(Jobs));
            RestoreSession();
            RefreshAggregates();
        }
        catch (Exception ex)
        {
            RuntimeStatus = "内置引擎初始化失败";
            StatusMessage = ex.Message;
            System.Windows.MessageBox.Show($"内置 FFmpeg 引擎释放失败：{ex.Message}\n请检查磁盘空间或 %LOCALAPPDATA% 写入权限。",
                "初始化失败", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    public void DropPaths(IEnumerable<string> paths)
    {
        if (!EnsureEngineReadyForAdding()) return;
        var files = new List<string>();
        var added = 0;
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) added += _scheduler?.EnqueueFolder(path, recursive: true) ?? 0;
            else if (File.Exists(path)) files.Add(path);
        }
        if (files.Count > 0) added += _scheduler?.EnqueueFiles(files) ?? 0;
        ReportAddResult(added);
        RefreshAggregates();
    }

    private bool EnsureEngineReadyForAdding()
    {
        if (IsEngineReady) return true;
        StatusMessage = "内置引擎还在初始化，请等状态变成「引擎已就绪」后再添加文件";
        return false;
    }

    private void ReportAddResult(int added)
    {
        if (added > 0)
        {
            StatusMessage = $"已加入队列 {added} 个视频（共 {TotalCount} 个任务）";
            AppendGlobalLog(StatusMessage);
            return;
        }
        StatusMessage = "没有新增任务：所选文件可能重复、不是视频，或已被跳过";
        AppendGlobalLog(StatusMessage);
    }

    private void AddFiles()
    {
        if (!EnsureEngineReadyForAdding()) return;
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = "选择视频文件",
            Filter = "视频文件|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.ts;*.flv;*.wmv;*.mpg;*.mpeg|所有文件|*.*"
        };
        var added = 0;
        if (dlg.ShowDialog() != true)
        {
            RefreshAggregates();
            return;
        }
        added = _scheduler?.EnqueueFiles(dlg.FileNames) ?? 0;
        ReportAddResult(added);
        RefreshAggregates();
    }

    private void AddFolder()
    {
        if (!EnsureEngineReadyForAdding()) return;
        using var dlg = new WinForms.FolderBrowserDialog { Description = "选择视频文件夹（含子目录）" };
        var added = 0;
        if (dlg.ShowDialog() == WinForms.DialogResult.OK) added = _scheduler?.EnqueueFolder(dlg.SelectedPath, true) ?? 0;
        ReportAddResult(added);
        RefreshAggregates();
    }

    private void OpenSettings()
    {
        var window = new SettingsWindow(_settings.Clone());
        if (window.ShowDialog() == true)
        {
            var updated = window.Result;
            updated.Save();
            // 整体同步，避免新增字段（画质模式/目标体积/preset/音轨/裁剪/主题等）保存后内存仍是旧值
            _settings.CopyFrom(updated);
            _scheduler?.UpdateConcurrency(updated.Concurrency);
            ThemeManager.Apply(_settings.Theme);
            StatusMessage = "全局设置已保存，将应用于之后开始的任务";
            AppendGlobalLog(StatusMessage);
        }
    }

    private void OpenSubtitleSettings()
    {
        if (_paths is null) return;
        var window = new SubtitleWindow(_settings.Subtitle.Clone(), _paths)
        {
            Owner = Application.Current.MainWindow
        };
        if (window.ShowDialog() == true)
        {
            _settings.Subtitle = window.Result;
            _settings.Save();
            StatusMessage = $"全局字幕方案已更新：{window.Result}";
            AppendGlobalLog(StatusMessage);
        }
    }

    private void OpenTranslationSettings()
    {
        if (_paths is null) return;
        var window = new TranslationWindow(_settings.Translation.Clone(),
            _settings.CacheRetentionDays, _settings.CacheMaxEntries)
        {
            Owner = Application.Current.MainWindow
        };
        if (window.ShowDialog() == true)
        {
            _settings.Translation = window.Result;
            _settings.CacheRetentionDays = window.ResultCacheRetentionDays;
            _settings.CacheMaxEntries = window.ResultCacheMaxEntries;
            _settings.Save();
            StatusMessage = $"翻译设置已保存：{(window.Result.Default.Enabled ? "已启用字幕翻译" : "未启用字幕翻译")}";
            AppendGlobalLog(StatusMessage);
        }
    }

    private void EditJobSubtitle(JobItem job)
    {
        if (_paths is null) return;
        var initial = job.SubtitleOverride ?? job.SettingsOverride?.Subtitle ?? _settings.Subtitle;
        var window = new SubtitleWindow(initial, _paths, job.FilePath, job.MediaInfo,
            _settings.Subtitle, _settings.Translation, job.TranslationOverride)
        {
            Owner = Application.Current.MainWindow
        };
        if (window.ShowDialog() == true)
        {
            job.SubtitleOverride = window.Result;
            job.TranslationOverride = window.ResultTranslationOverride;
            StatusMessage = $"已设置 {job.FileName} 的字幕方案：{window.Result}" +
                            (window.ResultTranslationOverride is not null ? $"（翻译{(window.ResultTranslationOverride.Enabled ? "开启" : "关闭")}）" : "");
            job.AppendLog($"单任务字幕方案：{StatusMessage}");
            AppendGlobalLog(StatusMessage);
        }
    }

    private void EditJobSettings(JobItem job) => EditSettingsFor(new List<JobItem> { job }, job);

    private void EditSelectedSettings()
    {
        var selected = SelectedJobs().ToList();
        if (selected.Count == 0) return;
        EditSettingsFor(selected, selected[0]);
    }

    private void EditSettingsFor(List<JobItem> targets, JobItem primary)
    {
        var initial = (primary.SettingsOverride ?? _settings).Clone();
        var title = targets.Count == 1
            ? $"单任务转换设置 · {primary.FileName}"
            : $"批量转换设置 · {targets.Count} 个任务";
        var window = new SettingsWindow(initial, title, jobMode: true, batchCount: targets.Count)
        {
            Owner = Application.Current.MainWindow
        };
        if (window.ShowDialog() != true) return;

        var applied = 0;
        var seen = new HashSet<JobItem>();
        void Apply(JobItem target)
        {
            if (!seen.Add(target)) return;
            target.SettingsOverride = window.UseGlobalRequested ? null : window.Result.Clone();
            target.AppendLog(window.UseGlobalRequested
                ? "已切换为跟随全局转换设置"
                : $"单任务转换设置：{target.SettingsSummary}");
            applied++;
        }

        foreach (var t in targets) Apply(t);
        if (window.ApplyToAll)
        {
            foreach (var other in _scheduler?.Jobs.Where(j => j.Stage == JobStage.Imported).ToList()
                                 ?? new List<JobItem>())
                Apply(other);
        }

        StatusMessage = window.UseGlobalRequested
            ? (applied > 1 ? $"{applied} 个任务已恢复跟随全局转换设置" : $"{primary.FileName} 已恢复跟随全局转换设置")
            : (applied > 1
                ? $"{applied} 个任务已应用独立转换设置：{primary.SettingsSummary}"
                : $"{primary.FileName} 已应用独立转换设置：{primary.SettingsSummary}") +
              (window.ApplyToAll && applied > targets.Count ? $"（含其它未开始任务，共 {applied} 个）" : "");
        AppendGlobalLog(StatusMessage);
        RefreshSelectionState();
    }

    public void MoveJob(string sourcePath, string? targetPath, bool below)
    {
        if (_scheduler is null || string.IsNullOrEmpty(targetPath) ||
            string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase)) return;
        var jobs = _scheduler.Jobs;
        var src = jobs.FirstOrDefault(j => string.Equals(j.FilePath, sourcePath, StringComparison.OrdinalIgnoreCase));
        var dst = jobs.FirstOrDefault(j => string.Equals(j.FilePath, targetPath, StringComparison.OrdinalIgnoreCase));
        if (src is null || dst is null) return;
        var from = jobs.IndexOf(src);
        var to = jobs.IndexOf(dst);
        if (below) to++;
        if (from < to) to--;
        to = Math.Clamp(to, 0, jobs.Count - 1);
        if (from == to) return;
        jobs.Move(from, to);
        StatusMessage = $"已调整任务顺序：{src.FileName} 现在第 {to + 1} 位";
        AppendGlobalLog(StatusMessage);
    }

    public IEnumerable<JobItem> SelectedJobs() => Jobs.Where(j => j.IsSelected);

    public int SelectedCount => Jobs.Count(j => j.IsSelected);

    public bool HasSelection => SelectedCount > 0;

    public string SelectionText => SelectedCount == 0 ? "未选中任务" : $"已选 {SelectedCount} 个";

    private bool _isListView;
    public bool IsListView
    {
        get => _isListView;
        set { if (Set(ref _isListView, value)) OnPropertyChanged(nameof(IsCardView)); }
    }
    public bool IsCardView => !_isListView;

    public void RefreshSelectionState()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        foreach (var cmd in new[] { StartSelectedCommand, HoldSelectedCommand, RemoveSelectedCommand, EditSelectedSettingsCommand })
            cmd.RaiseCanExecuteChanged();
    }

    public void SetSelection(bool select)
    {
        // 只对当前筛选出来、还没完成的任务生效，避免误选已完成项
        foreach (var job in FilteredJobs?.Cast<JobItem>().ToList() ?? Jobs.ToList())
            job.IsSelected = select && !job.IsFinished;
        RefreshSelectionState();
    }

    public void StartSelected()
    {
        foreach (var job in SelectedJobs().ToList())
            _scheduler?.StartSingle(job);
        RefreshSelectionState();
    }

    public void HoldSelected()
    {
        var list = SelectedJobs().ToList();
        foreach (var job in list) _scheduler?.ToggleHold(job);
        RefreshSelectionState();
    }

    public void RemoveSelected()
    {
        foreach (var job in SelectedJobs().ToList()) _scheduler?.Remove(job);
        RefreshSelectionState();
    }

    private void OpenCompare(JobItem job)
    {
        if (_paths is null) return;
        if (!File.Exists(job.FilePath))
        {
            StatusMessage = "源文件不存在，无法对比。";
            return;
        }
        var settings = job.SettingsOverride ?? _settings;
        new CompareWindow(job, settings, _paths) { Owner = Application.Current.MainWindow }.ShowDialog();
    }

    private void Proofread(JobItem job)
    {
        if (job.TranslationResult is null) return;
        var window = new SubtitleEditorWindow(job) { Owner = Application.Current.MainWindow };
        if (window.ShowDialog() == true && window.RerunRequested)
            _scheduler?.Retry(job);
    }

    private static void ShowLog(JobItem job)
    {
        new LogWindow(job.FileName, job.GetLogText()).ShowDialog();
    }

    private void Preview(JobItem job)
    {
        if (!File.Exists(job.FilePath))
        {
            StatusMessage = $"源文件不存在，无法预览：{job.FilePath}";
            return;
        }
        new PreviewWindow(job) { Owner = Application.Current.MainWindow }.Show();
    }

    private void ImportManifest()
    {
        if (!IsEngineReady) return;
        var dlg = new OpenFileDialog
        {
            Title = "导入任务清单",
            Filter = "任务清单|*.json;*.vss.json|所有文件|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var entries = JobListSerializer.ImportManifest(dlg.FileName);
            var added = _scheduler?.EnqueueManifest(entries) ?? 0;
            StatusMessage = $"已导入 {added} 个任务（清单共 {entries.Count} 项，缺失文件已跳过）";
            AppendGlobalLog(StatusMessage);
            RefreshAggregates();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"任务清单导入失败：{ex.Message}", "导入清单",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportFile(Action<IEnumerable<JobItem>, string> exporter, string filter, string defaultName, string label)
    {
        if (Jobs.Count == 0)
        {
            StatusMessage = "当前队列为空，无需导出";
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultName,
            Filter = filter,
            Title = $"导出{label}"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            exporter(Jobs, dlg.FileName);
            StatusMessage = $"{label}已导出：{dlg.FileName}";
            AppendGlobalLog(StatusMessage);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"{label}导出失败：{ex.Message}", $"导出{label}",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool FilterPredicate(object obj)
    {
        if (obj is not JobItem job) return false;
        var okStage = string.IsNullOrEmpty(StageFilter) || StageFilter switch
        {
            "导入" => job.Stage == JobStage.Imported,
            "探测" => job.Stage == JobStage.Probing,
            "字幕处理" => job.Stage is JobStage.Subtitles or JobStage.Translating,
            "字幕翻译" => job.Stage == JobStage.Translating,
            "压制" => job.Stage == JobStage.Encoding,
            "完成" => job.Stage == JobStage.Completed,
            _ => true
        };
        var okStatus = StatusFilter switch
        {
            "进行中" => job.IsActive,
            "已完成" => job.Stage == JobStage.Completed,
            "失败" => job.IsFailed,
            _ => true
        };
        return okStage && okStatus;
    }

    private void ApplyFilter() => FilteredJobs?.Refresh();

    private void RefreshCommands()
    {
        StartCommand.RaiseCanExecuteChanged();
        PauseCommand.RaiseCanExecuteChanged();
        ResumeCommand.RaiseCanExecuteChanged();
        CancelAllCommand.RaiseCanExecuteChanged();
        RetryFailedCommand.RaiseCanExecuteChanged();
    }

    private void RefreshAggregates()
    {
        ApplyFilter();
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(HasNoJobs));
        OnPropertyChanged(nameof(ImportedCount));
        OnPropertyChanged(nameof(ProbingCount));
        OnPropertyChanged(nameof(SubtitlesCount));
        OnPropertyChanged(nameof(SubtitleStageCount));
        OnPropertyChanged(nameof(TranslatingCount));
        OnPropertyChanged(nameof(EncodingCount));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(OverallProgress));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(RemainingText));
        OnPropertyChanged(nameof(OutputSizeText));
        if (SelectedCount > 0) RefreshSelectionState();
        RefreshCommands();
    }

    private void AppendGlobalLog(string line)
    {
        var sb = new StringBuilder(GlobalLog);
        sb.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
        var lines = sb.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        GlobalLog = string.Join('\n', lines.TakeLast(60)) + "\n";
    }

    private static string SessionPath => Path.Combine(AppSettings.SettingsDirectory, "session.json");

    /// <summary>自检 / UI 检查时关闭会话恢复与写盘，避免污染用户真实队列。</summary>
    public static bool SuppressSessionPersistence { get; set; }

    private void RestoreSession()
    {
        if (SuppressSessionPersistence) return;
        if (!File.Exists(SessionPath)) return;
        try
        {
            var entries = JobListSerializer.ImportManifest(SessionPath);
            // 过滤掉自检遗留的临时素材，避免测试文件出现在用户队列里
            entries = entries.Where(en =>
            {
                var name = Path.GetFileName(en.FilePath);
                return !(name.StartsWith("vss-", StringComparison.OrdinalIgnoreCase) &&
                         en.FilePath.Contains(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase));
            }).ToList();
            var added = entries.Count > 0 ? _scheduler?.EnqueueManifest(entries) ?? 0 : 0;
            if (added > 0)
            {
                StatusMessage = $"已自动恢复上次未完成的 {added} 个任务（可点击「开始全部」继续）";
                AppendGlobalLog(StatusMessage);
            }
        }
        catch
        {
            // 会话文件损坏时忽略，不影响正常启动
        }
        finally
        {
            try { File.Delete(SessionPath); } catch { }
        }
    }

    private void SaveSession()
    {
        if (SuppressSessionPersistence) return;
        if (!IsEngineReady || _scheduler is null) return;
        try
        {
            var pending = Jobs.Where(j => !j.IsFinished || j.IsFailed).ToList();
            if (pending.Count == 0)
            {
                if (File.Exists(SessionPath)) File.Delete(SessionPath);
                return;
            }
            JobListSerializer.ExportManifest(pending, SessionPath);
        }
        catch
        {
            // 持久化失败不影响主流程
        }
    }

    public void Dispose()
    {
        _refreshTimer.Stop();
        _sessionTimer.Stop();
        SaveSession();
        _scheduler?.Dispose();
    }
}
