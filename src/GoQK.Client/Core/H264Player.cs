using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;

namespace GoQK.Client.Core;

/// <summary>
/// 把 scrcpy 的 H.264 裸流（Annex-B）喂给 MediaStreamSource，由 MediaPlayer 后台解码。
/// 帧服务器模式（IsVideoFrameServerEnabled）：媒体管线不参与 XAML 合成，
/// 解码帧经 CopyFrameToVideoSurface 拷入 CanvasRenderTarget，由 CanvasControl GPU 直绘。
///
/// 关键设计（踩坑记录）：
/// - 不用 MediaPlayerElement/MediaImageDirect：媒体合成层与 XAML 互锁会冻结 UI 线程。
/// - scrcpy 的 pts 是设备开机微秒数，量级巨大；且静止画面时包流稀疏。
///   因此使用按 30fps 合成的时间戳，并把管线延迟到首个数据包到达时才创建，
///   保证首个样本前不出现"取帧饥饿"（deferral 长时间挂起会让 MSS 静默终止流）。
/// - 画面静止时 scrcpy 编码器不发新帧，这里重复喂最后一帧，保持解码管线持续出图。
/// </summary>
public sealed class H264Player : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly VideoEncodingProperties _videoProps;
    private readonly object _gate = new();
    private readonly Queue<VideoPacket> _queue = new();

    private MediaStreamSource? _source;
    private MediaPlayer? _player;
    private CanvasRenderTarget? _target;
    private VideoPacket? _lastVideo;
    private byte[]? _config;
    private bool _firstKeySent;
    private bool _pipelineReady;
    private bool _disposed;
    private long _frameIndex;
    private int _copying;
    private int _dbgVfa;
    private int _dbgReq;

    /// <summary>新帧已拷入渲染目标（UI 线程触发）。</summary>
    public event Action<CanvasRenderTarget>? FrameCopied;

    public H264Player(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _videoProps = VideoEncodingProperties.CreateH264();
    }

    /// <summary>视频流尺寸（来自 scrcpy 编解码元数据），在管线创建前设置。</summary>
    public void SetVideoSize(int width, int height)
    {
        try
        {
            _videoProps.Width = (uint)width;
            _videoProps.Height = (uint)height;
        }
        catch { }
    }

    /// <summary>由推流读取线程调用。</summary>
    public void Push(VideoPacket packet)
    {
        if (_disposed) return;
        EnsurePipeline();

        lock (_gate)
        {
            if (packet.Config)
            {
                _config = packet.Data;
            }
            else
            {
                _lastVideo = packet;
                if (_queue.Count > 120) _queue.Dequeue();
                _queue.Enqueue(packet);
            }
        }
    }

    private void EnsurePipeline()
    {
        if (_pipelineReady) return;
        _pipelineReady = true;

        var descriptor = new VideoStreamDescriptor(_videoProps);
        _source = new MediaStreamSource(descriptor) { BufferTime = TimeSpan.Zero };
        _source.SampleRequested += OnSampleRequested;

        _player = new MediaPlayer { AutoPlay = false, IsVideoFrameServerEnabled = true };
        _player.CommandManager.IsEnabled = false;
        _player.MediaFailed += (_, e) => Diagnostics.Log($"[dbg] MediaFailed: {e.ErrorMessage} ({e.Error})");
        _player.VideoFrameAvailable += OnVideoFrameAvailable;
        _player.Source = MediaSource.CreateFromMediaStreamSource(_source);
        _player.Play();
        Diagnostics.Log("[dbg] pipeline created");
    }

    private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        if (_disposed) return;
        var n = Interlocked.Increment(ref _dbgReq);
        if (n <= 2 || n % 1000 == 0) Diagnostics.Log($"[dbg] req#{n}");

        // 常规路径总有数据（队列或最后一帧重喂）；没有数据时只能空手返回。
        TryFill(args.Request);
    }

    private void OnVideoFrameAvailable(MediaPlayer sender, object args)
    {
        if (_disposed) return;
        var dbg = Interlocked.Increment(ref _dbgVfa);
        if (dbg <= 2 || dbg % 600 == 0) Diagnostics.Log($"[dbg] vfa#{dbg}");
        if (Interlocked.CompareExchange(ref _copying, 1, 0) != 0) return;

        try
        {
            var session = sender.PlaybackSession;
            var w = session.NaturalVideoWidth;
            var h = session.NaturalVideoHeight;
            if (w <= 0 || h <= 0) return;

            if (_target is null ||
                (int)_target.SizeInPixels.Width != w || (int)_target.SizeInPixels.Height != h)
            {
                _target?.Dispose();
                _target = new CanvasRenderTarget(
                    CanvasDevice.GetSharedDevice(), w, h, 96,
                    Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    CanvasAlphaMode.Premultiplied);
            }

            sender.CopyFrameToVideoSurface(_target);
            var target = _target;
            var handler = FrameCopied;
            if (handler is not null)
            {
                _dispatcher.TryEnqueue(() =>
                {
                    try { handler(target); } catch { }
                });
            }
        }
        catch (Exception ex)
        {
            // 设备丢失（驱动重置/独显切换）会让拷帧失败；丢弃渲染目标，
            // 下一帧会用新设备重建。持续失败不能外抛（UI 线程 XAML FailFast）。
            Diagnostics.Log($"[dbg] copy fail: {ex.Message}");
            try { _target?.Dispose(); } catch { }
            _target = null;
        }
        finally
        {
            Interlocked.Exchange(ref _copying, 0);
        }
    }

    private bool TryFill(MediaStreamSourceSampleRequest request)
    {
        while (true)
        {
            VideoPacket? packet;
            lock (_gate)
            {
                packet = _queue.Count > 0 ? _queue.Dequeue() : _lastVideo;
            }
            if (packet is null) return false;

            var data = packet.Data;
            if (packet.KeyFrame && _config is not null && _config.Length > 0)
            {
                var merged = new byte[_config.Length + data.Length];
                Buffer.BlockCopy(_config, 0, merged, 0, _config.Length);
                Buffer.BlockCopy(data, 0, merged, _config.Length, data.Length);
                data = merged;
            }
            if (packet.KeyFrame) _firstKeySent = true;

            try
            {
                var buffer = Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(data);
                var timestamp = TimeSpan.FromTicks(Interlocked.Increment(ref _frameIndex) * 333_333);
                var sample = MediaStreamSample.CreateFromBuffer(buffer, timestamp);
                sample.Duration = TimeSpan.FromMilliseconds(33);
                sample.KeyFrame = packet.KeyFrame;
                request.Sample = sample;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        if (_player is not null)
        {
            try { _player.VideoFrameAvailable -= OnVideoFrameAvailable; } catch { }
            try { _player.Pause(); } catch { }
            try { _player.Dispose(); } catch { }
        }
        if (_source is not null)
        {
            try { _source.SampleRequested -= OnSampleRequested; } catch { }
        }

        _target?.Dispose();
        _target = null;
    }
}
