using System.ComponentModel;
using GoQK.Client.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace GoQK.Client.Controls;

public sealed partial class DeviceTile : UserControl
{
    private bool _pressing;
    private double _startX, _startY;
    private DateTime _pressedAt;
    private DateTime _lastSwipeAt;
    private bool _swiped;
    private bool _active;

    public DeviceTile()
    {
        InitializeComponent();
        HitArea.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
        HitArea.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
        HitArea.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), true);
        HitArea.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnPointerCanceled), true);
        HitArea.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnPointerCanceled), true);
        HitArea.DoubleTapped += OnHitAreaDoubleTapped;
    }

    public DeviceItem? Device { get; private set; }

    public H264Player? Player { get; private set; }

    private Microsoft.Graphics.Canvas.CanvasRenderTarget? _frame;

    public bool IsActive
    {
        get => _active;
        set
        {
            _active = value;
            Root.BorderThickness = new Thickness(value ? 2 : 1);
            Root.BorderBrush = new SolidColorBrush(value
                ? Color.FromArgb(0xFF, 0x2E, 0x7D, 0x32)
                : Color.FromArgb(0x33, 0x88, 0x88, 0x88));
        }
    }

    public event Action<DeviceTile, double, double>? TapRequested;
    public event Action<DeviceTile, double, double, double, double, int>? SwipeRequested;
    public event Action<DeviceTile>? DetailRequested;

    private void OnHitAreaDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        DetailRequested?.Invoke(this);
        e.Handled = true;
    }

    public void Bind(DeviceItem item)
    {
        Device = item;
        TitleText.Text = $"{item.Title} · {item.Caption}";
        SizeText.Text = string.IsNullOrEmpty(item.Ip) ? item.Serial : item.Ip;
        UpdateOnline();
        UpdateStatus();
        item.PropertyChanged += OnDeviceChanged;
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItem.Online)) UpdateOnline();
        if (e.PropertyName is nameof(DeviceItem.Status)) UpdateStatus();
        if (e.PropertyName is nameof(DeviceItem.Width) or nameof(DeviceItem.Height)) UpdateStatus();
    }

    private void UpdateOnline()
    {
        var online = Device?.Online == true;
        OnlineDot.Fill = new SolidColorBrush(online ? Color.FromArgb(0xFF, 0x4C, 0xAF, 0x50) : Color.FromArgb(0xFF, 0xEF, 0x6C, 0x00));
    }

    private void UpdateStatus()
    {
        var device = Device;
        if (device is null) return;
        var size = device.Width > 0 ? $"  ·  {device.Width}×{device.Height}" : "";
        StatusText.Text = device.Status + size;
    }

    public void AttachPlayer(H264Player player)
    {
        Player = player;
        Stream.ClearColor = Microsoft.UI.Colors.Black;
        player.FrameCopied += OnFrameReady;
        Stream.Visibility = Visibility.Visible;
        Poster.Visibility = Visibility.Collapsed;
        Placeholder.Visibility = Visibility.Collapsed;
        ModeText.Text = "推流";
    }

    /// <summary>新帧到达（UI 线程）：记录并请求重绘。</summary>
    public void OnFrameReady(Microsoft.Graphics.Canvas.CanvasRenderTarget frame)
    {
        _frame = frame;
        Stream.Invalidate();
    }

    private void OnStreamDraw(Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl sender,
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasDrawEventArgs args)
    {
        // Win2D 设备丢失（驱动重置/独显切换）会让 DrawImage 抛异常；
        // CanvasControl 绘制回调抛异常会导致 XAML FailFast 崩溃，必须兜住。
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

    private void DrawStream(Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl sender,
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasDrawEventArgs args)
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

    public void SetPlaceholder(string text)
    {
        Placeholder.Text = text;
        Placeholder.Visibility = Visibility.Visible;
        Stream.Visibility = Visibility.Collapsed;
        Poster.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// 临时摘除播放器（不释放）：画面转由单独控制窗口渲染。
    /// 与 ClearPlayer 不同，这里保留 player 的生命周期，归还时用 AttachPlayer 挂回。
    /// </summary>
    public void DetachPlayer()
    {
        if (Player is not null)
        {
            try { Player.FrameCopied -= OnFrameReady; } catch { }
        }
        Player = null;
        _frame = null;
        Stream.Visibility = Visibility.Collapsed;
        Placeholder.Text = "画面在单独控制窗口";
        Placeholder.Visibility = Visibility.Visible;
        ModeText.Text = "借用";
    }

    public void ClearPlayer()
    {
        if (Player is not null)
        {
            try { Player.FrameCopied -= OnFrameReady; } catch { }
            try { Player.Dispose(); } catch { }
        }
        Player = null;
        _frame = null;
        Stream.Visibility = Visibility.Collapsed;
    }

    private byte[] _lastPng = Array.Empty<byte>();

    public void ShowScreenshot(byte[] png)
    {
        if (ReferenceEquals(png, _lastPng) || png.Length == 0) return;
        _lastPng = png;
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream))
                {
                    writer.WriteBytes(png);
                    await writer.StoreAsync();
                    await writer.FlushAsync();
                    writer.DetachStream();
                }
                stream.Seek(0);
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                Poster.Source = bitmap;
                Poster.Visibility = Visibility.Visible;
                Stream.Visibility = Visibility.Collapsed;
                Placeholder.Visibility = Visibility.Collapsed;
                ModeText.Text = "截图";
            }
            catch
            {
                // 忽略单帧解码失败
            }
        });
    }

    // ---------- 指针 → 归一化坐标 ----------
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(HitArea);
        _pressing = true;
        _swiped = false;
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
        var distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < 18) return;
        if ((DateTime.UtcNow - _lastSwipeAt).TotalMilliseconds < 220) return;

        var w = Math.Max(1, HitArea.ActualWidth);
        var h = Math.Max(1, HitArea.ActualHeight);
        var duration = (int)Math.Clamp((DateTime.UtcNow - _pressedAt).TotalMilliseconds, 80, 800);

        SwipeRequested?.Invoke(this, _startX / w, _startY / h, point.Position.X / w, point.Position.Y / h, duration);

        _startX = point.Position.X;
        _startY = point.Position.Y;
        _pressedAt = DateTime.UtcNow;
        _lastSwipeAt = DateTime.UtcNow;
        _swiped = true;
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_pressing) return;
        _pressing = false;
        HitArea.ReleasePointerCapture(e.Pointer);
        e.Handled = true;

        if (_swiped) return;
        if ((DateTime.UtcNow - _pressedAt).TotalMilliseconds > 600) return;

        var w = Math.Max(1, HitArea.ActualWidth);
        var h = Math.Max(1, HitArea.ActualHeight);
        var point = e.GetCurrentPoint(HitArea);
        TapRequested?.Invoke(this, point.Position.X / w, point.Position.Y / h);
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _pressing = false;
    }
}
