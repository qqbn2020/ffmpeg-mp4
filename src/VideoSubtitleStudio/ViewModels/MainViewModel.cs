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

    public ICollectionView? FilteredJobs { get; private set; }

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

    public async Task InitializeAsync()
    {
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
        if (!IsEngineReady) return;
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) _scheduler?.EnqueueFolder(path, recursive: true);
            else if (File.Exists(path)) files.Add(path);
        }
        if (files.Count > 0) _scheduler?.EnqueueFiles(files);
        RefreshAggregates();
    }

    private void AddFiles()
    {
        if (!IsEngineReady) return;
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = "选择视频文件",
            Filter = "视频文件|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.ts;*.flv;*.wmv;*.mpg;*.mpeg|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true) _scheduler?.EnqueueFiles(dlg.FileNames);
        RefreshAggregates();
    }

    private void AddFolder()
    {
        if (!IsEngineReady) return;
        using var dlg = new WinForms.FolderBrowserDialog { Description = "选择视频文件夹（含子目录）" };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK) _scheduler?.EnqueueFolder(dlg.SelectedPath, true);
        RefreshAggregates();
    }

    private void OpenSettings()
    {
        var window = new SettingsWindow(_settings.Clone());
        if (window.ShowDialog() == true)
        {
            var updated = window.Result;
            updated.Save();
            _settings.OutputFormat = updated.OutputFormat;
            _settings.Quality = updated.Quality;
            _settings.Hardware = updated.Hardware;
            _settings.Resolution = updated.Resolution;
            _settings.Concurrency = updated.Concurrency;
            _settings.OutputDirectory = updated.OutputDirectory;
            _settings.FileNameTemplate = updated.FileNameTemplate;
            _settings.Collision = updated.Collision;
            _settings.HardwareFallback = updated.HardwareFallback;
            _settings.Subtitle = updated.Subtitle;
            _settings.Translation = updated.Translation;
            _scheduler?.UpdateConcurrency(updated.Concurrency);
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

    private void EditJobSettings(JobItem job)
    {
        var initial = (job.SettingsOverride ?? _settings).Clone();
        var window = new SettingsWindow(initial, $"单任务转换设置 · {job.FileName}", jobMode: true)
        {
            Owner = Application.Current.MainWindow
        };
        if (window.ShowDialog() != true) return;

        var applied = 0;
        void Apply(JobItem target)
        {
            target.SettingsOverride = window.UseGlobalRequested ? null : window.Result.Clone();
            target.AppendLog(window.UseGlobalRequested
                ? "已切换为跟随全局转换设置"
                : $"单任务转换设置：{target.SettingsSummary}");
            applied++;
        }

        Apply(job);
        if (window.ApplyToAll)
        {
            foreach (var other in _scheduler?.Jobs.Where(j => j != job && j.Stage == JobStage.Imported).ToList()
                                 ?? new List<JobItem>())
                Apply(other);
        }

        StatusMessage = window.UseGlobalRequested
            ? $"{job.FileName} 已恢复跟随全局转换设置"
            : $"{job.FileName} 已应用独立转换设置：{job.SettingsSummary}" +
              (applied > 1 ? $"（同时应用到 {applied - 1} 个待处理任务）" : "");
        AppendGlobalLog(StatusMessage);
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

    private void RestoreSession()
    {
        if (!File.Exists(SessionPath)) return;
        try
        {
            var entries = JobListSerializer.ImportManifest(SessionPath);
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
