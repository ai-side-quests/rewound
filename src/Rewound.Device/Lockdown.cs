using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Rewound.Device;

/// <summary>The trust relationship iTunes set up with a phone ("Trust This Computer").</summary>
public sealed class PairRecord
{
    public required string HostId { get; init; }
    public required string SystemBuid { get; init; }
    public required byte[] HostCertificatePem { get; init; }
    public required byte[] HostPrivateKeyPem { get; init; }

    public static PairRecord Parse(byte[] data)
    {
        var d = Plist.ParseDict(data);
        return new PairRecord
        {
            HostId = d.GetValueOrDefault("HostID") as string ?? throw Missing("HostID"),
            SystemBuid = d.GetValueOrDefault("SystemBUID") as string ?? throw Missing("SystemBUID"),
            HostCertificatePem = d.GetValueOrDefault("HostCertificate") as byte[] ?? throw Missing("HostCertificate"),
            HostPrivateKeyPem = d.GetValueOrDefault("HostPrivateKey") as byte[] ?? throw Missing("HostPrivateKey"),
        };
        static InvalidDataException Missing(string key) => new($"Pair record has no {key}.");
    }

    /// <summary>Client certificate for TLS. Re-imported via PKCS#12 because Windows TLS can't use ephemeral PEM keys.</summary>
    public X509Certificate2 ToClientCertificate()
    {
        using var pem = X509Certificate2.CreateFromPem(
            Encoding.ASCII.GetString(HostCertificatePem), Encoding.ASCII.GetString(HostPrivateKeyPem));
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
    }
}

/// <summary>
/// lockdownd (port 62078): device info and starting services. Only reads values and starts services;
/// it never pairs, so the phone is never asked to trust anything new.
/// </summary>
public sealed class LockdownClient : IDisposable
{
    const int LockdownPort = 62078;
    const string Label = "Rewound";

    readonly TcpClient _tcp;
    Stream _stream;
    PairRecord? _pair;

    LockdownClient(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    public static LockdownClient Connect(UsbmuxDevice device)
    {
        var client = new LockdownClient(Usbmux.Connect(device.DeviceId, LockdownPort));
        var type = client.Request(new() { ["Request"] = "QueryType" });
        if (type.GetValueOrDefault("Type") as string != "com.apple.mobile.lockdown")
        {
            client.Dispose();
            throw new IOException("The phone's lockdown service gave an unexpected answer.");
        }
        return client;
    }

    /// <summary>Starts an encrypted session with the existing pairing. Needed before reading most values or starting services.</summary>
    public void StartSession(PairRecord pair)
    {
        var reply = Request(new()
        {
            ["Request"] = "StartSession",
            ["HostID"] = pair.HostId,
            ["SystemBUID"] = pair.SystemBuid,
        });
        if (reply.GetValueOrDefault("Error") is string error)
            throw new IOException(error == "InvalidHostID"
                ? "This phone no longer trusts this PC. Unlock it, plug it in and tap Trust, then sync once in iTunes."
                : $"The phone refused the session ({error}).");
        _pair = pair;
        if (reply.GetValueOrDefault("EnableSessionSSL") is true)
            _stream = StartTls(_stream, pair);
    }

    public object? GetValue(string key, string? domain = null)
    {
        var request = new Dictionary<string, object> { ["Request"] = "GetValue", ["Key"] = key };
        if (domain != null) request["Domain"] = domain;
        return Request(request).GetValueOrDefault("Value");
    }

    /// <summary>Starts a service on the phone and returns a connected stream to it. The caller owns the stream.</summary>
    public Stream StartService(UsbmuxDevice device, string service)
    {
        var reply = Request(new() { ["Request"] = "StartService", ["Service"] = service });
        if (reply.GetValueOrDefault("Error") is string error)
            throw new IOException($"The phone wouldn't start {service} ({error}). Is it unlocked?");
        int port = Convert.ToInt32(reply.GetValueOrDefault("Port") ?? 0L);
        var tcp = Usbmux.Connect(device.DeviceId, port);
        Stream s = new OwningStream(tcp);
        if (reply.GetValueOrDefault("EnableServiceSSL") is true)
            s = StartTls(s, _pair ?? throw new InvalidOperationException("Start a session first."));
        return s;
    }

    Dictionary<string, object> Request(Dictionary<string, object> message)
    {
        message["Label"] = Label;
        var body = Plist.ToXml(message);
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)body.Length);
        _stream.Write(length);
        _stream.Write(body);
        _stream.Flush();

        _stream.ReadExactly(length);
        var reply = new byte[BinaryPrimitives.ReadUInt32BigEndian(length)];
        _stream.ReadExactly(reply);
        return Plist.ParseDict(reply);
    }

    static SslStream StartTls(Stream inner, PairRecord pair)
    {
        var cert = pair.ToClientCertificate();
        var ssl = new SslStream(inner, leaveInnerStreamOpen: false);
        ssl.AuthenticateAsClient(new SslClientAuthenticationOptions
        {
            TargetHost = "iPhone",
            ClientCertificates = [cert],
            LocalCertificateSelectionCallback = (_, _, _, _, _) => cert,
            // The phone's certificate is self-signed by the pairing's root; trust comes from the pairing itself.
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            EnabledSslProtocols = SslProtocols.None,
        });
        return ssl;
    }

    public void Dispose()
    {
        // Best effort, and quick: the phone may be gone already.
        try { _tcp.ReceiveTimeout = _tcp.SendTimeout = 2000; Request(new() { ["Request"] = "Goodbye" }); } catch { }
        _stream.Dispose();
        _tcp.Dispose();
    }

    /// <summary>A NetworkStream that also closes its TcpClient.</summary>
    sealed class OwningStream(TcpClient tcp) : Stream
    {
        readonly NetworkStream _s = tcp.GetStream();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _s.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _s.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => _s.Read(buffer);
        public override void Write(byte[] buffer, int offset, int count) => _s.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _s.Write(buffer);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { _s.Dispose(); tcp.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
