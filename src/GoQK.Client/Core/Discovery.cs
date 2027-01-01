using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace GoQK.Client.Core;

/// <summary>被控端 UDP 广播应答（协议来自 v1 DiscoveryService）。</summary>
public sealed class SlaveInfo
{
    public string Magic { get; set; } = "";
    public string Role { get; set; } = "";
    public string App { get; set; } = "";
    public string Name { get; set; } = "";
    public string Model { get; set; } = "";
    public string Android { get; set; } = "";
    public string Ip { get; set; } = "";
    public int Connect { get; set; }
    public bool Pair { get; set; }
}

public static class Discovery
{
    public const int Port = 45287;
    public const string RequestMagic = "GOQK_DISCOVER";

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public static async Task<List<SlaveInfo>> ScanAsync(int listenMs = 1800, CancellationToken ct = default)
    {
        var found = new List<SlaveInfo>();
        var seen = new HashSet<string>();

        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.EnableBroadcast = true;
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

        var payload = Encoding.UTF8.GetBytes(RequestMagic);
        foreach (var target in BroadcastTargets())
        {
            try { await udp.SendAsync(payload, payload.Length, new IPEndPoint(target, Port)).ConfigureAwait(false); }
            catch { }
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(listenMs);
        var buffer = new byte[4096];

        while (!cts.IsCancellationRequested)
        {
            try
            {
                var receive = udp.ReceiveAsync(cts.Token);
                var res = await receive.ConfigureAwait(false);
                var text = Encoding.UTF8.GetString(res.Buffer, 0, res.Buffer.Length).Trim();
                if (!text.Contains("GOQK_SLAVE", StringComparison.Ordinal)) continue;

                SlaveInfo? info;
                try { info = JsonSerializer.Deserialize<SlaveInfo>(text, JsonOpts); }
                catch { info = new SlaveInfo { Name = "未知设备" }; }

                if (info is null) continue;
                if (string.IsNullOrWhiteSpace(info.Ip)) info.Ip = res.RemoteEndPoint.Address.ToString();
                if (!seen.Add(info.Ip)) continue;
                found.Add(info);
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { break; }
            catch { }
        }

        return found;
    }

    private static IEnumerable<IPAddress> BroadcastTargets()
    {
        yield return IPAddress.Broadcast;

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            foreach (var uni in nic.GetIPProperties().UnicastAddresses)
            {
                if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (uni.IPv4Mask is null) continue;

                var ip = uni.Address.GetAddressBytes();
                var mask = uni.IPv4Mask.GetAddressBytes();
                if (ip.Length != 4 || mask.Length != 4) continue;

                var bcast = new byte[4];
                for (var i = 0; i < 4; i++) bcast[i] = (byte)(ip[i] | (mask[i] ^ 0xFF));
                yield return new IPAddress(bcast);
            }
        }
    }
}
