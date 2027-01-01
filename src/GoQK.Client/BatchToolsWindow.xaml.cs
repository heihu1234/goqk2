using GoQK.Client.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace GoQK.Client;

/// <summary>
/// 批量功能窗口：应用管理 / 文件分发 / 话术分发 / 录制回放 / 自动化任务。
/// 目标设备始终是"主窗口当前在线设备"。
/// </summary>
public sealed partial class BatchToolsWindow : Window
{
    private readonly MainWindow _owner;
    private readonly Dictionary<string, List<string>> _phraseGroups;
    private CancellationTokenSource? _taskCts;
    private bool _busy;
    private List<string> _pickedFiles = new();

    public BatchToolsWindow(MainWindow owner)
    {
        InitializeComponent();

        _owner = owner;
        _phraseGroups = MacroStore.LoadPhrases();

        try
        {
            var area = Microsoft.UI.Windowing.DisplayArea
                .GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary)
                .WorkArea;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(
                Math.Min(980, area.Width - 60), Math.Min(760, area.Height - 60)));
        }
        catch { }

        Title = "批量功能 · Go群控";
        Activated += (_, _) => UpdateDeviceCount();
        Closed += (_, _) => _taskCts?.Cancel();

        LoadPhraseGroups();
        RefreshMacroList();
        RefreshTaskList();
        RefreshLiveHistory();
        UpdateDeviceCount();
    }

    // ---------------- 基础 ----------------

    private void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        ResultBox.Text = line + Environment.NewLine + (ResultBox.Text.Length > 8000 ? "" : ResultBox.Text);
    }

    private void UpdateDeviceCount()
    {
        var n = _owner.GetOnlineTargets().Count;
        DeviceCountText.Text = $"在线目标设备： {n} 台";
    }

    private List<InputTarget> Targets()
    {
        var t = _owner.GetOnlineTargets();
        if (t.Count == 0) Log("⚠ 当前没有在线设备，请先在主窗口连接设备。");
        return t;
    }

    private static string DisplayPackage(string item)
    {
        // 列表项形如 "com.xxx (2/3)"，取回包名
        var idx = item.LastIndexOf(" (", StringComparison.Ordinal);
        return idx > 0 ? item[..idx] : item;
    }

    private async Task RunBusyAsync(string title, Func<CancellationToken, Task> work)
    {
        if (_busy)
        {
            Log("已有任务在执行，请先等待完成或点停止。");
            return;
        }
        _busy = true;
        _taskCts = new CancellationTokenSource();
        Log("—— " + title + " ——");
        try
        {
            await work(_taskCts.Token);
            Log("—— " + title + " 完成 ——");
        }
        catch (OperationCanceledException)
        {
            Log("—— " + title + " 已停止 ——");
        }
        catch (Exception ex)
        {
            Log("⚠ " + title + " 失败： " + ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private void OnStopTaskClick(object sender, RoutedEventArgs e)
    {
        try { _taskCts?.Cancel(); } catch { }
    }

    // ---------------- ⓪ 直播链接 ----------------

    /// <summary>主窗口快捷输入的内容带到批量窗口。</summary>
    public void SetLiveUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        LiveUrlBox.Text = url;
        Tabs.SelectedIndex = 0;
    }

    private void RefreshLiveHistory()
    {
        LiveHistoryList.Items.Clear();
        foreach (var link in MacroStore.LoadLiveLinks()) LiveHistoryList.Items.Add(link);
    }

    private void OnLiveUrlChanged(object sender, TextChangedEventArgs e)
    {
        var lines = (LiveUrlBox.Text ?? "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0)
        {
            LiveDetectText.Text = "识别：尚未输入链接";
            return;
        }
        var names = lines.Select(l => LiveLink.Parse(l)?.Platform ?? "未知").ToList();
        LiveDetectText.Text = $"识别到 {lines.Count} 条： " + string.Join("、", names.Distinct());
    }

    private async void OnOpenLiveClick(object sender, RoutedEventArgs e)
        => await OpenLiveAsync(firstOnly: false);

    private async void OnOpenLiveFirstClick(object sender, RoutedEventArgs e)
        => await OpenLiveAsync(firstOnly: true);

    private async Task OpenLiveAsync(bool firstOnly)
    {
        var links = await ParseLiveUrlsAsync();
        if (links.Count == 0) return;

        var all = Targets();
        if (all.Count == 0) return;
        var targets = firstOnly ? all.Take(1).ToList() : all;

        await RunBusyAsync($"打开直播间（{links.Count} 条 × {targets.Count} 台）", async ct =>
        {
            foreach (var link in links)
            {
                Log($"识别：{link.Platform} → {link.ShortDisplay}");
                MacroStore.SaveLiveLink(link.Url);
                var ok = 0;
                foreach (var t in targets)
                {
                    var (success, detail) = await AdbOps.OpenLiveLinkAsync(t.Serial, link, ct);
                    if (success) ok++;
                    else Log($"  ✗ [{t.Serial}] {detail}");
                }
                Log($"「{link.Platform}」已在 {ok}/{targets.Count} 台设备打开。");
            }
            RefreshLiveHistory();
        });
    }

    private async Task<List<LiveLinkInfo>> ParseLiveUrlsAsync()
    {
        var raw = LiveUrlBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            Log("请先粘贴直播链接。");
            return new List<LiveLinkInfo>();
        }
        try
        {
            var links = await LiveLink.ParseManyAsync(raw);
            if (links.Count == 0) Log("没有识别到有效链接，请检查是否粘贴了 http(s) 地址。");
            return links;
        }
        catch (Exception ex)
        {
            Log("⚠ 链接解析失败： " + ex.Message);
            return new List<LiveLinkInfo>();
        }
    }

    private async void OnOpenLiveBrowserClick(object sender, RoutedEventArgs e)
    {
        var links = await ParseLiveUrlsAsync();
        if (links.Count == 0) return;
        var targets = Targets();
        if (targets.Count == 0) return;

        await RunBusyAsync("用浏览器打开链接", async ct =>
        {
            foreach (var link in links)
            {
                var ok = 0;
                foreach (var t in targets)
                {
                    var r = await AdbOps.OpenInBrowserAsync(t.Serial, link.Url, ct);
                    if (r.Ok) ok++;
                    else Log($"  ✗ [{t.Serial}] {r.Detail}");
                }
                Log($"浏览器打开「{link.ShortDisplay}」： {ok}/{targets.Count} 台");
            }
        });
    }

    private void OnClearLiveInputClick(object sender, RoutedEventArgs e)
    {
        LiveUrlBox.Text = "";
    }

    private void OnLiveHistorySelected(object sender, SelectionChangedEventArgs e)
    {
        if (LiveHistoryList.SelectedItem is string url)
            LiveUrlBox.Text = url;
    }

    private void OnDeleteLiveHistoryClick(object sender, RoutedEventArgs e)
    {
        if (LiveHistoryList.SelectedItem is not string url)
        {
            Log("请先在历史列表中选择一条链接。");
            return;
        }
        MacroStore.DeleteLiveLink(url);
        RefreshLiveHistory();
    }

    private void OnClearLiveHistoryClick(object sender, RoutedEventArgs e)
    {
        MacroStore.ClearLiveLinks();
        RefreshLiveHistory();
        Log("直播链接历史已清空。");
    }

    // ---------------- ① 应用管理 ----------------

    private async void OnRefreshPackagesClick(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        if (targets.Count == 0) return;

        await RunBusyAsync("刷新应用列表", async ct =>
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in targets)
            {
                var pkgs = await AdbOps.ListPackagesAsync(t.Serial, ct);
                foreach (var p in pkgs)
                {
                    counts[p] = counts.GetValueOrDefault(p) + 1;
                }
            }

            var ordered = counts.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => kv.Value == targets.Count ? kv.Key : $"{kv.Key} ({kv.Value}/{targets.Count})")
                .ToList();

            PackageList.Items.Clear();
            foreach (var item in ordered) PackageList.Items.Add(item);
            Log($"共 {ordered.Count} 个第三方应用（跨 {targets.Count} 台设备）。");
        });
    }

    private async void OnInstallApkClick(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        if (targets.Count == 0) return;

        var files = await PickFilesAsync("安装 APK", new[] { ".apk" });
        if (files.Count == 0) return;

        await RunBusyAsync($"安装 {files.Count} 个 APK", async ct =>
        {
            foreach (var file in files)
            {
                Log($"安装 {Path.GetFileName(file)} …");
                var ok = 0;
                foreach (var t in targets)
                {
                    if (await AdbOps.InstallApkAsync(t.Serial, file, ct)) ok++;
                    else Log($"  ✗ [{t.Serial}] 安装失败");
                }
                Log($"  {Path.GetFileName(file)}： {ok}/{targets.Count} 台成功");
            }
        });
    }

    private async void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        await PackageActionAsync("卸载", async (serial, pkg, ct) =>
        {
            var ok = await AdbOps.UninstallAsync(serial, pkg, ct);
            if (!ok) Log($"  ✗ [{serial}] 卸载 {pkg} 失败");
            return ok;
        });
    }

    private async void OnClearDataClick(object sender, RoutedEventArgs e)
    {
        await PackageActionAsync("清除数据", async (serial, pkg, ct) =>
        {
            var ok = await AdbOps.ClearDataAsync(serial, pkg, ct);
            if (!ok) Log($"  ✗ [{serial}] 清除 {pkg} 数据失败");
            return ok;
        });
    }

    private async void OnLaunchAppClick(object sender, RoutedEventArgs e)
    {
        await PackageActionAsync("启动应用", async (serial, pkg, ct) =>
        {
            var ok = await AdbOps.LaunchAppAsync(serial, pkg, ct);
            if (!ok) Log($"  ✗ [{serial}] 启动 {pkg} 失败");
            return ok;
        });
    }

    private async void OnStopAppClick(object sender, RoutedEventArgs e)
    {
        await PackageActionAsync("强制停止", async (serial, pkg, ct) =>
        {
            var ok = await AdbOps.StopAppAsync(serial, pkg, ct);
            if (!ok) Log($"  ✗ [{serial}] 停止 {pkg} 失败");
            return ok;
        });
    }

    private async Task PackageActionAsync(string title, Func<string, string, CancellationToken, Task<bool>> action)
    {
        if (PackageList.SelectedItem is not string item)
        {
            Log("请先在应用列表中选择一个应用（可先点「刷新应用列表」）。");
            return;
        }
        var pkg = DisplayPackage(item);
        var targets = Targets();
        if (targets.Count == 0) return;

        await RunBusyAsync($"{title} {pkg}", async ct =>
        {
            var ok = 0;
            foreach (var t in targets)
            {
                if (await action(t.Serial, pkg, ct)) ok++;
            }
            Log($"{pkg} {title}： {ok}/{targets.Count} 台成功");
        });
    }

    // ---------------- ② 文件分发 ----------------

    private async void OnPickFilesClick(object sender, RoutedEventArgs e)
    {
        var files = await PickFilesAsync("选择要分发的文件",
            new[] { ".apk", ".jpg", ".jpeg", ".png", ".gif", ".mp4", ".mp3", ".pdf", ".zip", ".txt" });
        _pickedFiles = files;
        PickedFilesText.Text = files.Count == 0
            ? "未选择文件"
            : $"已选 {files.Count} 个： " + string.Join("、", files.Select(Path.GetFileName));
    }

    private async Task<List<string>> PickFilesAsync(string title, string[] extensions)
    {
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            foreach (var ext in extensions) picker.FileTypeFilter.Add(ext);
            picker.ViewMode = PickerViewMode.List;

            var files = new List<string>();
            var picked = await picker.PickMultipleFilesAsync();
            foreach (var f in picked) files.Add(f.Path);
            return files;
        }
        catch (Exception ex)
        {
            Log("选择文件失败： " + ex.Message);
            return new List<string>();
        }
    }

    private async void OnPushFilesClick(object sender, RoutedEventArgs e)
    {
        if (_pickedFiles.Count == 0)
        {
            Log("请先选择要分发的文件。");
            return;
        }
        var targets = Targets();
        if (targets.Count == 0) return;

        var dir = string.IsNullOrWhiteSpace(RemoteDirBox.Text) ? "/sdcard/GoQK/" : RemoteDirBox.Text.Trim();
        var mode = FileModeCombo.SelectedIndex;

        await RunBusyAsync("文件分发", async ct =>
        {
            for (var i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                // mode 0: 全部文件；1: 轮流取文件；2: 第 i 个文件（越界则不分发）
                List<string> files = mode switch
                {
                    1 => new List<string> { _pickedFiles[i % _pickedFiles.Count] },
                    2 => i < _pickedFiles.Count ? new List<string> { _pickedFiles[i] } : new List<string>(),
                    _ => _pickedFiles.ToList(),
                };

                if (files.Count == 0)
                {
                    Log($"[{t.Serial}] 没有分配到文件，跳过");
                    continue;
                }

                foreach (var f in files)
                {
                    var ok = await AdbOps.PushFileAsync(t.Serial, f, dir, ct);
                    Log($"[{t.Serial}] {Path.GetFileName(f)} → {dir} {(ok ? "✓" : "✗ 失败")}");
                }
            }
        });
    }

    // ---------------- ③ 话术分发 ----------------

    private void LoadPhraseGroups()
    {
        PhraseGroupCombo.Items.Clear();
        foreach (var key in _phraseGroups.Keys) PhraseGroupCombo.Items.Add(key);
        if (PhraseGroupCombo.Items.Count > 0) PhraseGroupCombo.SelectedIndex = 0;
    }

    private void SavePhrases()
    {
        MacroStore.SavePhrases(_phraseGroups);
        PhraseHint.Text = "已保存";
        _ = DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(1500);
            PhraseHint.Text = "";
        });
    }

    private void OnPhraseGroupChanged(object sender, SelectionChangedEventArgs e)
    {
        PhraseList.Items.Clear();
        if (PhraseGroupCombo.SelectedItem is not string group) return;
        if (!_phraseGroups.TryGetValue(group, out var phrases)) return;
        foreach (var p in phrases) PhraseList.Items.Add(p);
    }

    private async void OnAddGroupClick(object sender, RoutedEventArgs e)
    {
        var name = await PromptAsync("新建话术分组", "分组名称");
        if (string.IsNullOrWhiteSpace(name) || _phraseGroups.ContainsKey(name)) return;

        _phraseGroups[name] = new List<string>();
        LoadPhraseGroups();
        PhraseGroupCombo.SelectedItem = name;
        SavePhrases();
    }

    private void OnDeleteGroupClick(object sender, RoutedEventArgs e)
    {
        if (PhraseGroupCombo.SelectedItem is not string group) return;
        _phraseGroups.Remove(group);
        LoadPhraseGroups();
        SavePhrases();
    }

    private async void OnAddPhraseClick(object sender, RoutedEventArgs e)
    {
        var text = NewPhraseBox.Text?.Trim();
        if (string.IsNullOrEmpty(text) || PhraseGroupCombo.SelectedItem is not string group) return;
        _phraseGroups[group].Add(text);
        PhraseList.Items.Add(text);
        NewPhraseBox.Text = "";
        SavePhrases();
        await Task.CompletedTask;
    }

    private void OnDeletePhraseClick(object sender, RoutedEventArgs e)
    {
        if (PhraseGroupCombo.SelectedItem is not string group) return;
        if (PhraseList.SelectedItem is not string phrase) return;
        _phraseGroups[group].Remove(phrase);
        PhraseList.Items.Remove(phrase);
        SavePhrases();
    }

    private async void OnSendPhraseClick(object sender, RoutedEventArgs e)
    {
        if (PhraseList.SelectedItem is not string phrase)
        {
            Log("请先选择一条话术。");
            return;
        }
        var targets = Targets();
        if (targets.Count == 0) return;

        await RunBusyAsync($"发送话术到 {targets.Count} 台设备", async ct =>
        {
            var ok = await SendTextToAllAsync(targets, phrase, ct);
            Log($"「{phrase}」→ {ok}/{targets.Count} 台");
        });
    }

    private async void OnSendPhrasesRoundRobinClick(object sender, RoutedEventArgs e)
    {
        if (PhraseGroupCombo.SelectedItem is not string group) return;
        var phrases = _phraseGroups.GetValueOrDefault(group) ?? new List<string>();
        if (phrases.Count == 0)
        {
            Log("当前分组没有话术。");
            return;
        }
        var targets = Targets();
        if (targets.Count == 0) return;

        await RunBusyAsync($"按设备轮流分发 {phrases.Count} 条话术", async ct =>
        {
            for (var i = 0; i < targets.Count; i++)
            {
                var phrase = phrases[i % phrases.Count];
                var ok = await TaskRunner.SendTextOneAsync(targets[i].Serial, phrase, ct);
                Log($"[{targets[i].Serial}] ←「{(phrase.Length > 20 ? phrase[..20] + "…" : phrase)}」 {(ok ? "✓" : "✗")}");
            }
        });
    }

    private async void OnSendPhrasesLoopClick(object sender, RoutedEventArgs e)
    {
        if (PhraseGroupCombo.SelectedItem is not string group) return;
        var phrases = _phraseGroups.GetValueOrDefault(group) ?? new List<string>();
        if (phrases.Count == 0) { Log("当前分组没有话术。"); return; }

        var targets = Targets();
        if (targets.Count == 0) return;

        var intervalSec = ParseInt(PhraseLoopIntervalBox.Text, 5);
        var loops = ParseInt(PhraseLoopCountBox.Text, 0);
        if (loops <= 0) { Log("循环轮数请填大于 0 的数字（0 表示只发一轮时请用其他按钮）。"); return; }

        await RunBusyAsync($"循环分发 {phrases.Count} 条话术 × {loops} 轮", async ct =>
        {
            for (var loop = 1; loop <= loops; loop++)
            {
                ct.ThrowIfCancellationRequested();
                Log($"第 {loop}/{loops} 轮");
                foreach (var phrase in phrases)
                {
                    ct.ThrowIfCancellationRequested();
                    var ok = await SendTextToAllAsync(targets, phrase, ct);
                    Log($"「{(phrase.Length > 16 ? phrase[..16] + "…" : phrase)}」→ {ok}/{targets.Count} 台");
                    await Task.Delay(intervalSec * 1000, ct);
                }
            }
        });
    }

    private static async Task<int> SendTextToAllAsync(List<InputTarget> targets, string text, CancellationToken ct)
    {
        var ok = 0;
        var tasks = targets.Select(async t =>
        {
            var r = await TaskRunner.SendTextOneAsync(t.Serial, text, ct);
            if (r) Interlocked.Increment(ref ok);
        });
        await Task.WhenAll(tasks);
        return ok;
    }

    private static int ParseInt(string? text, int fallback)
        => int.TryParse(text?.Trim(), out var v) && v > 0 ? v : fallback;

    private async Task<string?> PromptAsync(string title, string placeholder)
    {
        var box = new TextBox { PlaceholderText = placeholder };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new StackPanel
            {
                Spacing = 10,
                Children = { box },
            },
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };
        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? box.Text?.Trim() : null;
    }

    // ---------------- ④ 录制回放 ----------------

    private void RefreshMacroList()
    {
        MacroList.Items.Clear();
        foreach (var m in MacroStore.LoadAllMacros())
        {
            MacroList.Items.Add($"{m.Name}  ({m.Steps.Count} 步)");
        }
    }

    private async void OnSaveMacroClick(object sender, RoutedEventArgs e)
    {
        var name = MacroNameBox.Text?.Trim();
        if (string.IsNullOrEmpty(name)) { Log("请先填写宏名称。"); return; }

        var steps = _owner.TakeRecording();
        if (steps.Count == 0) { Log("当前没有录制的动作。请先在主窗口点「开始录制」并在卡片上操作。"); return; }

        MacroStore.SaveMacro(new MacroSequence { Name = name, Steps = steps });
        RecordingHint.Text = $"已保存 {steps.Count} 步";
        RefreshMacroList();
        Log($"宏「{name}」已保存，{steps.Count} 步。");
        await Task.CompletedTask;
    }

    private void OnRefreshMacrosClick(object sender, RoutedEventArgs e) => RefreshMacroList();

    private void OnDeleteMacroClick(object sender, RoutedEventArgs e)
    {
        if (MacroList.SelectedItem is not string item) return;
        var name = item.Split("  (")[0];
        MacroStore.DeleteMacro(name);
        RefreshMacroList();
        Log($"宏「{name}」已删除。");
    }

    private MacroSequence? SelectedMacro()
    {
        if (MacroList.SelectedItem is not string item)
        {
            Log("请先在列表中选择一个宏。");
            return null;
        }
        var name = item.Split("  (")[0];
        return MacroStore.LoadAllMacros().FirstOrDefault(m => m.Name == name);
    }

    private async void OnPlayMacroClick(object sender, RoutedEventArgs e)
    {
        var macro = SelectedMacro();
        if (macro is null) return;
        var targets = Targets();
        if (targets.Count == 0) return;

        await RunBusyAsync($"回放宏「{macro.Name}」", async ct =>
        {
            await TaskRunner.PlayMacroAsync(targets, macro, 1, 0, Log, ct);
        });
    }

    private async void OnPlayMacroLoopClick(object sender, RoutedEventArgs e)
    {
        var macro = SelectedMacro();
        if (macro is null) return;
        var targets = Targets();
        if (targets.Count == 0) return;

        var loops = ParseInt(MacroLoopCountBox.Text, 1);
        var interval = ParseInt(MacroLoopIntervalBox.Text, 2) * 1000;

        await RunBusyAsync($"循环回放「{macro.Name}」× {loops} 轮", async ct =>
        {
            await TaskRunner.PlayMacroAsync(targets, macro, loops, interval, Log, ct);
        });
    }

    // ---------------- ⑤ 自动化任务 ----------------

    private void RefreshTaskList()
    {
        TaskList.Items.Clear();
        foreach (var name in MacroStore.LoadTaskNames()) TaskList.Items.Add(name);
    }

    private void OnTaskSelected(object sender, SelectionChangedEventArgs e)
    {
        if (TaskList.SelectedItem is not string name) return;
        var script = MacroStore.LoadTask(name);
        if (script is not null)
        {
            TaskNameBox.Text = name;
            ScriptBox.Text = script;
        }
    }

    private void OnRefreshTasksClick(object sender, RoutedEventArgs e) => RefreshTaskList();

    private async void OnSaveTaskClick(object sender, RoutedEventArgs e)
    {
        var name = TaskNameBox.Text?.Trim();
        if (string.IsNullOrEmpty(name)) { Log("请先填写任务名称。"); return; }
        var script = ScriptBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(script)) { Log("任务内容为空。"); return; }

        try
        {
            _ = TaskRunner.ParseScript(script); // 先校验语法
        }
        catch (FormatException ex)
        {
            Log("⚠ 任务语法有误： " + ex.Message);
            return;
        }

        MacroStore.SaveTask(name, script);
        RefreshTaskList();
        Log($"任务「{name}」已保存。");
        await Task.CompletedTask;
    }

    private void OnDeleteTaskClick(object sender, RoutedEventArgs e)
    {
        if (TaskList.SelectedItem is not string name) { Log("请先在任务列表中选择。"); return; }
        MacroStore.DeleteTask(name);
        RefreshTaskList();
        Log($"任务「{name}」已删除。");
    }

    private async void OnRunTaskClick(object sender, RoutedEventArgs e)
    {
        var script = ScriptBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(script)) { Log("请先填写或选择任务。"); return; }

        List<MacroStep> steps;
        try
        {
            steps = TaskRunner.ParseScript(script);
        }
        catch (FormatException ex)
        {
            Log("⚠ 任务语法有误： " + ex.Message);
            return;
        }

        var targets = Targets();
        if (targets.Count == 0) return;

        var loops = ParseInt(TaskLoopCountBox.Text, 1);
        var interval = ParseInt(TaskLoopIntervalBox.Text, 2) * 1000;

        await RunBusyAsync($"自动化任务（{steps.Count} 步 × {loops} 轮）", async ct =>
        {
            var macro = new MacroSequence { Name = "task", Steps = steps };
            await TaskRunner.PlayMacroAsync(targets, macro, loops, interval, Log, ct);
        });
    }

    private void OnDouyinTemplateClick(object sender, RoutedEventArgs e) => FillTemplate(true);

    private void OnKuaishouTemplateClick(object sender, RoutedEventArgs e) => FillTemplate(false);

    private void FillTemplate(bool douyin)
    {
        var app = douyin ? "com.ss.android.ugc.aweme" : "com.smile.gifmaker";
        TaskNameBox.Text = douyin ? "抖音进直播间" : "快手进直播间";
        ScriptBox.Text = douyin
            ? $"""
              # 抖音：打开应用 → 搜索 → 进入直播间（坐标按你的手机微调）
              启动应用 {app}
              等待 5000
              点击 0.93 0.05
              等待 2000
              文字 直播
              按键 66
              等待 3000
              点击 0.5 0.35
              等待 4000
              """
            : $"""
              # 快手：打开应用 → 搜索 → 进入直播间（坐标按你的手机微调）
              启动应用 {app}
              等待 5000
              点击 0.9 0.06
              等待 2000
              文字 直播
              按键 66
              等待 3000
              点击 0.5 0.3
              等待 4000
              """;
        Log("模板已填入，请根据手机实际界面微调坐标（0~1 比例值）。");
    }
}
