using System.Text;

namespace GoQK.Client.Core;

public readonly record struct InputTarget(string Serial, int Width, int Height)
{
    public int ToX(double normalized) => Width > 0 ? (int)Math.Round(Math.Clamp(normalized, 0, 1) * (Width - 1)) : 0;
    public int ToY(double normalized) => Height > 0 ? (int)Math.Round(Math.Clamp(normalized, 0, 1) * (Height - 1)) : 0;
}

/// <summary>群控同步输入：把一次操作广播到多台设备。</summary>
public static class InputSync
{
    private static readonly SemaphoreSlim Gate = new(6, 6);

    public static int LastTargetCount { get; private set; }

    public static async Task<int> TapAsync(IReadOnlyList<InputTarget> targets, double nx, double ny)
    {
        return await BroadcastAsync(targets, t => $"input tap {t.ToX(nx)} {t.ToY(ny)}").ConfigureAwait(false);
    }

    public static async Task<int> SwipeAsync(IReadOnlyList<InputTarget> targets, double nx1, double ny1, double nx2, double ny2, int durationMs)
    {
        var clamped = Math.Clamp(durationMs, 60, 2000);
        return await BroadcastAsync(targets, t =>
            $"input swipe {t.ToX(nx1)} {t.ToY(ny1)} {t.ToX(nx2)} {t.ToY(ny2)} {clamped}").ConfigureAwait(false);
    }

    public static async Task<int> KeyAsync(IReadOnlyList<InputTarget> targets, int keyCode)
    {
        return await BroadcastAsync(targets, _ => $"input keyevent {keyCode}").ConfigureAwait(false);
    }

    public static async Task<int> TextAsync(IReadOnlyList<InputTarget> targets, string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var escaped = EscapeText(text);
        return await BroadcastAsync(targets, _ => $"input text \"{escaped}\"").ConfigureAwait(false);
    }

    public static async Task<int> ShellAsync(IReadOnlyList<InputTarget> targets, string command)
    {
        return await BroadcastAsync(targets, _ => command).ConfigureAwait(false);
    }

    private static async Task<int> BroadcastAsync(IReadOnlyList<InputTarget> targets, Func<InputTarget, string> build)
    {
        if (targets.Count == 0) return 0;

        var success = 0;
        var tasks = targets.Select(async target =>
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var cmd = build(target);
                var result = await Adb.ShellAsync(target.Serial, cmd, 8000).ConfigureAwait(false);
                if (result.Ok) Interlocked.Increment(ref success);
                else Diagnostics.Log($"[{target.Serial}] {cmd} → code={result.Code} out=[{result.Trimmed}]");
            }
            catch (Exception ex)
            {
                Diagnostics.Log($"[{target.Serial}] 输入失败： {ex.Message}");
            }
            finally
            {
                Gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        LastTargetCount = success;
        return success;
    }

    private static string EscapeText(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case ' ': sb.Append("%s"); break;
                case '&': case '<': case '>': case '|': case ';': case '(':
                case ')': case '$': case '`': case '"': case '\'': case '\\':
                    sb.Append('\\').Append(ch);
                    break;
                default: sb.Append(ch); break;
            }
        }
        return sb.ToString();
    }
}
