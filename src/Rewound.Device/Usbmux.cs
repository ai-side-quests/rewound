using System.Buffers.Binary;
using System.Net.Sockets;

namespace Rewound.Device;

/// <summary>An iPhone that Apple Mobile Device Service can currently see.</summary>
public sealed record UsbmuxDevice(long DeviceId, string Udid, string ConnectionType);

/// <summary>
/// Talks to usbmuxd, the multiplexer in Apple Mobile Device Service (installed with iTunes).
/// On Windows it listens on 127.0.0.1:27015.
/// </summary>
public static class Usbmux
{
    const int ServicePort = 27015;
    const int PlistVersion = 1, PlistMessage = 8;
    /// <summary>A phone that falls asleep on Wi-Fi stops answering without closing the connection: give up after this.</summary>
    const int TimeoutMs = 20_000;
    static int _tag;

    public static List<UsbmuxDevice> ListDevices()
    {
        using var client = Open();
        var reply = Request(client.GetStream(), new() { ["MessageType"] = "ListDevices" });
        var list = new List<UsbmuxDevice>();
        if (reply.GetValueOrDefault("DeviceList") is not List<object> devices) return list;
        foreach (var d in devices.OfType<Dictionary<string, object>>())
        {
            if (d.GetValueOrDefault("Properties") is not Dictionary<string, object> p) continue;
            list.Add(new UsbmuxDevice(
                Convert.ToInt64(p.GetValueOrDefault("DeviceID") ?? d.GetValueOrDefault("DeviceID") ?? 0L),
                p.GetValueOrDefault("SerialNumber") as string ?? "",
                p.GetValueOrDefault("ConnectionType") as string ?? "USB"));
        }
        return list;
    }

    /// <summary>The pairing iTunes made with this phone (host certificate and key). Null if it has never been trusted.</summary>
    public static byte[]? ReadPairRecord(string udid)
    {
        using var client = Open();
        var reply = Request(client.GetStream(), new() { ["MessageType"] = "ReadPairRecord", ["PairRecordID"] = udid });
        return reply.GetValueOrDefault("PairRecordData") as byte[];
    }

    /// <summary>Opens a raw byte tunnel to a TCP port on the phone. The caller owns the returned client.</summary>
    public static TcpClient Connect(long deviceId, int port)
    {
        var client = Open();
        try
        {
            ushort networkOrder = BinaryPrimitives.ReverseEndianness((ushort)port);
            var reply = Request(client.GetStream(), new()
            {
                ["MessageType"] = "Connect",
                ["DeviceID"] = deviceId,
                ["PortNumber"] = (long)networkOrder,
            });
            long result = Convert.ToInt64(reply.GetValueOrDefault("Number") ?? -1L);
            if (result != 0)
                throw new IOException($"The phone refused a connection on port {port} (usbmux result {result}).");
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    static TcpClient Open()
    {
        try
        {
            return new TcpClient("127.0.0.1", ServicePort) { NoDelay = true, ReceiveTimeout = TimeoutMs, SendTimeout = TimeoutMs };
        }
        catch (SocketException e)
        {
            throw new IOException(
                "Can't reach Apple Mobile Device Service. Is iTunes installed, and is the service running?", e);
        }
    }

    static Dictionary<string, object> Request(NetworkStream s, Dictionary<string, object> message)
    {
        message.TryAdd("ClientVersionString", "Rewound");
        message.TryAdd("ProgName", "Rewound");
        message.TryAdd("kLibUSBMuxVersion", 3L);
        var body = Plist.ToXml(message);
        int tag = Interlocked.Increment(ref _tag);

        var header = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), (uint)(16 + body.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), PlistVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), PlistMessage);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)tag);
        s.Write(header);
        s.Write(body);

        s.ReadExactly(header);
        int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(header);
        var reply = new byte[length - 16];
        s.ReadExactly(reply);
        return Plist.ParseDict(reply);
    }
}
