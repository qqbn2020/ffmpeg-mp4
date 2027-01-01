using System.IO;
using System.Windows;
using System.Windows.Threading;
using SubtitleStudio.Models;
using SubtitleStudio.ViewModels;

namespace SubtitleStudio;

public partial class App : Application
{
    /// <summary>截图模式下禁用 Mica，否则 RenderTargetBitmap 抓不到背景。</summary>
    public static bool NoMica;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 命令行模式：不出窗口，跑完退出，便于挂计划任务。
        // 必须放到线程池线程里跑，否则 await 续体会回到被阻塞的 Dispatcher 线程造成死锁。
        if (Cli.IsHeadless(e.Args))
        {
            var code = System.Threading.Tasks.Task.Run(() => Cli.Run(e.Args)).GetAwaiter().GetResult();
            System.Environment.Exit(code);
            return;
        }

        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            Services.Logger.Err("未处理异常：" + args.Exception);
            if (!NoMica)
            {
                MessageBox.Show("出错了：" + args.Exception.Message, "字幕压制工作台",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            args.Handled = true;
        };

        var settings = AppSettings.Load();
        var vm = new MainViewModel(settings);
        var win = new MainWindow(vm);
        MainWindow = win;

        int shotIdx = Array.FindIndex(e.Args, a => a is "--shot" or "--ui-shot");
        if (shotIdx < 0)
        {
            win.Show();
            win.ApplyTheme(settings.DarkTheme);
            return;
        }

        // 界面自检截图
        NoMica = true;
        string outDir = shotIdx + 1 < e.Args.Length && !e.Args[shotIdx + 1].StartsWith("--")
            ? e.Args[shotIdx + 1] : Path.GetTempPath();
        bool dark = Array.FindIndex(e.Args, a => a == "--dark") >= 0;

        string? demo = null;
        int demoIdx = Array.FindIndex(e.Args, a => a == "--demo");
        if (demoIdx >= 0 && demoIdx + 1 < e.Args.Length) demo = e.Args[demoIdx + 1];

        win.Show();
        win.ApplyTheme(dark);
        win.Width = 1280;
        win.Height = 800;

        if (demo != null && Directory.Exists(demo)) vm.AddPaths(new[] { demo });

        win.Dispatcher.BeginInvoke(new Action(async () => await RunShotsAsync(win, vm, outDir, dark)), DispatcherPriority.ApplicationIdle);
    }

    private static async System.Threading.Tasks.Task RunShotsAsync(MainWindow win, MainViewModel vm, string outDir, bool wantDark)
    {
        await System.Threading.Tasks.Task.Delay(900);
        Shot.Save(win, Path.Combine(outDir, "ui-empty.png"));

        if (vm.Jobs.Count > 0)
        {
            vm.SelectedJob = vm.Jobs.FirstOrDefault(j => j.SubtitleTracks.Count > 0) ?? vm.Jobs[0];
            vm.DrawerTab = 0;
        }
        await System.Threading.Tasks.Task.Delay(3200);   // 等探测、封面与内置引擎释放
        Shot.Save(win, Path.Combine(outDir, "ui-light.png"));

        // 只在默认浅色时附一张深色样张；改主题只动窗口，不写 Settings，避免截图把用户偏好改掉
        if (!wantDark)
        {
            win.ApplyTheme(true);
            await System.Threading.Tasks.Task.Delay(500);
            Shot.Save(win, Path.Combine(outDir, "ui-dark.png"));
            win.ApplyTheme(false);
            await System.Threading.Tasks.Task.Delay(500);
        }

        vm.DrawerTab = 1;
        await System.Threading.Tasks.Task.Delay(300);
        Shot.Save(win, Path.Combine(outDir, "ui-translate-tab.png"));

        vm.DrawerTab = 2;
        await System.Threading.Tasks.Task.Delay(300);
        Shot.Save(win, Path.Combine(outDir, "ui-output-tab.png"));

        var settingsWin = new SettingsWindow(vm.Settings) { Owner = win };
        settingsWin.Show();
        await System.Threading.Tasks.Task.Delay(400);
        Shot.Save(settingsWin, Path.Combine(outDir, "ui-settings.png"));
        settingsWin.Close();

        System.Environment.Exit(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
    }
}
