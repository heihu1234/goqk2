using System.Collections.ObjectModel;
using GoQK.Client.Controls;
using GoQK.Client.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace GoQK.Client;

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<string, DeviceItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DeviceTile> _tiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ScrcpySession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ScreenshotMirror> _shots = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _frameCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<string> _logs = new();

    private DeviceTile? _active;
    private bool _busy;
    private bool _ready;
    private readonly List<DeviceDetailWindow> _detailWindows = new();
    private BatchToolsWindow? _batchWindow;

    // 录制回放：录制开启时，卡片上的点击/滑动会同步记录（归一化坐标）。
    private bool _recording;
    private readonly List<MacroStep> _recordingSteps = new();

    public MainWindow()
    {
        InitializeComponent();

        try
        {
            var area = Microsoft.UI.Windowing.DisplayArea
                .GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary)
                .WorkArea;
            var width = Math.Min(1340, Math.Max(1024, area.Width - 40));
            var height = Math.Min(880, Math.Max(660, area.Height - 60));
            AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        }
        catch { }

        LogList.ItemsSource = _logs;
        Diagnostics.Line += OnDiagnosticLine;
        Closed += OnWindowClosed;

        _ready = true;
        SyncSwitch.IsOn = true;

        Log(Adb.Available ? $"adb 就绪： {Adb.Exe}" : "⚠ 未找到 adb.exe，请放到程序目录或设置 ADB_PATH");
        UpdateStatusBar();

        _ = DispatcherQueue.TryEnqueue(async () => await RefreshAsync(discovery: true));
    }

    private bool IsSyncing => SyncSwitch.IsOn;

    // ---------------- 批量功能 / 录制 ----------------

    public List<InputTarget> GetOnlineTargets()
    {
        return _items.Values.Where(i => i.Online)
            .Select(i => new InputTarget(i.Serial, i.Width > 0 ? i.Width : 1080, i.Height > 0 ? i.Height : 2400))
            .ToList();
    }

    /// <summary>取走当前录制的步骤并清空缓冲。</summary>
    public List<MacroStep> TakeRecording()
    {
        var steps = _recordingSteps.ToList();
        _recordingSteps.Clear();
        return steps;
    }

    private void OnBatchToolsClick(object sender, RoutedEventArgs e)
    {
        if (_batchWindow is not null)
        {
            try { _batchWindow.Activate(); } catch { }
            return;
        }
        _batchWindow = new BatchToolsWindow(this);
        _batchWindow.Closed += (_, _) => _batchWindow = null;
        _batchWindow.SetLiveUrl(LiveLinkBox.Text ?? "");
        _batchWindow.Activate();
    }

    // ---------------- 直播链接直达 ----------------

    private async void OnLiveLinkKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        await OpenLiveLinkFromMainAsync();
    }

    private async void OnOpenLiveLinkClick(object sender, RoutedEventArgs e) => await OpenLiveLinkFromMainAsync();

    private async Task OpenLiveLinkFromMainAsync()
    {
        var raw = LiveLinkBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            Log("请先粘贴直播链接。");
            return;
        }

        var targets = GetOnlineTargets();
        if (targets.Count == 0)
        {
            Log("⚠ 当前没有在线设备，请先连接设备。");
            return;
        }

        List<LiveLinkInfo> links;
        try
        {
            links = await LiveLink.ParseManyAsync(raw);
        }
        catch (Exception ex)
        {
            Log("⚠ 链接解析失败： " + ex.Message);
            return;
        }
        if (links.Count == 0)
        {
            Log("⚠ 没有识别到有效链接，请检查是否粘贴了 http(s) 地址。");
            return;
        }

        foreach (var link in links)
        {
            LiveLinkHint.Text = $"识别为：{link.Platform}";
            Log($"直播间识别：{link.Platform} → {link.ShortDisplay}");
            MacroStore.SaveLiveLink(link.Url);

            var ok = 0;
            foreach (var t in targets)
            {
                var (success, detail) = await AdbOps.OpenLiveLinkAsync(t.Serial, link);
                if (success) ok++;
                else Log($"  ✗ [{t.Serial}] {detail}");
            }
            Log($"直播间「{link.Platform}」已在 {ok}/{targets.Count} 台设备打开。");
        }
    }

    private void OnRecordToggleClick(object sender, RoutedEventArgs e)
    {
        _recording = RecordToggle.IsChecked == true;
        if (_recording)
        {
            _recordingSteps.Clear();
            Log("● 开始录制：在设备卡片上的点击/滑动会同步记录。");
        }
        else
        {
            Log($"■ 录制结束，共 {_recordingSteps.Count} 步。打开「批量功能 → 录制回放」保存。");
        }
    }

    private void RecordStep(MacroStep step) => _recordingSteps.Add(step);

    // ---------------- 日志 ----------------
    private void OnDiagnosticLine(string line) => Log(line, fromEngine: true);

    private void Log(string message, bool fromEngine = false)
    {
        try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "applog.txt"), $"{DateTime.Now:HH:mm:ss.fff}  {message}{Environment.NewLine}"); } catch { }
        DispatcherQueue.TryEnqueue(() =>
        {
            _logs.Insert(0, message);
            while (_logs.Count > 120) _logs.RemoveAt(_logs.Count - 1);
        });
    }

    private void UpdateStatusBar()
    {
        var online = _items.Values.Count(i => i.Online);
        var total = _items.Count;
        var stream = _sessions.Count + _shots.Count;
        SubtitleText.Text = $"设备 {total} · 在线 {online} · 投屏 {stream} · 同步群控 {(IsSyncing ? "开" : "关")}";
        StatusBarText.Text = $"adb： {(Adb.Available ? Adb.Exe : "未找到")}    局域网发现： UDP {Discovery.Port}    投屏协议： scrcpy-server {ScrcpySession.ServerVersion}";
    }

    // ---------------- 扫描 / 刷新 ----------------
    private async void OnScanClick(object sender, RoutedEventArgs e) => await RefreshAsync(discovery: true);

    private async void OnRefreshAdbClick(object sender, RoutedEventArgs e) => await RefreshAsync(discovery: false);

    private async Task RefreshAsync(bool discovery)
    {
        if (_busy) return;
        _busy = true;
        ScanButton.IsEnabled = false;
        RefreshAdbButton.IsEnabled = false;

        try
        {
            Log(discovery ? "开始扫描： ADB + 局域网发现…" : "刷新 ADB 设备列表…");

            var adbTask = Adb.DevicesAsync();
            var discoveryTask = discovery
                ? Discovery.ScanAsync()
                : Task.FromResult(new List<SlaveInfo>());

            await Task.WhenAll(adbTask, discoveryTask);

            var adbDevices = adbTask.Result;
            var slaves = discoveryTask.Result;
            if (discovery) Log($"局域网发现 {slaves.Count} 台被控端");

            MergeDevices(adbDevices, slaves);
            UpdateStatusBar();

            if (AutoStreamSwitch.IsOn)
            {
                foreach (var item in _items.Values.Where(i => i.Online))
                {
                    await StartStreamingAsync(item);
                }
            }
        }
        catch (Exception ex)
        {
            Log("刷新失败： " + ex.Message);
        }
        finally
        {
            _busy = false;
            ScanButton.IsEnabled = true;
            RefreshAdbButton.IsEnabled = true;
        }
    }

    private void MergeDevices(List<AdbDevice> adbDevices, List<SlaveInfo> slaves)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 只有 adb 状态为 device 的才显示卡片；其余（未授权/离线/局域网可见未连接）一律不显示。
        foreach (var adb in adbDevices)
        {
            seen.Add(adb.Serial);
            if (!_items.TryGetValue(adb.Serial, out var item))
            {
                item = new DeviceItem
                {
                    Serial = adb.Serial,
                    Name = string.IsNullOrWhiteSpace(adb.Model) ? adb.Serial : adb.Model,
                    Model = adb.Model,
                    Ip = adb.Serial.Contains(':') ? adb.Serial.Split(':')[0] : "",
                    Wireless = adb.Serial.Contains(':'),
                };
                _items[adb.Serial] = item;
            }

            item.Online = adb.State == "device";
            item.Status = adb.State switch
            {
                "device" => "已连接",
                "unauthorized" => "未授权：请在手机上点允许调试",
                "offline" => "离线",
                _ => adb.State,
            };

            if (item.Online)
            {
                if (!_tiles.ContainsKey(item.Serial)) AddTile(item);
            }
            else
            {
                RemoveTile(item.Serial);
            }
        }

        // 局域网发现但未建立 ADB 的设备：仅记录信息，不显示卡片。
        foreach (var slave in slaves)
        {
            var matched = _items.Values.FirstOrDefault(i =>
                string.Equals(i.Ip, slave.Ip, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                matched.Android = slave.Android;
                continue;
            }

            var serial = slave.Ip;
            if (string.IsNullOrWhiteSpace(serial) || seen.Contains(serial)) continue;
            seen.Add(serial);

            if (!_items.TryGetValue(serial, out var item))
            {
                item = new DeviceItem
                {
                    Serial = serial,
                    Name = string.IsNullOrWhiteSpace(slave.Model) ? slave.Name : slave.Model,
                    Model = slave.Model,
                    Android = slave.Android,
                    Ip = slave.Ip,
                    Wireless = slave.Connect == 1,
                };
                _items[serial] = item;
            }
            item.Online = false;
            item.Status = "局域网可见 · 未建立 ADB";
            RemoveTile(serial);
        }

        foreach (var item in _items.Values.Where(i => !seen.Contains(i.Serial)))
        {
            item.Online = false;
            item.Status = "已断开";
            RemoveTile(item.Serial);
        }

        EmptyState.Visibility = DeviceList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatusBar();
    }

    private void AddTile(DeviceItem item)
    {
        var tile = new DeviceTile();
        tile.Bind(item);
        tile.TapRequested += OnTileTap;
        tile.SwipeRequested += OnTileSwipe;
        tile.DetailRequested += OnTileDetail;
        _tiles[item.Serial] = tile;
        DeviceList.Items.Add(tile);
        if (_active is null) SetActive(tile);
        UpdateStatusBar();
    }

    private void RemoveTile(string serial)
    {
        if (!_tiles.Remove(serial, out var tile)) return;
        try { tile.DetailRequested -= OnTileDetail; } catch { }
        DeviceList.Items.Remove(tile);

        if (_sessions.Remove(serial, out var session)) session.Dispose();
        if (_shots.Remove(serial, out var shot)) shot.Dispose();
        _frameCounts.TryRemove(serial, out _);

        if (_active == tile)
        {
            _active = null;
            var first = _tiles.Values.FirstOrDefault();
            if (first is not null) SetActive(first);
        }
        UpdateStatusBar();
    }

    private void OnDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DeviceList.SelectedItem is DeviceTile tile) SetActive(tile);
    }

    private void OnTileDetail(DeviceTile tile)
    {
        var item = tile.Device;
        if (item is null) return;

        // 会话转移：若主窗口正在推流，把 session+player 移交给详细窗口，
        // 关闭时归还并重新挂到卡片上（scrcpy-server 3.3.1 同设备只允许一个会话）。
        var canTransfer = _sessions.TryGetValue(item.Serial, out var session) && tile.Player is not null;
        H264Player? player = null;
        if (canTransfer && session is not null)
        {
            player = tile.Player;
            tile.DetachPlayer();
            item.Status = "画面在单独控制窗口";
        }

        var window = new DeviceDetailWindow(item, canTransfer ? session : null, player);
        _detailWindows.Add(window);
        window.Closed += (_, _) =>
        {
            _detailWindows.Remove(window);
            if (player is null || session is null) return;
            if (_sessions.TryGetValue(item.Serial, out var cur) && ReferenceEquals(cur, session) &&
                _tiles.TryGetValue(item.Serial, out var t))
            {
                t.AttachPlayer(player);
                item.Status = "推流中";
            }
            else
            {
                // 会话已失效或设备已移除：释放播放器，卡片走正常重建流程。
                try { player.Dispose(); } catch { }
            }
        };
        window.Activate();
    }

    private void SetActive(DeviceTile tile)
    {
        if (_active is not null) _active.IsActive = false;
        _active = tile;
        _active.IsActive = true;
    }

    // ---------------- 投屏 ----------------
    private async Task StartStreamingAsync(DeviceItem item)
    {
        if (_sessions.ContainsKey(item.Serial) || _shots.ContainsKey(item.Serial)) return;
        if (!_tiles.TryGetValue(item.Serial, out var tile)) return;

        var mode = StreamModeCombo.SelectedIndex; // 0 自动 1 推流 2 截图

        if (mode is 0 or 1)
        {
            try
            {
                item.Status = "启动推流…";
                var session = new ScrcpySession(item.Serial);
                var player = new H264Player(DispatcherQueue);

                session.SizeChanged += (w, h) =>
                {
                    player.SetVideoSize(w, h);
                };
                session.PacketReceived += packet =>
                {
                    player.Push(packet);
                    _frameCounts.TryGetValue(item.Serial, out var count);
                    _frameCounts[item.Serial] = count + 1;
                };
                session.Faulted += message =>
                {
                    DispatcherQueue.TryEnqueue(async () =>
                    {
                        Log($"[{item.Title}] 推流中断： {message}");
                        await FallbackToScreenshotAsync(item);
                    });
                };

                tile.AttachPlayer(player);
                _sessions[item.Serial] = session;
                _frameCounts[item.Serial] = 0;

                await session.StartAsync();

                // item.Width/Height 必须是手机物理屏幕尺寸（adb input 坐标系），
                // 不能用推流尺寸（max_size 缩放后坐标系会错位），所以这里始终取一次。
                var size = await Adb.GetScreenSizeAsync(item.Serial);
                ParseSize(item, size);

                item.Status = "推流中";
                Log($"[{item.Title}] 推流已启动");
                UpdateStatusBar();

                if (mode == 0) _ = WatchFirstFramesAsync(item);
                return;
            }
            catch (Exception ex)
            {
                Log($"[{item.Title}] 推流失败： {ex.Message}");
                if (_sessions.Remove(item.Serial, out var failed)) failed.Dispose();
                tile.ClearPlayer();
                if (mode == 1) { item.Status = "推流失败"; return; }
            }
        }

        StartScreenshot(item, tile);
    }

    private async Task WatchFirstFramesAsync(DeviceItem item)
    {
        await Task.Delay(6000);
        _frameCounts.TryGetValue(item.Serial, out var frames);
        if (frames > 0) return;

        Log($"[{item.Title}] 6 秒内没有画面，自动降级为截图模式");
        await FallbackToScreenshotAsync(item);
    }

    private async Task FallbackToScreenshotAsync(DeviceItem item)
    {
        if (_shots.ContainsKey(item.Serial)) return;
        if (_sessions.Remove(item.Serial, out var session)) session.Dispose();
        if (_tiles.TryGetValue(item.Serial, out var tile))
        {
            tile.ClearPlayer();
            StartScreenshot(item, tile);
            var size = await Adb.GetScreenSizeAsync(item.Serial);
            ParseSize(item, size);
        }
    }

    private void StartScreenshot(DeviceItem item, DeviceTile tile)
    {
        if (_shots.ContainsKey(item.Serial)) return;

        var shot = new ScreenshotMirror(item.Serial);
        shot.FrameReady += png => tile.ShowScreenshot(png);
        _shots[item.Serial] = shot;
        shot.Start();
        item.Status = "截图模式运行";
        _ = Task.Run(async () =>
        {
            var size = await Adb.GetScreenSizeAsync(item.Serial);
            DispatcherQueue.TryEnqueue(() => ParseSize(item, size));
        });
        Log($"[{item.Title}] 已切换到截图兼容模式");
        UpdateStatusBar();
    }

    private static void ParseSize(DeviceItem item, string? size)
    {
        if (string.IsNullOrWhiteSpace(size)) return;
        var parts = size.Split('x');
        if (parts.Length != 2) return;
        if (int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w > 0 && h > 0)
        {
            item.Width = w;
            item.Height = h;
        }
    }

    // ---------------- 输入同步 ----------------
    private List<InputTarget> BuildTargets(DeviceTile? primary)
    {
        IEnumerable<DeviceItem> source;
        if (IsSyncing)
        {
            source = _items.Values.Where(i => i.Online);
        }
        else
        {
            var device = primary?.Device;
            source = device is not null ? new[] { device } : Enumerable.Empty<DeviceItem>();
        }

        return source.Select(i => new InputTarget(i.Serial, i.Width > 0 ? i.Width : 1080, i.Height > 0 ? i.Height : 2400))
                     .ToList();
    }

    private async void OnTileTap(DeviceTile tile, double nx, double ny)
    {
        SetActive(tile);
        DeviceList.SelectedItem = tile;
        var targets = BuildTargets(tile);
        if (targets.Count == 0) return;

        if (_recording) RecordStep(new MacroStep { Kind = "tap", X1 = nx, Y1 = ny });

        var ok = await InputSync.TapAsync(targets, nx, ny);
        Log($"点击 ({nx:0.00}, {ny:0.00}) → {ok}/{targets.Count} 台");
    }

    private async void OnTileSwipe(DeviceTile tile, double nx1, double ny1, double nx2, double ny2, int durationMs)
    {
        SetActive(tile);
        DeviceList.SelectedItem = tile;
        var targets = BuildTargets(tile);
        if (targets.Count == 0) return;

        if (_recording) RecordStep(new MacroStep { Kind = "swipe", X1 = nx1, Y1 = ny1, X2 = nx2, Y2 = ny2, Duration = durationMs });

        var ok = await InputSync.SwipeAsync(targets, nx1, ny1, nx2, ny2, durationMs);
        Log($"滑动 ({nx1:0.00},{ny1:0.00})→({nx2:0.00},{ny2:0.00}) → {ok}/{targets.Count} 台");
    }

    private async void OnSendTextClick(object sender, RoutedEventArgs e) => await SendTextAsync();

    private async void OnTextInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await SendTextAsync();
        }
    }

    private async Task SendTextAsync()
    {
        var text = TextInputBox.Text;
        if (string.IsNullOrWhiteSpace(text)) return;

        var targets = BuildTargets(_active);
        if (targets.Count == 0) return;

        if (_recording) RecordStep(new MacroStep { Kind = "text", Text = text });

        var ok = await InputSync.TextAsync(targets, text);
        Log($"文字「{text}」→ {ok}/{targets.Count} 台");
        TextInputBox.Text = "";
    }

    private async void OnBackClick(object sender, RoutedEventArgs e) => await SendKeyAsync(4);
    private async void OnHomeClick(object sender, RoutedEventArgs e) => await SendKeyAsync(3);
    private async void OnRecentsClick(object sender, RoutedEventArgs e) => await SendKeyAsync(187);

    private async Task SendKeyAsync(int keyCode)
    {
        var targets = BuildTargets(_active);
        if (targets.Count == 0) return;
        var ok = await InputSync.KeyAsync(targets, keyCode);
        Log($"按键 {keyCode} → {ok}/{targets.Count} 台");
    }

    private async void OnBatchCommandClick(object sender, RoutedEventArgs e)
    {
        var command = BatchCmdBox.Text?.Trim();
        if (string.IsNullOrEmpty(command)) return;

        var targets = BuildTargets(_active);
        if (targets.Count == 0) return;

        Log($"批量执行： {command}");
        var ok = await InputSync.ShellAsync(targets, command);
        Log($"批量命令完成： {ok}/{targets.Count} 台");
    }

    // ---------------- 连接 ----------------
    private void OnConnectModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WirelessCard is null || WiredCard is null || ConnectHint is null) return;

        var wireless = ConnectModeCombo.SelectedIndex == 1;
        WirelessCard.Visibility = wireless ? Visibility.Visible : Visibility.Collapsed;
        WiredCard.Visibility = wireless ? Visibility.Collapsed : Visibility.Visible;
        ConnectHint.Text = wireless
            ? "手机「无线调试」里显示的 IP、配对端口和配对码填到下面，先配对再连接。"
            : "USB 连接后手机弹出授权，勾选「始终允许」即可。";
    }

    private async void OnPairClick(object sender, RoutedEventArgs e)
    {
        var ip = IpBox.Text?.Trim() ?? "";
        var port = PairPortBox.Text?.Trim() ?? "";
        var code = PairCodeBox.Text?.Trim() ?? "";
        if (ip.Length == 0 || port.Length == 0 || code.Length == 0)
        {
            Log("配对需要填 IP、配对端口和配对码");
            return;
        }

        Log($"配对 {ip}:{port} …");
        var result = await Adb.PairAsync($"{ip}:{port}", code);
        Log(result.Ok ? "配对成功" : "配对失败： " + result.Trimmed);
        if (result.Ok) await RefreshAsync(discovery: false);
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        var ip = IpBox.Text?.Trim() ?? "";
        var port = ConnectPortBox.Text?.Trim() ?? "5555";
        if (ip.Length == 0)
        {
            Log("连接需要填设备 IP");
            return;
        }

        Log($"连接 {ip}:{port} …");
        var result = await Adb.ConnectAsync($"{ip}:{port}");
        var text = result.Trimmed.ToLowerInvariant();
        var ok = result.Ok && !text.Contains("failed") && !text.Contains("refused") && !text.Contains("unable");
        Log(ok ? $"已连接 {ip}:{port}" : "连接失败： " + result.Trimmed);
        if (ok) await RefreshAsync(discovery: false);
    }

    private void OnSyncToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        UpdateStatusBar();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Diagnostics.Line -= OnDiagnosticLine;
        foreach (var session in _sessions.Values) session.Dispose();
        foreach (var shot in _shots.Values) shot.Dispose();
        _sessions.Clear();
        _shots.Clear();
    }
}
