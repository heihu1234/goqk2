using System.Text.RegularExpressions;

namespace GoQK.Client.Core;

/// <summary>解析后的直播链接：平台、目标包名、最终地址、可选的 App 深链。</summary>
public sealed record LiveLinkInfo(string Url, string Platform, string Package, string? SchemeUrl = null)
{
    public string ShortDisplay => Url.Length > 92 ? Url[..92] + "…" : Url;
}

/// <summary>
/// 直播平台链接识别：抖音 / 快手 / 哔哩哔哩 / 虎牙 / 斗鱼 / 淘宝 / 京东 / 微博。
/// 支持直接粘贴分享文案（自动提取其中的 http 链接）、短链展开（v.douyin.com、b23.tv 等）。
/// </summary>
public static class LiveLink
{
    private static readonly Regex UrlPattern = new(
        @"https?://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // 域名后缀 → 平台 / 首选包名
    private static readonly (string Domain, string Platform, string Package)[] Rules =
    {
        ("douyin.com",     "抖音",     "com.ss.android.ugc.aweme"),
        ("iesdouyin.com",  "抖音",     "com.ss.android.ugc.aweme"),
        ("kuaishou.com",   "快手",     "com.smile.gifmaker"),
        ("kuaishou.cn",    "快手",     "com.smile.gifmaker"),
        ("chenzhongfa.com","快手",     "com.smile.gifmaker"),
        ("gifshow.com",    "快手",     "com.smile.gifmaker"),
        ("bilibili.com",   "哔哩哔哩", "tv.danmaku.bili"),
        ("b23.tv",         "哔哩哔哩", "tv.danmaku.bili"),
        ("huya.com",       "虎牙直播", "com.duowan.mobile"),
        ("douyu.com",      "斗鱼直播", "com.douyu.mobile"),
        ("taobao.com",     "淘宝直播", "com.taobao.taobao"),
        ("tmall.com",      "淘宝直播", "com.taobao.taobao"),
        ("jd.com",         "京东直播", "com.jingdong.app.mall"),
        ("xiaohongshu.com","小红书",   "com.xingin.xhs"),
        ("weibo.com",      "微博",     "com.sina.weibo"),
    };

    private static readonly string[] ShortHosts =
    {
        "v.douyin.com", "b23.tv", "kuaishou.cn", "t.cn", "dwz.cn", "url.cn",
    };

    /// <summary>从一段文本（可能是分享口令）中提取第一条 http(s) 链接。</summary>
    public static string? ExtractUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = UrlPattern.Match(text);
        if (match.Success) return match.Value.TrimEnd('。', '，', '、', ')', '）', ']', '】');
        var trimmed = text.Trim();
        return trimmed.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + trimmed : null;
    }

    /// <summary>解析单条链接（不联网）。未知平台返回“浏览器打开”。</summary>
    public static LiveLinkInfo? Parse(string raw)
    {
        var url = ExtractUrl(raw);
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!url.Contains("://", StringComparison.Ordinal)) url = "https://" + url;

        string host;
        try { host = new Uri(url).Host.ToLowerInvariant(); }
        catch { return null; }

