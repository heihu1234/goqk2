using GoQK.Client.Core;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace GoQK.Client;

/// <summary>
/// 单设备控制窗口：双击设备卡片打开。
/// 优先复用主窗口已建立的 scrcpy 会话（scrcpy-server 3.3.1 不支持同设备多实例，
/// 所以采用“会话转移”：打开时主窗口把 session+player 移交过来，关闭时归还）。
/// 若主窗口没有推流会话（如截图模式），则本窗口自行新建会话，关闭时自行释放。
/// 输入只作用于本设备（不广播）。
/// </summary>
public sealed partial class DeviceDetailWindow : Window
{
    private readonly DeviceItem _item;
    private InputTarget _target;
    private ScrcpySession? _session;
    private H264Player? _player;
    private readonly bool _owned;   // true = 本窗口自建会话，负责释放；false = 借用主窗口，归还即可
    private Microsoft.Graphics.Canvas.CanvasRenderTarget? _frame;

    private bool _pressing;
    private double _startX, _startY;
    private DateTime _pressedAt;
    private DateTime _lastSwipeAt;

    public DeviceDetailWindow(DeviceItem item, ScrcpySession? session, H264Player? player)
    {
        InitializeComponent();

        _item = item;
        _target = new InputTarget(item.Serial, item.Width > 0 ? item.Width : 1080, item.Height > 0 ? item.Height : 2400);
        _session = session;
        _player = player;
        _owned = session is null;

        Title = $"单独控制 · {item.Title}";
        HintText.Text = $"点击/拖动画面对应操作手机；当前设备： {item.Serial}（输入只作用于本设备）";

        try
        {
            var area = Microsoft.UI.Windowing.DisplayArea
                .GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary)
                .WorkArea;
            var width = Math.Min(760, Math.Max(520, area.Width - 120));
            var height = Math.Min(900, area.Height - 80);
            AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        }
        catch { }

        Closed += OnWindowClosed;

