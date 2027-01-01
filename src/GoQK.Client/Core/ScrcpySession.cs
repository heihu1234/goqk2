using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GoQK.Client.Core;

public sealed class VideoPacket
{
    public byte[] Data { get; init; } = Array.Empty<byte>();
    public bool Config { get; init; }
    public bool KeyFrame { get; init; }
    public long PtsUs { get; init; }
}

/// <summary>
/// 基于 scrcpy-server 3.x 协议的投屏会话：
/// adb push scrcpy-server.jar → adb forward → 启动 server → 读取 H.264 裸流。
/// </summary>
public sealed class ScrcpySession : IDisposable
{
    public const string ServerVersion = "3.3.1";
    public const string RemoteJar = "/data/local/tmp/scrcpy-server.jar";

    private readonly string _serial;
    private readonly CancellationTokenSource _cts = new();
    private Process? _serverProcess;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private int _localPort;
    // scrcpy-server 3.3.1 不支持 socket_name 自定义选项（会报 Unknown server option），
    // 因此只能用默认 socket 名，同一设备同时只能有一个会话——
    // 详细控制窗口采用“会话转移”方案复用主窗口的会话。
    private const string SocketName = "scrcpy";
    private bool _disposed;

    public event Action<VideoPacket>? PacketReceived;
    public event Action<int, int>? SizeChanged;
    public event Action<string>? Faulted;

    public int VideoWidth { get; private set; }
    public int VideoHeight { get; private set; }
    public string DeviceName { get; private set; } = "";
    public bool IsRunning { get; private set; }

    public ScrcpySession(string serial)
    {
        _serial = serial;
    }

