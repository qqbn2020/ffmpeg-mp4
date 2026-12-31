using System.Collections.Concurrent;

namespace SubtitleStudio.Services;

public sealed record LogLine(string Time, string Text, string Kind)
{
    public string BrushKey => Kind switch
    {
        "err" => "ErrBrush",
        "warn" => "WarnBrush",
        "ok" => "OkBrush",
        "cmd" => "AccentBrush",
        _ => "Text2Brush",
    };
}

/// <summary>
/// 日志中枢。后台线程只往队列塞，界面用定时器批量取，
/// 既不会跨线程改 ObservableCollection，也不会因 ffmpeg 高频输出卡 UI。
/// </summary>
public static class Logger
{
    private const int Cap = 5000;
    private static readonly ConcurrentQueue<LogLine> Queue = new();
    private static int _count;

    public static string LogFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SubtitleStudio", "run.log");

    public static void Info(string msg) => Add(msg, "info");
    public static void Ok(string msg) => Add(msg, "ok");
    public static void Warn(string msg) => Add(msg, "warn");
    public static void Err(string msg) => Add(msg, "err");
    public static void Cmd(string msg) => Add(msg, "cmd");

    public static void Add(string msg, string kind)
    {
        var line = new LogLine(DateTime.Now.ToString("HH:mm:ss"), msg, kind);
        Queue.Enqueue(line);
        if (Interlocked.Increment(ref _count) > Cap)
        {
            while (_count > Cap && Queue.TryDequeue(out _)) Interlocked.Decrement(ref _count);
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            File.AppendAllText(LogFile, $"{line.Time} [{line.Kind}] {msg}{Environment.NewLine}");
        }
        catch { /* 日志不影响主流程 */ }
    }

    /// <summary>取走当前积压的日志（界面定时调用）。</summary>
    public static List<LogLine> Drain(int max = 300)
    {
        var list = new List<LogLine>();
        while (list.Count < max && Queue.TryDequeue(out var l))
        {
            list.Add(l);
            Interlocked.Decrement(ref _count);
        }
        return list;
    }
}
