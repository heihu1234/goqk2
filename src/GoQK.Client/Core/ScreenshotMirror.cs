namespace GoQK.Client.Core;

/// <summary>截图流投屏（兼容模式）：adb exec-out screencap，帧率约 1-2fps。</summary>
public sealed class ScreenshotMirror : IDisposable
{
    private readonly string _serial;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    public event Action<byte[]>? FrameReady;

    public int IntervalMs { get; set; } = 800;

    public ScreenshotMirror(string serial)
    {
        _serial = serial;
    }

    public void Start()
    {
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var png = await Adb.ExecOutBytesAsync(_serial, "screencap -p", 6000, _cts.Token).ConfigureAwait(false);
                if (png.Length > 8) FrameReady?.Invoke(png);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Diagnostics.Log($"[{_serial}] 截图失败： {ex.Message}");
            }

            try { await Task.Delay(IntervalMs, _cts.Token).ConfigureAwait(false); }
            catch { break; }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
    }
}
