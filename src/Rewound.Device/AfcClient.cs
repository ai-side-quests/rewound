using System.Buffers.Binary;
using System.Text;

namespace Rewound.Device;

/// <summary>
/// Apple File Conduit (com.apple.afc): the phone's media file system. READ-ONLY by design:
/// this class only implements file info, folder listing, open-for-reading, read and close. There is no write path.
/// </summary>
public sealed class AfcClient(Stream stream) : IDisposable
{
    static readonly byte[] Magic = "CFA6LPAA"u8.ToArray();
    const int HeaderSize = 40;
    const int ChunkSize = 1 << 20;

    const ulong OpStatus = 0x01, OpData = 0x02, OpReadDirectory = 0x03, OpGetFileInfo = 0x0A,
                OpFileOpen = 0x0D, OpFileOpenResult = 0x0E, OpFileRead = 0x0F, OpFileClose = 0x14;
    const ulong ModeReadOnly = 1;
    const ulong ErrObjectNotFound = 8;

    ulong _packet;
    /// <summary>The connection failed, so there's no point in asking it for anything more.</summary>
    bool _dead;

    /// <summary>File attributes (st_size, st_mtime, ...), or null if the file doesn't exist.</summary>
    public Dictionary<string, string>? GetFileInfo(string path)
    {
        var (op, data) = Send(OpGetFileInfo, PathBytes(path));
        if (op == OpStatus)
        {
            ulong code = BinaryPrimitives.ReadUInt64LittleEndian(data);
            if (code == ErrObjectNotFound) return null;
            throw new IOException($"Couldn't read file info for {path} (AFC error {code}).");
        }
        var parts = Encoding.UTF8.GetString(data).Split('\0');
        var info = new Dictionary<string, string>();
        for (int i = 0; i + 1 < parts.Length; i += 2) info[parts[i]] = parts[i + 1];
        return info;
    }

    /// <summary>The names in a folder (without "." and ".."), or null if it doesn't exist.</summary>
    public List<string>? ReadDirectory(string path)
    {
        var (op, data) = Send(OpReadDirectory, PathBytes(path));
        if (op == OpStatus)
        {
            ulong code = BinaryPrimitives.ReadUInt64LittleEndian(data);
            if (code == ErrObjectNotFound) return null;
            throw new IOException($"Couldn't list {path} (AFC error {code}).");
        }
        return Encoding.UTF8.GetString(data).Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(n => n is not ("." or "..")).ToList();
    }

    /// <summary>Reads a whole file into memory, or returns null if it doesn't exist.</summary>
    public byte[]? ReadFile(string path)
    {
        var open = new byte[8 + Encoding.UTF8.GetByteCount(path) + 1];
        BinaryPrimitives.WriteUInt64LittleEndian(open, ModeReadOnly);
        PathBytes(path).CopyTo(open, 8);
        var (op, data) = Send(OpFileOpen, open);
        if (op == OpStatus)
        {
            ulong code = BinaryPrimitives.ReadUInt64LittleEndian(data);
            if (code == ErrObjectNotFound) return null;
            throw new IOException($"Couldn't open {path} on the phone (AFC error {code}).");
        }
        if (op != OpFileOpenResult) throw new IOException($"Unexpected AFC reply 0x{op:X} opening {path}.");
        ulong handle = BinaryPrimitives.ReadUInt64LittleEndian(data);

        try
        {
            using var result = new MemoryStream();
            var read = new byte[16];
            BinaryPrimitives.WriteUInt64LittleEndian(read, handle);
            BinaryPrimitives.WriteUInt64LittleEndian(read.AsSpan(8), ChunkSize);
            while (true)
            {
                (op, data) = Send(OpFileRead, read);
                if (op == OpStatus)
                {
                    ulong code = BinaryPrimitives.ReadUInt64LittleEndian(data);
                    if (code != 0) throw new IOException($"Reading {path} failed (AFC error {code}).");
                    break;
                }
                if (op != OpData) throw new IOException($"Unexpected AFC reply 0x{op:X} reading {path}.");
                if (data.Length == 0) break;
                result.Write(data);
                if (data.Length < ChunkSize) break;
            }
            return result.ToArray();
        }
        finally
        {
            var close = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(close, handle);
            if (!_dead) try { Send(OpFileClose, close); } catch { /* best effort */ }
        }
    }

    static byte[] PathBytes(string path)
    {
        var b = new byte[Encoding.UTF8.GetByteCount(path) + 1];
        Encoding.UTF8.GetBytes(path, b);
        return b;
    }

    (ulong op, byte[] data) Send(ulong operation, byte[] payload)
    {
        var header = new byte[HeaderSize];
        Magic.CopyTo(header, 0);
        ulong total = (ulong)(HeaderSize + payload.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), total);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), total);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24), _packet++);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(32), operation);
        bool done = false;
        try
        {
            var answer = Exchange(header, payload);
            done = true;
            return answer;
        }
        finally { _dead |= !done; }
    }

    (ulong op, byte[] data) Exchange(byte[] header, byte[] payload)
    {
        stream.Write(header);
        stream.Write(payload);
        stream.Flush();

        stream.ReadExactly(header);
        if (!header.AsSpan(0, 8).SequenceEqual(Magic)) throw new IOException("Bad reply from the phone's file service.");
        ulong entire = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8));
        ulong op = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(32));
        var data = new byte[entire - HeaderSize];
        stream.ReadExactly(data);
        return (op, data);
    }

    public void Dispose() => stream.Dispose();
}
