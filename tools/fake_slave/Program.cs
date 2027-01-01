using System.Net;
using System.Net.Sockets;
using System.Text;

// 模拟被控端：按 v1 协议应答 UDP 广播，用于在没有真机时验证主控端局域网发现。
var port = 45287;
var seconds = args.Length > 0 ? int.Parse(args[0]) : 240;
var model = args.Length > 1 ? args[1] : "Redmi Note 12";

using var udp = new UdpClient(AddressFamily.InterNetwork);
udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
udp.EnableBroadcast = true;

Console.WriteLine($"fake slave listening on udp/{port} for {seconds}s as '{model}'");
Console.Out.Flush();

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));

while (!cts.IsCancellationRequested)
{
    UdpReceiveResult packet;
    try
    {
        packet = await udp.ReceiveAsync(cts.Token);
    }
    catch (OperationCanceledException) { break; }
    catch (SocketException ex) { Console.WriteLine("socket: " + ex.Message); continue; }

    var text = Encoding.UTF8.GetString(packet.Buffer).Trim();
    Console.WriteLine($"got '{text}' from {packet.RemoteEndPoint}");
    if (text != "GOQK_DISCOVER") continue;

    var ip = packet.RemoteEndPoint.Address.ToString();
    var json = "{"
        + "\"magic\":\"GOQK_SLAVE\""
        + ",\"role\":\"slave\""
        + ",\"app\":\"Go群控\""
        + ",\"name\":\"" + model + "\""
        + ",\"model\":\"" + model + "\""
        + ",\"android\":\"13\""
        + ",\"ip\":\"" + ip + "\""
        + ",\"connect\":1"
        + ",\"pair\":true"
        + "}";

    var bytes = Encoding.UTF8.GetBytes(json);
    await udp.SendAsync(bytes, bytes.Length, packet.RemoteEndPoint);
    Console.WriteLine($"replied to {packet.RemoteEndPoint}");
    Console.Out.Flush();
}

Console.WriteLine("fake slave exit");
