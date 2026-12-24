using System.Diagnostics;
using System.Text;
using System.Windows;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;

namespace VideoSubtitleStudio;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SubtitleParser.EnsureCodePages();
        var startupCheck = e.Args.Any(a => string.Equals(a, "--startupcheck", StringComparison.OrdinalIgnoreCase));
        // 自检类运行不读写用户真实会话队列（避免测试文件混入用户的待办列表）
        if (e.Args.Any(a => a.StartsWith("--selftest", StringComparison.OrdinalIgnoreCase) ||
                            a.StartsWith("--uicheck", StringComparison.OrdinalIgnoreCase) ||
                            a.StartsWith("--e2etest", StringComparison.OrdinalIgnoreCase)))
            ViewModels.MainViewModel.SuppressSessionPersistence = true;
        DispatcherUnhandledException += (_, args) =>
        {
            var log = Path.Combine(Path.GetTempPath(), "vss-startup-error.txt");
            File.AppendAllText(log, $"[{DateTime.Now:HH:mm:ss}] {args.Exception}\n");
            if (!startupCheck)
                System.Windows.MessageBox.Show($"发生未处理的错误：{args.Exception.Message}", "视频字幕批量工作台",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            args.Handled = true;
        };

        if (e.Args.Any(a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunSelfTestAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest3", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunSelfTest3Async();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--e2etest", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = E2ETestRunner.RunAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest4", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunSelfTest4Async();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest5", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RegressionTestRunner.RunAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest6", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = FeatureTestRunner.RunAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest7", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = FeatureTestRunnerB.RunAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--convert", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(a, "--cli", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunCliAsync(e.Args);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest8", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = FeatureTestRunnerC.RunAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest9", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = FeatureTestRunnerD.RunAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest10", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = FeatureTestRunnerE.RunAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--uicheck", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunUiCheckAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest2", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunSelfTest2Async();
            return;
        }

        if (startupCheck)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunStartupCheckAsync();
            return;
        }

        var dumpIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--uidump", StringComparison.OrdinalIgnoreCase));
        if (dumpIndex >= 0 && dumpIndex + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunUiDumpAsync(e.Args[dumpIndex + 1]);
            return;
        }

        // 主题必须在窗口构造前应用，否则控件会先按浅色解析画笔，深色下部分控件不跟随
        try { ThemeManager.Apply(AppSettings.Load().Theme); } catch { }
        new MainWindow().Show();
    }

    private async Task RunCliAsync(string[] args)
    {
        int code;
        try
        {
            code = await CliRunner.RunAsync(args);
        }
        catch (Exception ex)
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "vss-cli-error.txt"), ex + Environment.NewLine);
            code = 1;
        }
        Environment.ExitCode = code;
        Shutdown(code);
    }

    private async Task RunStartupCheckAsync()
    {
        var report = new StringBuilder();
        var ok = false;
        try
        {
            var win = new MainWindow();
            win.Show();
            await Task.Delay(1500);
            report.AppendLine($"TITLE={win.Title}");
            report.AppendLine($"HANDLE={new System.Windows.Interop.WindowInteropHelper(win).Handle}");
            report.AppendLine($"VISIBLE={win.IsVisible}");
            ok = win.IsVisible && !string.IsNullOrWhiteSpace(win.Title);
            report.AppendLine(ok ? "STARTUP PASS" : "STARTUP FAIL");
        }
        catch (Exception ex)
        {
            report.AppendLine("STARTUP ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "vss-startupcheck.txt"), report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            Shutdown(Environment.ExitCode);
        }
    }

    private async Task RunSelfTestAsync()
    {
        var report = new StringBuilder();
        var resultPath = Path.Combine(Path.GetTempPath(), "vss-selftest-result.txt");
        var ok = false;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            report.AppendLine($"RUNTIME ffmpeg={paths.FfmpegPath} ffprobe={paths.FfprobePath}");

            var temp = Path.Combine(Path.GetTempPath(), "vss-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var input = Path.Combine(temp, "sample.mp4");
            var bad = Path.Combine(temp, "corrupt.mp4");
            File.WriteAllBytes(bad, Encoding.ASCII.GetBytes("not a valid video file"));

            var runner = new FfmpegRunner(paths.FfmpegPath);
            var gen = await runner.RunAsync(new[]
            {
                "-f", "lavfi", "-i", "testsrc=duration=2:size=320x240:rate=25",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", input
            }, 2, null, CancellationToken.None);
            if (!gen.Success) throw new InvalidOperationException("生成测试视频失败：" + gen.ErrorText);
            report.AppendLine("GENERATE OK");

            var probe = new MediaProbeService(paths.FfprobePath);
            var info = await probe.ProbeAsync(input, CancellationToken.None);
            report.AppendLine($"PROBE {info.Width}x{info.Height} {info.VideoCodec} {info.DurationSeconds:F2}s");
            if (info.Width != 320 || info.Height != 240 || info.DurationSeconds < 1.5)
                throw new InvalidOperationException("探测结果异常");

            var settings = new AppSettings
            {
                OutputFormat = OutputFormat.Mp4H264,
                Hardware = HardwareMode.Software,
                Concurrency = 2,
                OutputDirectory = temp,
                Collision = CollisionMode.Overwrite
            };
            using var scheduler = new BatchScheduler(paths, settings);
            scheduler.EnqueueFiles(new[] { input, bad });
            scheduler.Start();

            var sw = Stopwatch.StartNew();
            while (scheduler.Jobs.Any(j => !j.IsFinished) && sw.Elapsed < TimeSpan.FromSeconds(90))
                await Task.Delay(200);

            var good = scheduler.Jobs.First(j => j.FilePath == input);
            var broken = scheduler.Jobs.First(j => j.FilePath == bad);
            report.AppendLine($"GOOD stage={good.Stage} output={good.OutputPath} size={(File.Exists(good.OutputPath) ? new FileInfo(good.OutputPath).Length : 0)}");
            report.AppendLine($"BROKEN stage={broken.Stage} error={broken.ErrorMessage}");

            ok = good.Stage == JobStage.Completed &&
                 File.Exists(good.OutputPath) &&
                 new FileInfo(good.OutputPath).Length > 4096 &&
                 broken.Stage == JobStage.Failed;
            report.AppendLine(ok ? "SELFTEST PASS" : "SELFTEST FAIL");
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(resultPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            Shutdown(Environment.ExitCode);
        }
    }

    private static System.Windows.Controls.Button? FindButton(DependencyObject root, string content)
    {
        if (root is System.Windows.Controls.Button b && b.Content is string s && s.Contains(content)) return b;
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindButton(System.Windows.Media.VisualTreeHelper.GetChild(root, i), content);
            if (found is not null) return found;
        }
        return null;
    }

    /// <summary>把主窗口内容渲染成 PNG（不受窗口遮挡/DPI 虚拟化影响，用于界面自查）。</summary>
    private async Task RunUiDumpAsync(string path)
    {
        try
        {
            ViewModels.MainViewModel.SuppressSessionPersistence = false;
            var win = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40 };
            win.Show();
            await Task.Delay(7000);
            var root = (FrameworkElement)win.Content;
            root.Measure(new Size(root.ActualWidth, root.ActualHeight));
            root.Arrange(new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            root.UpdateLayout();
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(root);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var fs = File.Create(path)) encoder.Save(fs);
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "vss-uidump.txt"), path + Environment.NewLine);
        }
        catch (Exception ex)
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "vss-uidump.txt"), "ERR " + ex + Environment.NewLine);
        }
        finally
        {
            Shutdown();
        }
    }

    private async Task RunUiCheckAsync()
    {        var report = new StringBuilder();
        var ok = false;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var win = new SubtitleWindow(new SubtitleOptions { Mode = SubtitleMode.ExternalBurn }, paths);
            win.Show();
            await Task.Delay(800);
            report.AppendLine($"SUBTITLE_TITLE={win.Title}");
            report.AppendLine($"SUBTITLE_HANDLE={new System.Windows.Interop.WindowInteropHelper(win).Handle}");
            report.AppendLine($"SUBTITLE_VISIBLE={win.IsVisible}");
            var main = new MainWindow();
            main.Show();
            await Task.Delay(800);
            report.AppendLine($"MAIN_TITLE={main.Title}");
            report.AppendLine($"MAIN_VISIBLE={main.IsVisible}");
            report.AppendLine($"MAIN_SIZE={main.ActualWidth}x{main.ActualHeight} " +
                              $"workarea={SystemParameters.WorkArea.Width}x{SystemParameters.WorkArea.Height} " +
                              $"dpi={System.Windows.Media.VisualTreeHelper.GetDpi(main).DpiScaleX:F2}");

            // 深色主题：确认画笔可以正常切换
            Services.ThemeManager.Apply("Dark");
            await Task.Delay(200);
            var surface = (System.Windows.Media.SolidColorBrush)Application.Current.Resources["Surface"];
            var flat = FindButton(main, "添加文件");
            report.AppendLine($"THEME surface={surface.Color} flat_bg={(flat?.Background as System.Windows.Media.SolidColorBrush)?.Color}");
            Services.ThemeManager.Apply("Light");
            await Task.Delay(200);
            if (surface.Color != System.Windows.Media.Color.FromRgb(0x1B, 0x1E, 0x24))
                throw new InvalidOperationException("深色主题没有把画布切成深色");
            Services.ThemeManager.Apply("Light");
            await Task.Delay(200);
            var trWin = new TranslationWindow(new TranslationSettings()) { Owner = main };
            trWin.Show();
            await Task.Delay(500);
            report.AppendLine($"TRANSLATION_VISIBLE={trWin.IsVisible}");
            var fakeJob = new JobItem
            {
                FilePath = @"C:\demo\sample.mp4",
                TranslationResult = new TranslationResult
                {
                    ProviderName = "UI Check",
                    Original = { new SubtitleCue { Index = 1, Text = "Hello", Start = TimeSpan.Zero, End = TimeSpan.FromSeconds(2) } },
                    Translated = { new SubtitleCue { Index = 1, Text = "你好", Start = TimeSpan.Zero, End = TimeSpan.FromSeconds(2) } }
                }
            };
            var editorWin = new SubtitleEditorWindow(fakeJob) { Owner = main };
            editorWin.Show();
            await Task.Delay(500);
            report.AppendLine($"EDITOR_VISIBLE={editorWin.IsVisible}");
            var aboutWin = new AboutWindow { Owner = main };
            aboutWin.Show();
            await Task.Delay(400);
            var licenseLines = aboutWin.FindName("LicenseBox") is System.Windows.Controls.TextBox lb
                ? lb.Text.Split('\n').Length : 0;
            report.AppendLine($"ABOUT_VISIBLE={aboutWin.IsVisible} GPL_LINES={licenseLines}");

            // 新增窗口：单任务/批量转换设置、画质对比、列表视图
            var jobSettingsWin = new SettingsWindow(new AppSettings(), "单任务转换设置 · demo.mp4", jobMode: true) { Owner = main };
            jobSettingsWin.Show();
            await Task.Delay(400);
            report.AppendLine($"JOBSETTINGS_TITLE={jobSettingsWin.Title} VISIBLE={jobSettingsWin.IsVisible}");

            var batchSettingsWin = new SettingsWindow(new AppSettings(), "批量转换设置 · 3 个任务", jobMode: true, batchCount: 3) { Owner = main };
            batchSettingsWin.Show();
            await Task.Delay(300);
            report.AppendLine($"BATCHSETTINGS_TITLE={batchSettingsWin.Title} VISIBLE={batchSettingsWin.IsVisible}");

            var demoJob = new JobItem
            {
                FilePath = @"C:\demo\sample.mp4",
                MediaInfo = new MediaInfo { DurationSeconds = 60, Width = 1920, Height = 1080 }
            };
            var compareWin = new CompareWindow(demoJob, new AppSettings(), paths) { Owner = main };
            compareWin.Show();
            await Task.Delay(400);
            report.AppendLine($"COMPARE_VISIBLE={compareWin.IsVisible} TITLE={compareWin.Title}");

            var vm = main.DataContext as VideoSubtitleStudio.ViewModels.MainViewModel;
            vm!.IsListView = true;
            await Task.Delay(300);
            report.AppendLine($"LISTVIEW={vm.IsListView} CARDVIEW={vm.IsCardView}");

            // 选择视频后应立刻在列表里出现：加一个真实文件，检查列表行数
            var demoFile = Path.Combine(Path.GetTempPath(), "vss-uicheck-demo.mp4");
            if (!File.Exists(demoFile)) await File.WriteAllBytesAsync(demoFile, new byte[1024]);
            vm.DropPaths(new[] { demoFile });
            await Task.Delay(800);
            var listView = main.FindName("JobList") as System.Windows.Controls.ListView;
            report.AppendLine($"AFTER_ADD total={vm.TotalCount} listview_visible={vm.IsListView} rows={listView?.Items.Count} " +
                              $"hasnojobs={vm.HasNoJobs}");
            if (vm.TotalCount < 1 || (listView?.Items.Count ?? 0) < 1)
                throw new InvalidOperationException("选择视频后任务列表没有出现条目");

            // 选中一行后右侧详情抽屉应出现并可保存
            if (listView is not null) listView.SelectedIndex = 0;
            await Task.Delay(500);
            var drawer = main.FindName("DrawerPanel") as System.Windows.FrameworkElement;
            var drawerTitle = main.FindName("DrawerTitle") as System.Windows.Controls.TextBlock;
            report.AppendLine($"DRAWER visible={drawer?.Visibility} title={drawerTitle?.Text} selected={vm.SelectedJob?.FileName}");
            if (drawer is null || drawer.Visibility != System.Windows.Visibility.Visible || string.IsNullOrWhiteSpace(drawerTitle?.Text))
                throw new InvalidOperationException("选中任务后右侧详情抽屉没有显示");

            if (main.FindName("FmtMkv") is System.Windows.Controls.RadioButton mkv)
            {
                mkv.IsChecked = true;
                main.GetType().GetMethod("SaveDrawer_Click", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.Invoke(main, new object?[] { main, new System.Windows.RoutedEventArgs() });
                await Task.Delay(200);
                report.AppendLine($"DRAWER_SAVE summary={vm.SelectedJob?.SettingsSummary} has_own={vm.SelectedJob?.HasOwnSettings}");
                if (vm.SelectedJob?.HasOwnSettings != true || !(vm.SelectedJob!.SettingsSummary.Contains("MKV")))
                    throw new InvalidOperationException("详情面板保存没有写回任务级设置");
            }

            vm.IsListView = false;
            await Task.Delay(200);

            ok = win.IsVisible && main.IsVisible && trWin.IsVisible && editorWin.IsVisible
                 && aboutWin.IsVisible && licenseLines > 600
                 && jobSettingsWin.IsVisible && batchSettingsWin.IsVisible && compareWin.IsVisible;
            report.AppendLine(ok ? "UICHECK PASS" : "UICHECK FAIL");
        }
        catch (Exception ex)
        {
            report.AppendLine("UICHECK ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "vss-uicheck.txt"), report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            Shutdown(Environment.ExitCode);
        }
    }

    private async Task RunSelfTest2Async()
    {
        var report = new StringBuilder();
        var resultPath = Path.Combine(Path.GetTempPath(), "vss-selftest2-result.txt");
        var ok = false;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var runner = new FfmpegRunner(paths.FfmpegPath);
            var probe = new MediaProbeService(paths.FfprobePath);
            var temp = Path.Combine(Path.GetTempPath(), "vss-selftest2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);

            var utf8Srt = Path.Combine(temp, "zh.srt");
            await File.WriteAllTextAsync(utf8Srt,
                "1\n00:00:00,200 --> 00:00:03,800\n你好，世界 · 字幕测试\n", new UTF8Encoding(false));
            var gbkSrt = Path.Combine(temp, "gbk.srt");
            SubtitleParser.EnsureCodePages();
            report.AppendLine($"CODEPAGES count={Encoding.GetEncodings().Length} gb18030={Encoding.GetEncodings().Any(e => e.Name == "gb18030")}");
            await File.WriteAllTextAsync(gbkSrt,
                "1\n00:00:00,200 --> 00:00:03,800\n简体中文 GBK 编码字幕\n", Encoding.GetEncoding("GB18030"));

            var embedded = Path.Combine(temp, "embedded.mp4");
            var gen = await runner.RunAsync(new[]
            {
                "-f", "lavfi", "-i", "testsrc=duration=4:size=640x360:rate=25",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=4",
                "-i", utf8Srt,
                "-map", "0:v:0", "-map", "1:a:0", "-map", "2:s:0",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-c:s", "mov_text", "-shortest", embedded
            }, 4, null, CancellationToken.None);
            if (!gen.Success) throw new InvalidOperationException("生成内嵌字幕测试视频失败：" + gen.ErrorText);
            var info = await probe.ProbeAsync(embedded, CancellationToken.None);
            report.AppendLine($"SOURCE {info.Width}x{info.Height} subs={info.SubtitleTracks.Count} codec={info.SubtitleTracks.FirstOrDefault()?.Codec}");
            if (info.SubtitleTracks.Count != 1 || !info.SubtitleTracks[0].IsText)
                throw new InvalidOperationException("内嵌字幕轨探测异常");

            var parsedUtf8 = SubtitleParser.Load(utf8Srt);
            var parsedGbk = SubtitleParser.Load(gbkSrt);
            report.AppendLine($"PARSER utf8={parsedUtf8.EncodingName}/{parsedUtf8.Document.Cues.Count} gbk={parsedGbk.EncodingName}/{parsedGbk.Document.Cues[0].Text}");
            if (parsedUtf8.Document.Cues.Count != 1 || !parsedUtf8.Document.Cues[0].Text.Contains("你好，世界"))
                throw new InvalidOperationException("UTF-8 字幕解析异常");
            if (!parsedGbk.Document.Cues[0].Text.Contains("简体中文 GBK 编码字幕"))
                throw new InvalidOperationException("GB18030 字幕解析异常");

            async Task<JobItem> RunCase(string label, OutputFormat format, SubtitleOptions options, string? inputOverride = null)
            {
                var settings = new AppSettings
                {
                    OutputFormat = format,
                    Hardware = HardwareMode.Software,
                    Concurrency = 1,
                    OutputDirectory = temp,
                    FileNameTemplate = "{name}_" + label,
                    Collision = CollisionMode.Overwrite
                };
                using var scheduler = new BatchScheduler(paths, settings);
                scheduler.EnqueueFiles(new[] { inputOverride ?? embedded });
                scheduler.Jobs[0].SubtitleOverride = options;
                scheduler.Start();
                var sw = Stopwatch.StartNew();
                while (scheduler.Jobs[0].IsActive && sw.Elapsed < TimeSpan.FromSeconds(90))
                    await Task.Delay(150);
                return scheduler.Jobs[0];
            }

            // 1. 仅提取内嵌字幕
            var extract = await RunCase("extract", OutputFormat.Mp4H264, new SubtitleOptions
            {
                Mode = SubtitleMode.ExtractEmbedded, EmbeddedTrackIndex = 0,
                ExtractFormat = "srt", LanguageTag = "zh"
            });
            var extractText = File.Exists(extract.OutputPath) ? await File.ReadAllTextAsync(extract.OutputPath) : "";
            report.AppendLine($"EXTRACT stage={extract.Stage} file={Path.GetFileName(extract.OutputPath)} content={extractText.Contains("你好，世界")}");
            if (extract.Stage != JobStage.Completed || !extractText.Contains("你好，世界"))
                throw new InvalidOperationException("提取内嵌字幕失败：" + extract.ErrorMessage);

            // 2. 内嵌软字幕直接压制
            var embBurn = await RunCase("embburn", OutputFormat.Mp4H264, new SubtitleOptions
            {
                Mode = SubtitleMode.EmbeddedBurn, EmbeddedTrackIndex = 0
            });
            var embBurnInfo = embBurn.Stage == JobStage.Completed ? await probe.ProbeAsync(embBurn.OutputPath, CancellationToken.None) : null;
            report.AppendLine($"EMBED_BURN stage={embBurn.Stage} subs={embBurnInfo?.SubtitleTracks.Count} size={(File.Exists(embBurn.OutputPath) ? new FileInfo(embBurn.OutputPath).Length : 0)}");
            if (embBurn.Stage != JobStage.Completed || embBurnInfo?.SubtitleTracks.Count != 0)
                throw new InvalidOperationException("内嵌字幕直压失败：" + embBurn.ErrorMessage);

            // 3. GBK 外挂字幕硬压制
            var extBurn = await RunCase("extburn", OutputFormat.Mp4H264, new SubtitleOptions
            {
                Mode = SubtitleMode.ExternalBurn, ExternalPath = gbkSrt
            });
            var extBurnInfo = extBurn.Stage == JobStage.Completed ? await probe.ProbeAsync(extBurn.OutputPath, CancellationToken.None) : null;
            report.AppendLine($"EXT_BURN stage={extBurn.Stage} subs={extBurnInfo?.SubtitleTracks.Count} size={(File.Exists(extBurn.OutputPath) ? new FileInfo(extBurn.OutputPath).Length : 0)}");
            if (extBurn.Stage != JobStage.Completed || extBurnInfo?.SubtitleTracks.Count != 0)
                throw new InvalidOperationException("外挂字幕硬压失败：" + extBurn.ErrorMessage + " LOG=" + extBurn.GetLogText().Replace("\n", " | "));

            // 4. 外挂字幕软封装 MKV（ASS 保留样式）
            var softMkv = await RunCase("softmkv", OutputFormat.MkvH264, new SubtitleOptions
            {
                Mode = SubtitleMode.ExternalSoft, ExternalPath = utf8Srt, LanguageTag = "chi"
            });
            var softMkvInfo = softMkv.Stage == JobStage.Completed ? await probe.ProbeAsync(softMkv.OutputPath, CancellationToken.None) : null;
            report.AppendLine($"SOFT_MKV stage={softMkv.Stage} subs={softMkvInfo?.SubtitleTracks.Count} codec={softMkvInfo?.SubtitleTracks.FirstOrDefault()?.Codec}");
            if (softMkv.Stage != JobStage.Completed || softMkvInfo?.SubtitleTracks.Count != 1 || softMkvInfo.SubtitleTracks[0].Codec != "ass")
                throw new InvalidOperationException("MKV 软封装失败：" + softMkv.ErrorMessage);

            // 5. 外挂字幕软封装 MP4（mov_text）
            var softMp4 = await RunCase("softmp4", OutputFormat.Mp4H264, new SubtitleOptions
            {
                Mode = SubtitleMode.ExternalSoft, ExternalPath = utf8Srt, LanguageTag = "chi"
            });
            var softMp4Info = softMp4.Stage == JobStage.Completed ? await probe.ProbeAsync(softMp4.OutputPath, CancellationToken.None) : null;
            report.AppendLine($"SOFT_MP4 stage={softMp4.Stage} subs={softMp4Info?.SubtitleTracks.Count} codec={softMp4Info?.SubtitleTracks.FirstOrDefault()?.Codec}");
            if (softMp4.Stage != JobStage.Completed || softMp4Info?.SubtitleTracks.Count != 1 || softMp4Info.SubtitleTracks[0].Codec != "mov_text")
                throw new InvalidOperationException("MP4 软封装失败：" + softMp4.ErrorMessage);

            // 6. 失败隔离与中文错误提示
            var missing = await RunCase("missing", OutputFormat.Mp4H264, new SubtitleOptions
            {
                Mode = SubtitleMode.ExternalBurn, ExternalPath = Path.Combine(temp, "not-exist.srt")
            });
            report.AppendLine($"MISSING_SUB stage={missing.Stage} error={missing.ErrorMessage}");
            if (missing.Stage != JobStage.Failed || !missing.ErrorMessage.Contains("未找到外挂字幕文件"))
                throw new InvalidOperationException("字幕缺失时的失败隔离异常");

            // 7. 预览帧
            var preview = await new SubtitleService(runner).CapturePreviewAsync(embedded, info,
                new SubtitleOptions { Mode = SubtitleMode.ExternalBurn, ExternalPath = utf8Srt }, 1.0, runner, CancellationToken.None);
            report.AppendLine($"PREVIEW png_bytes={preview?.Length ?? 0}");
            if (preview is null || preview.Length < 1024) throw new InvalidOperationException("压制预览帧生成失败");

            // 8. 位图字幕 overlay 滤镜串构造
            var bitmapPlan = new SubtitlePlan { Mode = SubtitleMode.EmbeddedBurn, EmbeddedTrackIndex = 0, IsBitmap = true };
            var (_, fc, map) = SubtitleFilterBuilder.Build(bitmapPlan, "input.mkv", "scale=-2:720");
            report.AppendLine($"BITMAP_FILTER {fc} map={map}");
            if (fc is null || !fc.Contains("[0:s:0]overlay") || map != "[v]")
                throw new InvalidOperationException("位图字幕 overlay 滤镜构造异常");

            ok = true;
            report.AppendLine("SELFTEST2 PASS");
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST2 ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(resultPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            Shutdown(Environment.ExitCode);
        }
    }

    private async Task RunSelfTest3Async()
    {
        var report = new StringBuilder();
        var resultPath = Path.Combine(Path.GetTempPath(), "vss-selftest3-result.txt");
        var ok = false;
        using var mock = new MockTranslationServer();
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var runner = new FfmpegRunner(paths.FfmpegPath);
            var probe = new MediaProbeService(paths.FfprobePath);
            var temp = Path.Combine(Path.GetTempPath(), "vss-selftest3-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);

            var originalSettings = AppSettings.Load();

            // 1. DPAPI 与配置落盘加密
            var secret = "sk-selftest-secret-123";
            var encrypted = SecretStore.Encrypt(secret);
            var decrypted = SecretStore.Decrypt(encrypted);
            var testSettings = new AppSettings();
            testSettings.Translation.Providers[1].ApiKey = secret;
            testSettings.Save();
            var savedRaw = File.ReadAllText(Path.Combine(AppSettings.SettingsDirectory, "settings.json"));
            var loaded = AppSettings.Load();
            report.AppendLine($"DPAPI roundtrip={decrypted == secret} plaintext_in_file={savedRaw.Contains(secret)} loaded_key={loaded.Translation.Providers[1].ApiKey == secret}");
            if (decrypted != secret || savedRaw.Contains(secret) || loaded.Translation.Providers[1].ApiKey != secret)
                throw new InvalidOperationException("API Key DPAPI 加密或配置文件回落异常");

            // 2. 双协议连通测试
            var ollamaCfg = new TranslationProviderConfig
            {
                Type = TranslationProviderType.Ollama, BaseUrl = mock.BaseUrl, Model = "mock-translator", Concurrency = 1
            };
            var openaiCfg = new TranslationProviderConfig
            {
                Type = TranslationProviderType.OpenAICompatible, BaseUrl = mock.BaseUrl + "/v1",
                Model = "mock-gpt", ApiKey = "sk-mock", Concurrency = 2
            };
            using (var p1 = TranslationProviderFactory.Create(ollamaCfg))
            using (var p2 = TranslationProviderFactory.Create(openaiCfg))
            {
                var t1 = await p1.TestConnectionAsync(CancellationToken.None);
                var t2 = await p2.TestConnectionAsync(CancellationToken.None);
                report.AppendLine($"CONNECT ollama={t1} openai={t2}");
            }

            // 3. JSON 响应解析鲁棒性
            var parsed1 = TranslationService.ParseResponse("```json\n{\"items\":[{\"id\":1,\"text\":\"你好\"},{\"id\":2,\"text\":\"世界\"}]}\n```");
            var parsed2 = TranslationService.ParseResponse("[{\"id\":3,\"text\":\"A\",},]");
            report.AppendLine($"PARSE fenced={parsed1.Count}/{parsed1[1]} array={parsed2.Count}/{parsed2[3]}");
            if (parsed1.Count != 2 || parsed1[1] != "你好" || parsed2[3] != "A")
                throw new InvalidOperationException("模型 JSON 响应解析异常");

            // 4. 分批翻译 + 缓存命中 + 时间码零漂移
            using var cache = new TranslationCache();
            cache.Clear();
            var service = new TranslationService(cache);
            var doc = new SubtitleDocument();
            for (var i = 1; i <= 12; i++)
                doc.Cues.Add(new SubtitleCue
                {
                    Index = i,
                    Start = TimeSpan.FromSeconds(i * 2),
                    End = TimeSpan.FromSeconds(i * 2 + 1.5),
                    Text = $"English subtitle line {i}"
                });
            var opt = new TranslationOptions
            {
                Enabled = true, ProviderId = ollamaCfg.Id, SourceLanguage = "en", TargetLanguage = "zh-Hans",
                BatchSize = 5, ContextCues = 2, RetryCount = 1, CacheEnabled = true
            };
            var before = mock.RequestCount;
            var tr = await service.TranslateAsync(doc, opt, ollamaCfg, _ => { }, null, CancellationToken.None);
            var callsFirst = mock.RequestCount - before;
            var before2 = mock.RequestCount;
            var tr2 = await service.TranslateAsync(doc, opt, ollamaCfg, _ => { }, null, CancellationToken.None);
            var callsSecond = mock.RequestCount - before2;
            var timeDrift = tr.Translated.Where((c, i) => c.Start != doc.Cues[i].Start || c.End != doc.Cues[i].End || c.Index != doc.Cues[i].Index).Count();
            report.AppendLine($"BATCH count={tr.Translated.Count} calls={callsFirst} cache_hits={tr.CacheHits} warnings={tr.Warnings.Count} time_drift={timeDrift}");
            report.AppendLine($"CACHE_REPLAY calls={callsSecond} cache_hits={tr2.CacheHits} first={tr.Translated[0].Text}");
            if (tr.Translated.Count != 12 || callsFirst != 3 || tr.CacheHits != 0 || timeDrift != 0 ||
                tr.Translated[0].Text != "[ZH] English subtitle line 1" || callsSecond != 0 || tr2.CacheHits != 12)
                throw new InvalidOperationException("分批翻译 / 缓存 / 时间码回填异常");

            var bilingual = TranslationService.ApplyBilingual(doc, tr, new TranslationOptions { Bilingual = true });
            report.AppendLine($"BILINGUAL first={bilingual.Cues[0].Text.Replace("\n", " / ")}");
            if (!bilingual.Cues[0].Text.Contains("English subtitle line 1") || !bilingual.Cues[0].Text.Contains("[ZH]"))
                throw new InvalidOperationException("双语字幕合成异常");

            // 5. 完整流水线：内嵌英文字幕 → 翻译 → 双语硬压制
            var enSrt = Path.Combine(temp, "en.srt");
            await File.WriteAllTextAsync(enSrt,
                "1\n00:00:00,200 --> 00:00:01,500\nHello world\n\n2\n00:00:01,600 --> 00:00:03,800\nSubtitle translation test\n",
                new UTF8Encoding(false));
            var embedded = Path.Combine(temp, "eng.mp4");
            var gen = await runner.RunAsync(new[]
            {
                "-f", "lavfi", "-i", "testsrc=duration=4:size=640x360:rate=25",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=4",
                "-i", enSrt,
                "-map", "0:v:0", "-map", "1:a:0", "-map", "2:s:0",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-c:s", "mov_text", "-shortest", embedded
            }, 4, null, CancellationToken.None);
            if (!gen.Success) throw new InvalidOperationException("生成英文内嵌字幕测试视频失败：" + gen.ErrorText);

            var pipelineSettings = new AppSettings
            {
                OutputFormat = OutputFormat.Mp4H264,
                Hardware = HardwareMode.Software,
                Concurrency = 1,
                OutputDirectory = temp,
                FileNameTemplate = "{name}_bilingual",
                Collision = CollisionMode.Overwrite
            };
            pipelineSettings.Translation.Providers = new List<TranslationProviderConfig> { ollamaCfg };
            pipelineSettings.Translation.Default = new TranslationOptions
            {
                Enabled = true, ProviderId = ollamaCfg.Id, SourceLanguage = "en", TargetLanguage = "zh-Hans",
                Bilingual = true, BatchSize = 10, ContextCues = 1, CacheEnabled = true
            };
            using (var scheduler = new BatchScheduler(paths, pipelineSettings))
            {
                scheduler.EnqueueFiles(new[] { embedded });
                scheduler.Jobs[0].SubtitleOverride = new SubtitleOptions
                {
                    Mode = SubtitleMode.EmbeddedBurn, EmbeddedTrackIndex = 0
                };
                scheduler.Start();
                var sw = Stopwatch.StartNew();
                while (scheduler.Jobs[0].IsActive && sw.Elapsed < TimeSpan.FromSeconds(90))
                    await Task.Delay(150);
                var job = scheduler.Jobs[0];
                var outInfo = job.Stage == JobStage.Completed ? await probe.ProbeAsync(job.OutputPath, CancellationToken.None) : null;
                report.AppendLine($"PIPELINE stage={job.Stage} subs={outInfo?.SubtitleTracks.Count} translated={job.TranslationResult?.Translated.Count} " +
                                  $"text={job.TranslationResult?.Translated[0].Text} size={(File.Exists(job.OutputPath) ? new FileInfo(job.OutputPath).Length : 0)}");
                if (job.Stage != JobStage.Completed || outInfo?.SubtitleTracks.Count != 0 ||
                    job.TranslationResult?.Translated.Count != 2 ||
                    !job.TranslationResult.Translated[0].Text.StartsWith("[ZH]"))
                    throw new InvalidOperationException("翻译 → 双语硬压制流水线失败：" + job.ErrorMessage + " " + job.GetLogText().Replace("\n", " | "));
            }

            // 6. 连接失败时任务隔离
            var badProvider = new TranslationProviderConfig
            {
                Type = TranslationProviderType.Ollama, BaseUrl = "http://127.0.0.1:9", Model = "none", Concurrency = 1, TimeoutSeconds = 15
            };
            var badSettings = pipelineSettings.Clone();
            badSettings.Translation.Providers = new List<TranslationProviderConfig> { badProvider };
            badSettings.Translation.Default.ProviderId = badProvider.Id;
            using (var scheduler = new BatchScheduler(paths, badSettings))
            {
                scheduler.EnqueueFiles(new[] { embedded });
                scheduler.Jobs[0].SubtitleOverride = new SubtitleOptions { Mode = SubtitleMode.EmbeddedBurn };
                scheduler.Start();
                var sw = Stopwatch.StartNew();
                while (scheduler.Jobs[0].IsActive && sw.Elapsed < TimeSpan.FromSeconds(40))
                    await Task.Delay(150);
                var job = scheduler.Jobs[0];
                report.AppendLine($"BAD_PROVIDER stage={job.Stage} error={job.ErrorMessage}");
                if (job.Stage != JobStage.Failed) throw new InvalidOperationException("翻译引擎异常时未正确隔离失败");
            }

            // 恢复测试前的用户配置
            originalSettings.Save();
            ok = true;
            report.AppendLine("SELFTEST3 PASS");
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST3 ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(resultPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            Shutdown(Environment.ExitCode);
        }
    }

    private async Task RunSelfTest4Async()
    {
        var resultPath = Path.Combine(Path.GetTempPath(), "vss-selftest4-result.txt");
        var report = new StringBuilder();
        var ok = false;
        try
        {
            var paths = await EmbeddedRuntime.EnsureExtractedAsync();
            var temp = Path.Combine(Path.GetTempPath(), "vss-selftest4-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var video = Path.Combine(temp, "sample.mp4");
            var psi = new ProcessStartInfo(paths.FfmpegPath,
                $"-hide_banner -loglevel error -y -f lavfi -i testsrc=duration=2:size=320x240:rate=25 -f lavfi -i sine=frequency=440:duration=2 -c:v libx264 -pix_fmt yuv420p -c:a aac -shortest \"{video}\"")
            { UseShellExecute = false, CreateNoWindow = true };
            using (var proc = Process.Start(psi)!) await proc.WaitForExitAsync();
            if (!File.Exists(video)) throw new InvalidOperationException("测试视频生成失败");

            var jobs = new List<JobItem>
            {
                new()
                {
                    Id = 1, FilePath = video, Stage = JobStage.Completed,
                    ErrorMessage = "含,逗号\"和引号",
                    SubtitleOverride = new SubtitleOptions { Mode = SubtitleMode.ExternalBurn, ExternalPath = "C:\\sub\\a.srt" },
                    TranslationOverride = new TranslationOptions { Enabled = true, TargetLanguage = "zh-Hans", Bilingual = true },
                    ManualTranslations = { [0] = "人工校对译文,含逗号" }
                }
            };
            var manifestPath = Path.Combine(temp, "manifest.json");
            var reportPath = Path.Combine(temp, "report.csv");
            JobListSerializer.ExportManifest(jobs, manifestPath);
            var restored = JobListSerializer.ImportManifest(manifestPath);
            report.AppendLine($"MANIFEST count={restored.Count} mode={restored[0].SubtitleOverride?.Mode} manual={restored[0].ManualTranslations?[0]}");
            if (restored.Count != 1 || restored[0].SubtitleOverride?.Mode != SubtitleMode.ExternalBurn ||
                restored[0].ManualTranslations?[0] != "人工校对译文,含逗号" || restored[0].TranslationOverride?.Bilingual != true)
                throw new InvalidOperationException("任务清单往返序列化不一致");

            using (var scheduler = new BatchScheduler(paths, new AppSettings()))
            {
                var added = scheduler.EnqueueManifest(restored);
                report.AppendLine($"RESTORE added={added} mode={scheduler.Jobs[0].SubtitleOverride?.Mode} manual={scheduler.Jobs[0].ManualTranslations[0]}");
                if (added != 1 || scheduler.Jobs[0].SubtitleOverride?.Mode != SubtitleMode.ExternalBurn)
                    throw new InvalidOperationException("清单恢复到调度器失败");
            }

            JobListSerializer.ExportReport(jobs, reportPath);
            var csv = File.ReadAllText(reportPath);
            var escapedOk = csv.Contains("\"含,逗号\"\"和引号\"", StringComparison.Ordinal);
            report.AppendLine($"REPORT lines={csv.Split('\n').Length - 2} escaped={escapedOk} has_header={csv.StartsWith("文件名,状态")}");
            if (!csv.Contains("sample.mp4") || !csv.StartsWith("文件名,状态") || !escapedOk)
                throw new InvalidOperationException("CSV 报告导出异常");

            var preview = new PreviewWindow(jobs[0], preferOutput: false);
            preview.Show();
            await Task.Delay(900);
            report.AppendLine($"PREVIEW visible={preview.IsVisible} source={preview.FindName("Player") is System.Windows.Controls.MediaElement me && me.Source is not null}");
            if (!preview.IsVisible) throw new InvalidOperationException("预览窗口未显示");
            preview.Close();

            report.AppendLine("SELFTEST4 PASS");
            ok = true;
        }
        catch (Exception ex)
        {
            report.AppendLine("SELFTEST4 ERROR: " + ex);
        }
        finally
        {
            File.WriteAllText(resultPath, report.ToString());
            Environment.ExitCode = ok ? 0 : 1;
            Shutdown(Environment.ExitCode);
        }
    }

    private sealed class MockTranslationServer : IDisposable
    {
        private readonly System.Net.HttpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private int _requestCount;

        public int RequestCount => Volatile.Read(ref _requestCount);
        public string BaseUrl { get; }

        public MockTranslationServer()
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            BaseUrl = $"http://127.0.0.1:{port}";
            _listener = new System.Net.HttpListener();
            _listener.Prefixes.Add(BaseUrl + "/");
            _listener.Start();
            _ = LoopAsync();
        }

        private async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); }
                catch { break; }
                Interlocked.Increment(ref _requestCount);
                try { Handle(ctx); }
                catch
                {
                    try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
                }
            }
        }

        private static void Handle(System.Net.HttpListenerContext ctx)
        {
            var path = ctx.Request.Url!.AbsolutePath;
            string body = "{}";
            if (path == "/api/tags")
                body = "{\"models\":[{\"name\":\"mock-translator\"}]}";
            else if (path == "/v1/models")
                body = "{\"data\":[{\"id\":\"mock-gpt\"}]}";
            else if (path == "/api/chat" || path == "/v1/chat/completions")
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                using var req = JsonDocument.Parse(reader.ReadToEnd());
                var userPrompt = req.RootElement.GetProperty("messages")[1].GetProperty("content").GetString() ?? "";
                var items = new List<string>();
                var marker = userPrompt.IndexOf("需要翻译的字幕", StringComparison.Ordinal);
                var start = marker >= 0 ? userPrompt.IndexOf('[', marker) : -1;
                var end = start >= 0 ? userPrompt.IndexOf(']', start) : -1;
                if (start >= 0 && end > start)
                {
                    using var arr = JsonDocument.Parse(userPrompt[start..(end + 1)],
                        new JsonDocumentOptions { AllowTrailingCommas = true });
                    foreach (var it in arr.RootElement.EnumerateArray())
                    {
                        var id = it.GetProperty("id").GetInt32();
                        var text = it.GetProperty("text").GetString() ?? "";
                        items.Add($"{{\"id\":{id},\"text\":{JsonSerializer.Serialize("[ZH] " + text)}}}");
                    }
                }
                var content = "{\"items\":[" + string.Join(",", items) + "]}";
                var quoted = JsonSerializer.Serialize(content);
                body = path == "/api/chat"
                    ? "{\"message\":{\"content\":" + quoted + "}}"
                    : "{\"choices\":[{\"message\":{\"content\":" + quoted + "}}]}";
            }
            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes);
            ctx.Response.Close();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); _listener.Close(); } catch { }
            _cts.Dispose();
        }
    }
}
