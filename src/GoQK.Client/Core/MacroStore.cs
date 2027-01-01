using System.IO;
using System.Text.Json;

namespace GoQK.Client.Core;

/// <summary>一个可回放的原子动作。坐标为归一化（0~1），跨分辨率通用。</summary>
public sealed class MacroStep
{
    public string Kind { get; set; } = "tap";      // tap | swipe | text | key | wait | launch | url | live
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public int Duration { get; set; }              // swipe 时长 / wait 毫秒
    public string Text { get; set; } = "";         // text 内容 / launch 包名 / url 地址
    public int Key { get; set; }                   // keyevent 键值

    public string Describe()
    {
        return Kind switch
        {
            "tap" => $"点击 ({X1:0.00}, {Y1:0.00})",
            "swipe" => $"滑动 ({X1:0.00},{Y1:0.00})→({X2:0.00},{Y2:0.00}) {Duration}ms",
            "text" => $"输入文字「{Text}」",
            "key" => $"按键 {Key}",
            "wait" => $"等待 {Duration}ms",
            "launch" => $"启动应用 {Text}",
            "url" => $"打开网址 {Text}",
            "live" => $"打开直播间 {Text}",
            _ => Kind,
        };
    }
}

public sealed class MacroSequence
{
    public string Name { get; set; } = "未命名";
    public List<MacroStep> Steps { get; set; } = new();
}

/// <summary>录制宏与话术分组的 JSON 存储（程序目录 scripts/ 下）。</summary>
public static class MacroStore
{
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "scripts");

    private static string MacroFile(string name) => Path.Combine(Dir, $"macro_{Sanitize(name)}.json");
    private static string TaskFile(string name) => Path.Combine(Dir, $"task_{Sanitize(name)}.txt");
    private static string PhraseFile => Path.Combine(Dir, "phrases.json");
    private static string LiveHistoryFile => Path.Combine(Dir, "live_links.txt");

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    public static void SaveMacro(MacroSequence macro)
    {
        Directory.CreateDirectory(Dir);
        var json = JsonSerializer.Serialize(macro, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(MacroFile(macro.Name), json);
    }

    public static void DeleteMacro(string name)
    {
        try { File.Delete(MacroFile(name)); } catch { }
    }

    public static List<MacroSequence> LoadAllMacros()
    {
        var list = new List<MacroSequence>();
        try
        {
            Directory.CreateDirectory(Dir);
            foreach (var f in Directory.GetFiles(Dir, "macro_*.json"))
            {
                try
                {
                    var macro = JsonSerializer.Deserialize<MacroSequence>(File.ReadAllText(f));
                    if (macro is not null) list.Add(macro);
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    public static Dictionary<string, List<string>> LoadPhrases()
    {
        try
        {
            if (File.Exists(PhraseFile))
            {
                var json = File.ReadAllText(PhraseFile);
                return JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json)
                       ?? new Dictionary<string, List<string>>();
            }
        }
        catch { }
        return new Dictionary<string, List<string>>();
    }

    public static void SavePhrases(Dictionary<string, List<string>> groups)
    {
        Directory.CreateDirectory(Dir);
        var json = JsonSerializer.Serialize(groups, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(PhraseFile, json);
    }

    // ---------------- 直播链接历史 ----------------

    public static List<string> LoadLiveLinks()
    {
        try
        {
            if (!File.Exists(LiveHistoryFile)) return new List<string>();
            return File.ReadAllLines(LiveHistoryFile)
                .Select(l => l.Trim()).Where(l => l.Length > 0).Take(30).ToList();
        }
        catch { return new List<string>(); }
    }

    public static void SaveLiveLink(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        var list = LoadLiveLinks();
        list.RemoveAll(l => string.Equals(l, url, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, url.Trim());
        Directory.CreateDirectory(Dir);
        try { File.WriteAllLines(LiveHistoryFile, list.Take(30)); } catch { }
    }

    public static void DeleteLiveLink(string url)
    {
        try
        {
            var list = LoadLiveLinks();
            list.RemoveAll(l => string.Equals(l, url, StringComparison.OrdinalIgnoreCase));
            File.WriteAllLines(LiveHistoryFile, list);
        }
        catch { }
    }

    public static void ClearLiveLinks()
    {
        try { File.Delete(LiveHistoryFile); } catch { }
    }

    // ---------------- 自动化任务（DSL 文本） ----------------

    public static void SaveTask(string name, string script)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(TaskFile(name), script);
    }

    public static void DeleteTask(string name)
    {
        try { File.Delete(TaskFile(name)); } catch { }
    }

    public static string? LoadTask(string name)
    {
        try { return File.Exists(TaskFile(name)) ? File.ReadAllText(TaskFile(name)) : null; }
        catch { return null; }
    }

    public static List<string> LoadTaskNames()
    {
        var list = new List<string>();
        try
        {
            Directory.CreateDirectory(Dir);
            foreach (var f in Directory.GetFiles(Dir, "task_*.txt"))
            {
                // task_<name>.txt → <name>
                var fn = Path.GetFileNameWithoutExtension(f);
                if (fn.StartsWith("task_", StringComparison.Ordinal)) list.Add(fn[5..]);
            }
        }
        catch { }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }
}
