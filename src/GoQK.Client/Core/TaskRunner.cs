using System.Text;

namespace GoQK.Client.Core;

/// <summary>
/// 宏/自动化任务执行引擎：
/// - 回放录制宏：把步骤按归一化坐标广播到多台设备。
/// - 解析并执行 DSL 任务脚本（每行一步），用于"打开应用→搜索→进入直播间"这类组合动作。
/// 支持循环与取消。
/// </summary>
public static class TaskRunner
{
    private static readonly SemaphoreSlim Gate = new(8, 8);

    // ---------------- 宏回放 ----------------

    public static async Task<int> PlayMacroAsync(
        IReadOnlyList<InputTarget> targets,
        MacroSequence macro,
        int loops,
        int loopIntervalMs,
        Action<string>? progress,
        CancellationToken ct = default)
    {
        for (var loop = 1; loop <= loops; loop++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke($"第 {loop}/{loops} 轮开始（{macro.Steps.Count} 步）");
            var stepIdx = 0;
            foreach (var step in macro.Steps)
            {
                stepIdx++;
                ct.ThrowIfCancellationRequested();

                if (step.Kind == "wait")
                {
                    await Task.Delay(Math.Clamp(step.Duration, 50, 60_000), ct).ConfigureAwait(false);
                    continue;
                }

                var ok = await RunStepOnAllAsync(targets, step).ConfigureAwait(false);
                progress?.Invoke($"  步骤{stepIdx}: {step.Describe()} → {ok}/{targets.Count}");
            }

            if (loop < loops && loopIntervalMs > 0)
            {
                progress?.Invoke($"  轮间等待 {loopIntervalMs}ms");
                await Task.Delay(loopIntervalMs, ct).ConfigureAwait(false);
            }
        }
        return targets.Count;
    }

