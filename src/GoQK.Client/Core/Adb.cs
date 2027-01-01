using System.Diagnostics;
using System.Text;

namespace GoQK.Client.Core;

public readonly record struct AdbResult(int Code, string Output)
{
    public bool Ok => Code == 0;
    public string Trimmed => Output.Trim();
}

public sealed class AdbDevice
{
    public string Serial { get; init; } = "";
    public string State { get; init; } = "";
    public string Model { get; init; } = "";
    public string Product { get; init; } = "";
    public string TransportText { get; init; } = "";
}

/// <summary>adb 命令行封装。优先使用程序目录内的 adb.exe。</summary>
public static class Adb
{
    public static string Exe { get; }

    public static bool Available => File.Exists(Exe);

    static Adb()
    {
        Exe = FindAdb();
    }

    private static string FindAdb()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "adb.exe");
        if (File.Exists(bundled)) return bundled;

        var env = Environment.GetEnvironmentVariable("ADB_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        var candidates = new[]
        {
            @"G:\platform-tools\adb.exe",
            @"C:\platform-tools\adb.exe",
            @"C:\adb\adb.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", "adb.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "platform-tools", "adb.exe"),
        };
        foreach (var c in candidates)
        {
            try { if (File.Exists(c)) return c; } catch { }
        }
        return "adb.exe";
    }

    public static async Task<AdbResult> RunAsync(string arguments, int timeoutMs = 15000, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(Exe, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        try
        {
            using var p = new Process { StartInfo = psi };
            p.Start();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            try
            {
                await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return new AdbResult(-2, "adb 超时");
            }

            var text = (await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false));
            return new AdbResult(p.ExitCode, text);
        }
        catch (Exception ex)
        {
            return new AdbResult(-1, "无法执行 adb： " + ex.Message);
        }
    }

    public static async Task<List<AdbDevice>> DevicesAsync(CancellationToken ct = default)
    {
        var result = new List<AdbDevice>();
        var r = await RunAsync("devices -l", 10000, ct).ConfigureAwait(false);
        if (!r.Ok && r.Output.Length == 0) return result;

        foreach (var raw in r.Output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("adb ", StringComparison.OrdinalIgnoreCase)) continue;

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            var serial = parts[0];
            var state = parts[1];
            if (state is not ("device" or "offline" or "unauthorized")) continue;

            string model = "", product = "";
            foreach (var token in parts.Skip(2))
            {
                if (token.StartsWith("model:", StringComparison.Ordinal)) model = token[6..].Replace('_', ' ');
                else if (token.StartsWith("product:", StringComparison.Ordinal)) product = token[8..];
            }

            result.Add(new AdbDevice
            {
                Serial = serial,
                State = state,
                Model = model,
                Product = product,
                TransportText = serial.Contains(':') ? "无线" : "有线",
            });
        }
        return result;
    }

    public static Task<AdbResult> ShellAsync(string serial, string command, int timeoutMs = 15000, CancellationToken ct = default)
        => RunAsync($"-s {Quote(serial)} shell {command}", timeoutMs, ct);

    public static Task<AdbResult> PairAsync(string hostPort, string code, CancellationToken ct = default)
        => RunAsync($"pair {Quote(hostPort)} {Quote(code)}", 20000, ct);

    public static Task<AdbResult> ConnectAsync(string hostPort, CancellationToken ct = default)
        => RunAsync($"connect {Quote(hostPort)}", 20000, ct);

    public static Task<AdbResult> DisconnectAsync(string hostPort, CancellationToken ct = default)
        => RunAsync($"disconnect {Quote(hostPort)}", 8000, ct);

    public static async Task<string?> GetScreenSizeAsync(string serial, CancellationToken ct = default)
    {
        var r = await ShellAsync(serial, "wm size", 8000, ct).ConfigureAwait(false);
        // 输出形如 Physical size: 1080x2400
        var idx = r.Output.LastIndexOf("size:", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var tail = r.Output[(idx + 5)..].Trim();
        var token = tail.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token;
    }

    public static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    /// <summary>取二进制输出（截图用），避免文本编码破坏 PNG 数据。</summary>
    public static async Task<byte[]> ExecOutBytesAsync(string serial, string command, int timeoutMs = 8000, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(Exe, $"-s {Quote(serial)} exec-out {command}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        try
        {
            using var p = new Process { StartInfo = psi };
            p.Start();
            using var ms = new MemoryStream();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await p.StandardOutput.BaseStream.CopyToAsync(ms, cts.Token).ConfigureAwait(false);
            try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); } catch { try { p.Kill(true); } catch { } }
            return ms.ToArray();
        }
        catch
        {
            return Array.Empty<byte>();
        }
    }
}