    public async Task StartAsync(int maxSize = 1280, int bitRate = 4_000_000, int maxFps = 30, CancellationToken ct = default)
    {
        if (!Adb.Available) throw new InvalidOperationException("未找到 adb.exe，请把 adb.exe 放到程序目录。");

        var jar = Path.Combine(AppContext.BaseDirectory, "scrcpy-server");
        if (!File.Exists(jar)) throw new FileNotFoundException("缺少 scrcpy-server 文件", jar);

        var push = await Adb.RunAsync($"-s {Adb.Quote(_serial)} push \"{jar}\" {RemoteJar}", 30_000, ct)
            .ConfigureAwait(false);
        if (!push.Ok) throw new InvalidOperationException("推送 scrcpy-server 失败：" + push.Trimmed);

        _localPort = GetFreePort();
        var forward = await Adb.RunAsync($"-s {Adb.Quote(_serial)} forward tcp:{_localPort} localabstract:{SocketName}", 10_000, ct)
            .ConfigureAwait(false);
        if (!forward.Ok) throw new InvalidOperationException("adb forward 失败：" + forward.Trimmed);

        var options = string.Join(' ',
            $"log_level=info",
            $"max_size={maxSize}",
            $"max_fps={maxFps}",
            $"video_bit_rate={bitRate}",
            "video_codec=h264",
            "audio=false",
            "control=false",
            "tunnel_forward=true",
            "send_device_meta=true",
            "send_codec_meta=true",
            "send_dummy_byte=false",
            "cleanup=true",
            "power_off_on_close=false");

        var remoteCmd = $"CLASSPATH={RemoteJar} app_process / com.genymobile.scrcpy.Server {ServerVersion} {options}";
        var psi = new ProcessStartInfo(Adb.Exe, $"-s {Adb.Quote(_serial)} shell \"{remoteCmd}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        _serverProcess = new Process { StartInfo = psi };
        _serverProcess.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) Diagnostics.Log($"[{_serial}] server: {e.Data}"); };
        _serverProcess.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) Diagnostics.Log($"[{_serial}] server!: {e.Data}"); };
        _serverProcess.Start();
        _serverProcess.BeginOutputReadLine();
        _serverProcess.BeginErrorReadLine();

        // 等待 server 起来并接受连接。
        // 注意：端口被 adb forward 后，本地连接可能"成功"但设备端 server 尚未监听，
        // adb 会立即关闭该连接——因此读头部也必须参与重试，否则会误判为推流失败。
        Exception? last = null;
        for (var attempt = 0; attempt < 48; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            TcpClient? tcp = null;
            try
            {
                tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, _localPort, ct).ConfigureAwait(false);
                _client = tcp;
                _stream = tcp.GetStream();

                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(5000);

                // 头部：设备名 64B + 编解码信息 12B
                var nameBuf = new byte[64];
                await ReadExactlyAsync(nameBuf, attemptCts.Token).ConfigureAwait(false);
                DeviceName = Encoding.UTF8.GetString(nameBuf).TrimEnd('\0', ' ');

                var meta = new byte[12];
                await ReadExactlyAsync(meta, attemptCts.Token).ConfigureAwait(false);
                ParseCodecMeta(meta);
                break;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 单次尝试超时，重试
                last = new TimeoutException("读取 scrcpy 协议头超时");
                CleanupAttempt(tcp);
                if (_serverProcess.HasExited)
                    throw new InvalidOperationException($"scrcpy server 已退出（code {_serverProcess.ExitCode}）", last);
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                CleanupAttempt(tcp);
                if (_serverProcess.HasExited)
                    throw new InvalidOperationException($"scrcpy server 已退出（code {_serverProcess.ExitCode}）", last);
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
        if (_stream is null) throw new InvalidOperationException("连接 scrcpy 视频流超时", last);

        IsRunning = true;
        _ = Task.Run(() => ReadLoopAsync(_cts.Token), CancellationToken.None);
    }

    private void CleanupAttempt(TcpClient? tcp)
    {
        try { _stream?.Dispose(); } catch { }
        _stream = null;
        try { tcp?.Dispose(); } catch { }
        _client = null;
    }

    private void ParseCodecMeta(byte[] meta)
    {
        var fourcc = Encoding.ASCII.GetString(meta, 0, 4);
        var a = BinaryPrimitives.ReadInt32BigEndian(meta.AsSpan(0, 4));
        var b = BinaryPrimitives.ReadInt32BigEndian(meta.AsSpan(4, 4));
        var c = BinaryPrimitives.ReadInt32BigEndian(meta.AsSpan(8, 4));

        // 常见组合：codecId + width + height；也兼容旧的 width + height + 保留位
        if (fourcc is "h264" or "h265" or "av01" or "av1 " or "vp09" or "vp08")
        {
            VideoWidth = Math.Max(b, 0);
            VideoHeight = Math.Max(c, 0);
        }
        else if (a is > 0 and < 20000 && b is > 0 and < 20000)
        {
            VideoWidth = a;
            VideoHeight = b;
        }
        if (VideoWidth > 0 && VideoHeight > 0)
        {
            Diagnostics.Log($"[{_serial}] 视频尺寸 {VideoWidth}x{VideoHeight}");
            SizeChanged?.Invoke(VideoWidth, VideoHeight);
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var header = new byte[12];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await ReadExactlyAsync(header, ct).ConfigureAwait(false);

                var ptsFlags = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(0, 8));
                var size = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8, 4));
                if (size <= 0 || size > 16 * 1024 * 1024) throw new InvalidDataException($"非法帧长度 {size}");

                var payload = new byte[size];
                await ReadExactlyAsync(payload, ct).ConfigureAwait(false);

                var packet = new VideoPacket
                {
                    Data = payload,
                    Config = (ptsFlags & (1UL << 63)) != 0,
                    KeyFrame = (ptsFlags & (1UL << 62)) != 0,
                    PtsUs = (long)(ptsFlags & 0x3FFF_FFFF_FFFF_FFFFUL),
                };
                PacketReceived?.Invoke(packet);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                Diagnostics.Log($"[{_serial}] 视频流中断： {ex.Message}");
                Faulted?.Invoke(ex.Message);
            }
        }
        finally
        {
            IsRunning = false;
        }
    }

    private async Task ReadExactlyAsync(byte[] buffer, CancellationToken ct)
    {
        var stream = _stream ?? throw new InvalidOperationException("视频流未建立");
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read <= 0) throw new EndOfStreamException("scrcpy 流已关闭");
            offset += read;
        }
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsRunning = false;

        try { _cts.Cancel(); } catch { }
        try { _stream?.Dispose(); } catch { }
        try { _client?.Dispose(); } catch { }
        try { if (_serverProcess is { HasExited: false }) _serverProcess.Kill(true); } catch { }
        try { _serverProcess?.Dispose(); } catch { }

        if (_localPort > 0)
        {
            try { _ = Adb.RunAsync($"-s {Adb.Quote(_serial)} forward --remove tcp:{_localPort}", 4000); } catch { }
            try { _ = Adb.RunAsync($"-s {Adb.Quote(_serial)} shell pkill -f com.genymobile.scrcpy.Server", 4000); } catch { }
        }
    }
}

public static class Diagnostics
{
    public static event Action<string>? Line;

    public static void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        try { Line?.Invoke(line); } catch { }
    }
}
