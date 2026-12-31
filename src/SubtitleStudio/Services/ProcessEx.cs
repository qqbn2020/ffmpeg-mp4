using System.Diagnostics;
using System.Text;

namespace SubtitleStudio.Services;

public sealed record ProcResult(int Code, string StdOut, string StdErr);

/// <summary>外部命令执行封装：统一 CreateNoWindow、参数数组（免手工转义引号）、超时与取消。</summary>
public static class ProcessEx
{
    /// <summary>执行并一次性拿回 stdout/stderr（探测、OpenCC 用）。</summary>
    public static async Task<ProcResult> CaptureAsync(string exe, IEnumerable<string> args, CancellationToken ct = default)
    {
        var psi = Build(exe, args);
        var sbOut = new StringBuilder();
        var sbErr = new StringBuilder();

        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) sbOut.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) sbErr.AppendLine(e.Data); };

        try
        {
            p.Start();
            p.StandardInput.Close();   // 否则 ffmpeg 在 CLI 模式下会等标准输入
        }
        catch (Exception ex)
        {
            return new ProcResult(-1, "", $"启动失败：{ex.Message}");
        }

        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        try
        {
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            SafeKill(p);
            throw;
        }

        return new ProcResult(p.ExitCode, sbOut.ToString(), sbErr.ToString());
    }

    /// <summary>逐行回调执行（ffmpeg 压制，需要实时 out_time/speed 出进度）。</summary>
    public static async Task<int> StreamAsync(string exe, IEnumerable<string> args, Action<string> onLine, CancellationToken ct = default)
    {
        var psi = Build(exe, args);
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };

        try
        {
            p.Start();
            p.StandardInput.Close();
        }
        catch (Exception ex)
        {
            Logger.Err($"启动 {Path.GetFileName(exe)} 失败：{ex.Message}");
            return -1;
        }

        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        try
        {
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            SafeKill(p);
            throw;
        }

        return p.ExitCode;
    }

    private static ProcessStartInfo Build(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static void SafeKill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
    }
}
