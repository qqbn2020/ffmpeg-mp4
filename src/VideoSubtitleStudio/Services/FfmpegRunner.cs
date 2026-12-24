using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace VideoSubtitleStudio.Services;

public sealed record RunResult(bool Success, int ExitCode, string ErrorText);

public sealed class FfmpegRunner
{
    private readonly string _ffmpegPath;

    public FfmpegRunner(string ffmpegPath) => _ffmpegPath = ffmpegPath;

    public async Task<RunResult> RunAsync(
        IReadOnlyList<string> arguments,
        double durationSeconds,
        Action<double, string, string>? onProgress,
        CancellationToken ct,
        string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory)) psi.WorkingDirectory = workingDirectory;
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-nostats");
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-progress");
        psi.ArgumentList.Add("pipe:1");
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new InvalidOperationException("无法启动内置 ffmpeg");

        var errors = new Queue<string>();
        var stdoutTask = ReadProgressAsync(process, durationSeconds, onProgress, ct);
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                lock (errors)
                {
                    errors.Enqueue(line.Trim());
                    while (errors.Count > 30) errors.Dequeue();
                }
            }
        }, ct);

        try
        {
            await process.WaitForExitAsync(ct);
            await Task.WhenAll(stdoutTask, stderrTask);
        }
        catch (OperationCanceledException)
        {
            TryGracefulCancel(process);
            throw;
        }

        string errorText;
        lock (errors) errorText = string.Join(Environment.NewLine, errors);
        return new RunResult(process.ExitCode == 0, process.ExitCode, errorText);
    }

    private static async Task ReadProgressAsync(
        Process process, double durationSeconds, Action<double, string, string>? onProgress, CancellationToken ct)
    {
        var speed = string.Empty;
        while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith("speed=", StringComparison.Ordinal))
            {
                speed = line["speed=".Length..].Trim();
            }
            else if (line.StartsWith("out_time=", StringComparison.Ordinal) && durationSeconds > 0)
            {
                var value = line["out_time=".Length..].Trim();
                if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var elapsed))
                {
                    var percent = Math.Min(99.5, elapsed.TotalSeconds / durationSeconds * 100.0);
                    var eta = ComputeEta(elapsed.TotalSeconds, percent, speed);
                    onProgress?.Invoke(percent, speed, eta);
                }
            }
            else if (line.StartsWith("progress=end", StringComparison.Ordinal))
            {
                onProgress?.Invoke(100, speed, "00:00");
            }
        }
    }

    private static string ComputeEta(double elapsedSeconds, double percent, string speed)
    {
        if (percent <= 0.1) return "--:--";
        var remain = elapsedSeconds * (100 - percent) / percent;
        if (remain < 0 || remain > 86400 * 7) return "--:--";
        var total = (int)Math.Round(remain);
        return $"{total / 3600:D2}:{total / 60 % 60:D2}:{total % 60:D2}";
    }

    private static void TryGracefulCancel(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.StandardInput.WriteLine("q");
                process.StandardInput.Flush();
                if (!process.WaitForExit(1500)) process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* 进程已退出 */ }
        }
    }
}