    private static async Task<bool> RunOneAsync(InputTarget t, MacroStep step, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            switch (step.Kind)
            {
                case "tap":
                    return (await InputSync.TapAsync(new[] { t }, step.X1, step.Y1).ConfigureAwait(false)) == 1;
                case "swipe":
                    return (await InputSync.SwipeAsync(new[] { t }, step.X1, step.Y1, step.X2, step.Y2, step.Duration)
                        .ConfigureAwait(false)) == 1;
                case "text":
                    return (await SendTextOneAsync(t.Serial, step.Text, ct).ConfigureAwait(false));
                case "key":
                    return (await InputSync.KeyAsync(new[] { t }, step.Key).ConfigureAwait(false)) == 1;
                case "launch":
                    return await AdbOps.LaunchAppAsync(t.Serial, step.Text, ct).ConfigureAwait(false);
                case "stopapp":
                    return await AdbOps.StopAppAsync(t.Serial, step.Text, ct).ConfigureAwait(false);
                case "url":
                {
                    var r = await Adb.ShellAsync(t.Serial,
                        $"am start -a android.intent.action.VIEW -d {Adb.Quote(step.Text)}", 15_000, ct)
                        .ConfigureAwait(false);
                    return r.Ok;
                }
                case "live":
                {
                    var link = LiveLink.Parse(step.Text);
                    if (link is null) return false;
                    var r = await AdbOps.OpenLiveLinkAsync(t.Serial, link, ct).ConfigureAwait(false);
                    return r.Ok;
                }
                default:
                    return false;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Diagnostics.Log($"[{t.Serial}] 步骤失败： {ex.Message}");
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<int> RunStepOnAllAsync(IReadOnlyList<InputTarget> targets, MacroStep step)
    {
        var ok = 0;
        var tasks = targets.Select(async t =>
        {
            var r = await RunOneAsync(t, step, CancellationToken.None).ConfigureAwait(false);
            if (r) Interlocked.Increment(ref ok);
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return ok;
    }

    /// <summary>单设备文字输入：自动走 ADBKeyboard 中文通道。</summary>
    public static async Task<bool> SendTextOneAsync(string serial, string text, CancellationToken ct = default)
    {
        var asciiOnly = text.All(c => c < 128);
        if (asciiOnly)
        {
            return (await InputSync.TextAsync(new[] { new InputTarget(serial, 0, 0) }, text).ConfigureAwait(false)) == 1;
        }
        await AdbOps.EnsureAdbKeyboardAsync(serial, ct).ConfigureAwait(false);
        var ok = await AdbOps.SendTextAsync(serial, text, ct).ConfigureAwait(false);
        await AdbOps.RestoreImeAsync(serial, ct).ConfigureAwait(false);
        return ok;
    }

    // ---------------- DSL 解析 ----------------

    /// <summary>
    /// 每行一步，# 开头为注释：
    ///   启动应用 com.xxx
    ///   等待 2000
    ///   点击 0.5 0.6
    ///   滑动 0.5 0.8 0.5 0.2 300
    ///   文字 你好世界
    ///   按键 4
    ///   打开网址 https://...
    ///   直播间 https://live.douyin.com/... （自动识别平台并打开对应 App）
    ///   停止应用 com.xxx
    /// </summary>
    public static List<MacroStep> ParseScript(string script)
    {
        var steps = new List<MacroStep>();
        if (string.IsNullOrWhiteSpace(script)) return steps;

        foreach (var raw in script.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var cmd = parts[0];

            switch (cmd)
            {
                case "点击" when parts.Length >= 3:
                    steps.Add(new MacroStep
                    {
                        Kind = "tap",
                        X1 = ParseD(parts[1]),
                        Y1 = ParseD(parts[2]),
                    });
                    break;

                case "滑动" when parts.Length >= 5:
                    steps.Add(new MacroStep
                    {
                        Kind = "swipe",
                        X1 = ParseD(parts[1]), Y1 = ParseD(parts[2]),
                        X2 = ParseD(parts[3]), Y2 = ParseD(parts[4]),
                        Duration = parts.Length >= 6 && int.TryParse(parts[5], out var d) ? Math.Clamp(d, 60, 2000) : 300,
                    });
                    break;

                case "文字":
                    steps.Add(new MacroStep { Kind = "text", Text = line[2..].TrimStart() });
                    break;

                case "按键" when parts.Length >= 2 && int.TryParse(parts[1], out var key):
                    steps.Add(new MacroStep { Kind = "key", Key = key });
                    break;

                case "等待" when parts.Length >= 2 && int.TryParse(parts[1], out var wait):
                    steps.Add(new MacroStep { Kind = "wait", Duration = Math.Clamp(wait, 50, 600_000) });
                    break;

                case "启动应用" when parts.Length >= 2:
                    steps.Add(new MacroStep { Kind = "launch", Text = parts[1] });
                    break;

                case "停止应用" when parts.Length >= 2:
                    steps.Add(new MacroStep { Kind = "stopapp", Text = parts[1] });
                    break;

                case "打开网址" when parts.Length >= 2:
                    steps.Add(new MacroStep { Kind = "url", Text = parts[1] });
                    break;

                case "直播间" when parts.Length >= 2:
                case "打开直播" when parts.Length >= 2:
                    steps.Add(new MacroStep { Kind = "live", Text = parts[1] });
                    break;

                default:
                    throw new FormatException($"无法识别的步骤： {line}");
            }
        }
        return steps;
    }

    public static double ParseD(string s) => double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;

    /// <summary>执行 DSL 任务，返回完成。</summary>
    public static async Task RunScriptAsync(
        IReadOnlyList<InputTarget> targets,
        string script,
        int loops,
        int loopIntervalMs,
        Action<string>? progress,
        CancellationToken ct = default)
    {
        var steps = ParseScript(script);
        if (steps.Count == 0) throw new InvalidOperationException("任务没有可执行步骤");

        var macro = new MacroSequence { Name = "script", Steps = steps };
        await PlayMacroAsync(targets, macro, loops, loopIntervalMs, progress, ct).ConfigureAwait(false);
    }
}