        HitArea.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
        HitArea.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
        HitArea.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), true);
        HitArea.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnPointerCanceled), true);
        HitArea.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnPointerCanceled), true);

        _ = DispatcherQueue.TryEnqueue(async () => await StartStreamAsync());
    }

    private async Task StartStreamAsync()
    {
        try
        {
            if (_session is not null && _player is not null)
            {
                // 借用主窗口转移过来的会话，画面立即恢复，无需重新启动推流。
                _player.FrameCopied += OnFrameCopied;
                _session.Faulted += message => _ = DispatcherQueue.TryEnqueue(() =>
                {
                    Placeholder.Text = "推流已中断：" + message;
                    Placeholder.Visibility = Visibility.Visible;
                });
            }
            else
            {
                // 主窗口没有推流会话（截图模式/未开启自动推流）：自建会话，关闭时释放。
                var session = new ScrcpySession(_item.Serial);
                var player = new H264Player(DispatcherQueue);
                _player = player;
                _session = session;
                player.FrameCopied += OnFrameCopied;
                await session.StartAsync();
            }

            // 输入坐标按物理屏幕尺寸
            var size = await Adb.GetScreenSizeAsync(_item.Serial);
            if (!string.IsNullOrWhiteSpace(size))
            {
                var parts = size.Split('x');
                if (parts.Length == 2 &&
                    int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w > 0 && h > 0)
                {
                    _target = new InputTarget(_item.Serial, w, h);
                }
            }

            Video.ClearColor = Microsoft.UI.Colors.Black;
            Placeholder.Visibility = Visibility.Collapsed;
            HintText.Text = $"点击/拖动画面对应操作手机；当前设备： {_item.Serial}（输入只作用于本设备）";
        }
        catch (Exception ex)
        {
            Placeholder.Text = "推流启动失败：" + ex.Message;
            Placeholder.Visibility = Visibility.Visible;
            HintText.Text = "本窗口无实时画面，仅提供按键与文字输入。";
        }
    }

    private void OnFrameCopied(Microsoft.Graphics.Canvas.CanvasRenderTarget frame)
    {
        _frame = frame;
        Video.Invalidate();
    }

    private void OnStreamDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        // Win2D 设备丢失兜底：绘制回调抛异常会导致 XAML FailFast 崩溃。
        try
        {
            DrawStream(sender, args);
        }
        catch
        {
            _frame = null;
            sender.Invalidate();
        }
    }

    private void DrawStream(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var frame = _frame;
        if (frame is null) return;

        var cw = (float)sender.ActualWidth;
        var ch = (float)sender.ActualHeight;
        var bw = (float)frame.Bounds.Width;
        var bh = (float)frame.Bounds.Height;
        if (bw <= 0 || bh <= 0 || cw <= 0 || ch <= 0) return;

        var scale = Math.Min(cw / bw, ch / bh);
        var w = bw * scale;
        var h = bh * scale;
        args.DrawingSession.Clear(Microsoft.UI.Colors.Black);
        args.DrawingSession.DrawImage(frame, new Windows.Foundation.Rect((cw - w) / 2, (ch - h) / 2, w, h),
            frame.Bounds, 1f, Microsoft.Graphics.Canvas.CanvasImageInterpolation.Linear);
    }

    // ---------------- 指针 → 输入 ----------------
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(HitArea);
        _pressing = true;
        _startX = point.Position.X;
        _startY = point.Position.Y;
        _pressedAt = DateTime.UtcNow;
        _lastSwipeAt = DateTime.MinValue;
        HitArea.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_pressing) return;
        var point = e.GetCurrentPoint(HitArea);
        var dx = point.Position.X - _startX;
        var dy = point.Position.Y - _startY;
        if (Math.Sqrt(dx * dx + dy * dy) < 18) return;
        if ((DateTime.UtcNow - _lastSwipeAt).TotalMilliseconds < 220) return;

        var w = Math.Max(1, HitArea.ActualWidth);
        var h = Math.Max(1, HitArea.ActualHeight);
        var duration = (int)Math.Clamp((DateTime.UtcNow - _pressedAt).TotalMilliseconds, 80, 800);

        _ = SwipeAsync(_startX / w, _startY / h, point.Position.X / w, point.Position.Y / h, duration);

        _startX = point.Position.X;
        _startY = point.Position.Y;
        _pressedAt = DateTime.UtcNow;
        _lastSwipeAt = DateTime.UtcNow;
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_pressing) return;
        _pressing = false;
        HitArea.ReleasePointerCapture(e.Pointer);
        e.Handled = true;

        if ((DateTime.UtcNow - _pressedAt).TotalMilliseconds > 600) return;

        var w = Math.Max(1, HitArea.ActualWidth);
        var h = Math.Max(1, HitArea.ActualHeight);
        var point = e.GetCurrentPoint(HitArea);
        _ = TapAsync(point.Position.X / w, point.Position.Y / h);
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e) => _pressing = false;

    private async Task TapAsync(double nx, double ny)
    {
        var ok = await InputSync.TapAsync(new[] { _target }, nx, ny);
        HintText.Text = $"点击 ({nx:0.00}, {ny:0.00}) {(ok == 1 ? "已送达" : "失败")}";
    }

    private async Task SwipeAsync(double nx1, double ny1, double nx2, double ny2, int durationMs)
    {
        var ok = await InputSync.SwipeAsync(new[] { _target }, nx1, ny1, nx2, ny2, durationMs);
        HintText.Text = $"滑动 {(ok == 1 ? "已送达" : "失败")}";
    }

    private async void OnTextInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await SendTextAsync();
        }
    }

    private async void OnSendTextClick(object sender, RoutedEventArgs e) => await SendTextAsync();

    private async Task SendTextAsync()
    {
        var text = TextInputBox.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        var ok = await InputSync.TextAsync(new[] { _target }, text);
        HintText.Text = $"文字「{text}」{(ok == 1 ? "已送达" : "失败")}";
        TextInputBox.Text = "";
    }

    private async void OnBackClick(object sender, RoutedEventArgs e)
    {
        await InputSync.KeyAsync(new[] { _target }, 4);
        HintText.Text = "返回键已发送";
    }

    private async void OnHomeClick(object sender, RoutedEventArgs e)
    {
        await InputSync.KeyAsync(new[] { _target }, 3);
        HintText.Text = "主页键已发送";
    }

    private async void OnRecentsClick(object sender, RoutedEventArgs e)
    {
        await InputSync.KeyAsync(new[] { _target }, 187);
        HintText.Text = "最近任务键已发送";
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (!_owned)
        {
            // 借用的会话/播放器由主窗口收回，这里只解绑事件。
            if (_player is not null)
            {
                try { _player.FrameCopied -= OnFrameCopied; } catch { }
            }
            _player = null;
            _session = null;
            return;
        }

        if (_player is not null)
        {
            try { _player.FrameCopied -= OnFrameCopied; } catch { }
            try { _player.Dispose(); } catch { }
        }
        try { _session?.Dispose(); } catch { }
    }
}
