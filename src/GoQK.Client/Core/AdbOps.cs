using System.Diagnostics;
using System.Text;

namespace GoQK.Client.Core;

/// <summary>
/// 面向批量设备管理的高层 adb 操作：应用安装/卸载/清数据、文件分发、
/// 应用启动、ADBKeyboard 中文输入（base64 广播，规避 Windows 命令行编码问题）。
/// </summary>
public static class AdbOps
{
    public const string AdbKeyboardPackage = "com.android.adbkeyboard";
    public const string AdbKeyboardIme = AdbKeyboardPackage + "/.AdbIME";

    private static readonly SemaphoreSlim Gate = new(6, 6);

    // ---------------- 应用管理 ----------------

    public static async Task<bool> InstallApkAsync(string serial, string apkPath, CancellationToken ct = default)
    {
        if (!File.Exists(apkPath)) return false;
        // vivo 等国产机型会弹出"继续安装"确认页，需要人工在手机上点一次；
        // adb install 会一直等待直到用户确认或超时。
        Diagnostics.Log($"[{serial}] 正在安装 {Path.GetFileName(apkPath)}…（若手机弹出确认，请在手机上点「继续安装」）");
        var r = await Adb.RunAsync($"-s {Adb.Quote(serial)} install -r -g {Adb.Quote(apkPath)}", 180_000, ct)
            .ConfigureAwait(false);
        var text = r.Trimmed;
        if (!r.Ok || !text.Contains("Success", StringComparison.OrdinalIgnoreCase))
        {
            Diagnostics.Log($"[{serial}] 安装结果： {text}");
        }
        return r.Ok || text.Contains("Success", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<bool> UninstallAsync(string serial, string package, CancellationToken ct = default)
    {
        var r = await Adb.ShellAsync(serial, $"pm uninstall {package}", 30_000, ct).ConfigureAwait(false);
        return r.Ok && r.Trimmed.Contains("Success");
    }

    public static async Task<bool> ClearDataAsync(string serial, string package, CancellationToken ct = default)
    {
        var r = await Adb.ShellAsync(serial, $"pm clear {package}", 30_000, ct).ConfigureAwait(false);
        return r.Ok;
    }

    public static async Task<bool> LaunchAppAsync(string serial, string package, CancellationToken ct = default)
    {
        var r = await Adb.ShellAsync(serial,
            $"monkey -p {package} -c android.intent.category.LAUNCHER 1", 15_000, ct).ConfigureAwait(false);
        return r.Ok;
    }

    public static async Task<bool> StopAppAsync(string serial, string package, CancellationToken ct = default)
    {
        var r = await Adb.ShellAsync(serial, $"am force-stop {package}", 15_000, ct).ConfigureAwait(false);
        return r.Ok;
    }

    /// <summary>列出第三方包名。</summary>
    public static async Task<List<string>> ListPackagesAsync(string serial, CancellationToken ct = default)
    {
        var r = await Adb.ShellAsync(serial, "pm list packages -3", 15_000, ct).ConfigureAwait(false);
        var list = new List<string>();
        if (!r.Ok) return list;
        foreach (var raw in r.Output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("package:", StringComparison.Ordinal)) list.Add(line[8..].Trim());
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    /// <summary>当前前台应用包名（自动化模板用）。</summary>
    public static async Task<string> GetFocusedAppAsync(string serial, CancellationToken ct = default)
    {
        var r = await Adb.ShellAsync(serial, "dumpsys window | grep -E mCurrentFocus", 10_000, ct).ConfigureAwait(false);
        // 形如 mCurrentFocus: Window{5b4472d u0 com.xxx.yyy/com.xxx.yyy.MainActivity}
        var idx = r.Output.IndexOf("u0 ", StringComparison.Ordinal);
        if (idx < 0) return "";
        var tail = r.Output[(idx + 3)..];
        var pkg = tail.Split('/')[0].Split(' ')[0].Trim();
        return pkg;
    }

    // ---------------- 直播链接直达 ----------------

    /// <summary>
    /// 在设备上打开直播链接：优先交给识别出的 App，失败后尝试 App 深链，最后退回浏览器。
    /// URL 用单引号包住再交给 adb shell，避免 ? &amp; 等字符被 shell 截断。
    /// </summary>
    public static async Task<(bool Ok, string Detail)> OpenLiveLinkAsync(
        string serial, LiveLinkInfo link, CancellationToken ct = default)
    {
        var attempts = new List<string>();
        // B站直播间等深链优先：https 链接常被 App 当作普通网页打开而落到首页。
        if (!string.IsNullOrWhiteSpace(link.SchemeUrl) && !string.IsNullOrWhiteSpace(link.Package))
            attempts.Add($"am start -a android.intent.action.VIEW -d {ShellQuote(link.SchemeUrl)} -p {link.Package}");
        if (!string.IsNullOrWhiteSpace(link.Package))
            attempts.Add($"am start -a android.intent.action.VIEW -d {ShellQuote(link.Url)} -p {link.Package}");
        if (!string.IsNullOrWhiteSpace(link.SchemeUrl))
            attempts.Add($"am start -a android.intent.action.VIEW -d {ShellQuote(link.SchemeUrl)}");
        attempts.Add($"am start -a android.intent.action.VIEW -d {ShellQuote(link.Url)}");

        string last = "";
        foreach (var cmd in attempts)
        {
            var r = await Adb.ShellAsync(serial, cmd, 20_000, ct).ConfigureAwait(false);
            last = r.Trimmed;
            // 注意：快手深链常返回 "Warning: Activity not started, intent has been delivered to
            // currently running top-most instance." —— 这是成功提示，不能当失败处理。
            if (r.Ok &&
                !last.Contains("Error", StringComparison.OrdinalIgnoreCase) &&
                !last.Contains("unable to resolve", StringComparison.OrdinalIgnoreCase))
            {
                return (true, string.IsNullOrWhiteSpace(link.Package) ? "浏览器" : link.Platform);
            }
        }
        return (false, string.IsNullOrWhiteSpace(last) ? "启动失败" : last);
    }

    /// <summary>强制用浏览器打开（App 未安装时的备用路径）。</summary>
    public static async Task<(bool Ok, string Detail)> OpenInBrowserAsync(
        string serial, string url, CancellationToken ct = default)
    {
        var r = await Adb.ShellAsync(serial,
            $"am start -a android.intent.action.VIEW -d {ShellQuote(url)}", 20_000, ct)
            .ConfigureAwait(false);
        return (r.Ok, r.Trimmed);
    }

    /// <summary>给 adb shell 用的单引号包裹（外层再用 Adb.Quote 交给 Windows 命令行）。</summary>
    private static string ShellQuote(string value) => Adb.Quote("'" + value.Replace("'", "") + "'");

    // ---------------- 文件分发 ----------------

    public static async Task<bool> PushFileAsync(string serial, string localPath, string remoteDir, CancellationToken ct = default)
    {
        _ = await Adb.ShellAsync(serial, $"mkdir -p {remoteDir}", 10_000, ct).ConfigureAwait(false);
        var remotePath = remoteDir.TrimEnd('/') + "/" + Path.GetFileName(localPath);
        var r = await Adb.RunAsync($"-s {Adb.Quote(serial)} push {Adb.Quote(localPath)} {remotePath}", 300_000, ct)
            .ConfigureAwait(false);
        if (!r.Ok) return false;
        await RefreshMediaAsync(serial, remotePath, ct).ConfigureAwait(false);
        return true;
    }

    public static async Task RefreshMediaAsync(string serial, string remotePath, CancellationToken ct = default)
    {
        _ = await Adb.ShellAsync(serial,
            $"am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d \"file://{remotePath}\"",
            10_000, ct).ConfigureAwait(false);
    }

    // ---------------- 中文输入（ADBKeyboard） ----------------

    private static readonly Dictionary<string, string> _savedIme = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>确保 ADBKeyboard 已安装并切为当前输入法，返回原输入法以便恢复。</summary>
    public static async Task<string> EnsureAdbKeyboardAsync(string serial, CancellationToken ct = default)
    {
        if (_savedIme.TryGetValue(serial, out var saved)) return saved;

        var current = await Adb.ShellAsync(serial, "settings get secure default_input_method", 8_000, ct)
            .ConfigureAwait(false);
        var original = current.Trimmed;
        _savedIme[serial] = original;

        var installed = await Adb.ShellAsync(serial, $"pm path {AdbKeyboardPackage}", 8_000, ct).ConfigureAwait(false);
        if (!installed.Ok || string.IsNullOrWhiteSpace(installed.Trimmed))
        {
            var apk = Path.Combine(AppContext.BaseDirectory, "ADBKeyboard.apk");
            if (!File.Exists(apk)) throw new FileNotFoundException("缺少 ADBKeyboard.apk", apk);
            var ok = await InstallApkAsync(serial, apk, ct).ConfigureAwait(false);
            if (!ok) throw new InvalidOperationException($"[{serial}] 安装 ADBKeyboard 失败");
        }

        await Adb.ShellAsync(serial, $"ime enable {AdbKeyboardIme}", 8_000, ct).ConfigureAwait(false);
        await Adb.ShellAsync(serial, $"settings put secure default_input_method {AdbKeyboardIme}", 8_000, ct)
            .ConfigureAwait(false);
        return original;
    }

    /// <summary>用 ADBKeyboard 输入任意文本（含中文）。base64 广播，无编码问题。</summary>
    public static async Task<bool> SendTextAsync(string serial, string text, CancellationToken ct = default)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        var r = await Adb.ShellAsync(serial,
            $"am broadcast -a ADB_INPUT_B64 --es msg {b64}", 10_000, ct).ConfigureAwait(false);
        return r.Ok;
    }

    public static async Task RestoreImeAsync(string serial, CancellationToken ct = default)
    {
        if (!_savedIme.TryGetValue(serial, out var ime)) return;
        if (!string.IsNullOrWhiteSpace(ime) && ime != AdbKeyboardIme)
        {
            await Adb.ShellAsync(serial, $"settings put secure default_input_method {ime}", 8_000, ct)
                .ConfigureAwait(false);
        }
        _savedIme.Remove(serial);
    }

    public static void ForgetIme(string serial) => _savedIme.Remove(serial);
}