        foreach (var rule in Rules)
        {
            if (host != rule.Domain && !host.EndsWith("." + rule.Domain, StringComparison.Ordinal)) continue;
            return new LiveLinkInfo(url, rule.Platform, rule.Package, BuildScheme(host, url));
        }
        return new LiveLinkInfo(url, "网页链接", "");
    }

    /// <summary>
    /// 批量解析：每行一条；短链（v.douyin.com / b23.tv 等）会尝试联网展开成真实地址。
    /// 展开失败不影响打开，仍按原短链尝试。
    /// </summary>
    public static async Task<List<LiveLinkInfo>> ParseManyAsync(string text, CancellationToken ct = default)
    {
        var result = new List<LiveLinkInfo>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        foreach (var raw in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var info = Parse(raw);
            if (info is null) continue;

            string host;
            try { host = new Uri(info.Url).Host.ToLowerInvariant(); }
            catch { host = ""; }
            if (ShortHosts.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal)))
            {
                var resolved = await ResolveShortAsync(info.Url, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(resolved) && !string.Equals(resolved, info.Url, StringComparison.OrdinalIgnoreCase))
                {
                    var better = Parse(resolved);
                    if (better is not null) info = better;
                }
            }

            // 快手网页（含 /u/<快手号>）内嵌真实直播流 ID，转成精确 App 深链。
            if (info.Platform == "快手")
            {
                var roomId = await ResolveKuaishouRoomIdAsync(info.Url, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(roomId))
                    info = info with { SchemeUrl = "kwai://live/play/" + roomId };
            }
            result.Add(info);
        }
        return result;
    }

    private static string? BuildScheme(string host, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var segs = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var last = segs.Length > 0 ? segs[^1] : "";

        // B站直播间：https://live.bilibili.com/12345 → bilibili://live/12345
        if (host == "live.bilibili.com" || host.EndsWith(".live.bilibili.com", StringComparison.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(last) && last.All(char.IsDigit))
                return "bilibili://live/" + last;
        }

        // 抖音直播间：https://live.douyin.com/123 或 https://www.douyin.com/live/123
        // → snssdk1128://live?room_id=123
        if (host == "live.douyin.com" || host.EndsWith(".live.douyin.com", StringComparison.Ordinal) ||
            host == "douyin.com" || host.EndsWith(".douyin.com", StringComparison.Ordinal))
        {
            var roomId = QueryValue(uri, "room_id");
            if (string.IsNullOrWhiteSpace(roomId) && segs.Length >= 2 && segs[^2] == "live") roomId = last;
            if (string.IsNullOrWhiteSpace(roomId) && host.StartsWith("live.", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(last) && last.All(char.IsDigit)) roomId = last;
            if (!string.IsNullOrWhiteSpace(roomId) && roomId.All(char.IsDigit))
                return "snssdk1128://live?room_id=" + roomId;
        }

        // 快手直播间：https://live.kuaishou.com/live/<id> 或 /u/<快手号> → kwai://live/play/<id>
        // /u/ 路径里的快手号不是直播流 ID，晚些会联网解析页面里的真实 liveStream.id 覆盖。
        if (host == "live.kuaishou.com" || host.EndsWith(".live.kuaishou.com", StringComparison.Ordinal) ||
            host == "kuaishou.com" || host.EndsWith(".kuaishou.com", StringComparison.Ordinal))
        {
            if (segs.Length >= 2 && (segs[^2] == "live" || segs[^2] == "u" || segs[^2] == "profile") &&
                !string.IsNullOrWhiteSpace(last))
                return "kwai://live/play/" + last;
        }
        return null;
    }

    private static string? QueryValue(Uri uri, string key)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && string.Equals(Uri.UnescapeDataString(kv[0]), key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(kv[1]);
        }
        return null;
    }

    /// <summary>
    /// 快手 H5 直播页的 window.__INITIAL_STATE__ 里有真实直播流 ID（liveStream.id），
    /// 用它构造 kwai://live/play/&lt;id&gt; 才能直达直播间（/u/ 里的快手号不等于直播流 ID）。
    /// </summary>
    private static async Task<string?> ResolveKuaishouRoomIdAsync(string url, CancellationToken ct)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124.0 Safari/537.36");
            var html = await client.GetStringAsync(url, ct).ConfigureAwait(false);
            var m = Regex.Match(html,
                "\"liveStream\"\\s*:\\s*\\{\\s*\"id\"\\s*:\\s*\"([^\"]+)\"",
                RegexOptions.Compiled);
            return m.Success ? m.Groups[1].Value : null;
        }
        catch (Exception ex)
        {
            Diagnostics.Log($"[dbg] 快手直播流解析失败（改用快手号）：{ex.Message}");
            return null;
        }
    }

    private static async Task<string?> ResolveShortAsync(string url, CancellationToken ct)
    {
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
            var current = url;
            for (var i = 0; i < 4; i++)
            {
                using var response = await client.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                var code = (int)response.StatusCode;
                if (code >= 300 && code < 400 && response.Headers.Location is { } location)
                {
                    current = location.IsAbsoluteUri
                        ? location.ToString()
                        : new Uri(new Uri(current), location).ToString();
                    continue;
                }
                break;
            }
            return current;
        }
        catch (Exception ex)
        {
            Diagnostics.Log($"[dbg] 短链展开失败（按原链接打开）：{ex.Message}");
            return null;
        }
    }
}
