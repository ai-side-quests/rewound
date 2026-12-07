using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Rewound.Device;

/// <summary>
/// Minimal Apple property list support: XML read/write and binary read.
/// Values map to: Dictionary&lt;string, object&gt;, List&lt;object&gt;, string, long, double, bool, byte[], DateTime.
/// </summary>
public static class Plist
{
    static readonly DateTime AppleEpoch = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static object Parse(byte[] data)
    {
        if (data.Length >= 8 && Encoding.ASCII.GetString(data, 0, 8) == "bplist00")
            return new BinaryReader(data).ReadTop();
        return ParseXml(data);
    }

    public static Dictionary<string, object> ParseDict(byte[] data) =>
        Parse(data) as Dictionary<string, object>
        ?? throw new InvalidDataException("Property list is not a dictionary.");

    // ------------------------------------------------------------------ XML write

    public static byte[] ToXml(object value)
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"), ToElement(value)));
        using var ms = new MemoryStream();
        using (var w = XmlWriter.Create(ms, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
            doc.Save(w);
        return ms.ToArray();
    }

    static XElement ToElement(object v) => v switch
    {
        string s => new XElement("string", s),
        bool b => new XElement(b ? "true" : "false"),
        int or long or uint or ulong or short or ushort or byte =>
            new XElement("integer", Convert.ToString(v, CultureInfo.InvariantCulture)),
        double or float => new XElement("real", Convert.ToDouble(v).ToString("R", CultureInfo.InvariantCulture)),
        byte[] bytes => new XElement("data", Convert.ToBase64String(bytes)),
        DateTime d => new XElement("date", d.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
        IDictionary<string, object> dict => new XElement("dict",
            dict.SelectMany(kv => new[] { new XElement("key", kv.Key), ToElement(kv.Value) })),
        IEnumerable<object> list => new XElement("array", list.Select(ToElement)),
        _ => throw new ArgumentException($"Can't write {v.GetType().Name} to a property list."),
    };

    // ------------------------------------------------------------------- XML read

    static object ParseXml(byte[] data)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new MemoryStream(data), settings);
        var root = XDocument.Load(reader).Root ?? throw new InvalidDataException("Empty property list.");
        var first = root.Name.LocalName == "plist" ? root.Elements().FirstOrDefault() : root;
        return first is null ? new Dictionary<string, object>() : FromElement(first);
    }

    static object FromElement(XElement e)
    {
        switch (e.Name.LocalName)
        {
            case "dict":
                var d = new Dictionary<string, object>();
                string? key = null;
                foreach (var c in e.Elements())
                {
                    if (c.Name.LocalName == "key") key = c.Value;
                    else if (key != null) { d[key] = FromElement(c); key = null; }
                }
                return d;
            case "array": return e.Elements().Select(FromElement).ToList();
            case "string": return e.Value;
            case "integer":
                return long.TryParse(e.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                    ? n
                    : unchecked((long)ulong.Parse(e.Value, CultureInfo.InvariantCulture));
            case "real": return double.Parse(e.Value, CultureInfo.InvariantCulture);
            case "true": return true;
            case "false": return false;
            case "data": return Convert.FromBase64String(string.Concat(e.Value.Where(ch => !char.IsWhiteSpace(ch))));
            case "date":
                return DateTime.Parse(e.Value, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            default: throw new InvalidDataException($"Unknown property list element <{e.Name.LocalName}>.");
        }
    }

    // ---------------------------------------------------------------- binary read

    sealed class BinaryReader(byte[] b)
    {
        int _offsetSize, _refSize;
        long[] _offsets = [];

        public object ReadTop()
        {
            var t = b.AsSpan(b.Length - 32);
            _offsetSize = t[6];
            _refSize = t[7];
            long count = (long)BinaryPrimitives.ReadUInt64BigEndian(t[8..]);
            long top = (long)BinaryPrimitives.ReadUInt64BigEndian(t[16..]);
            long tableAt = (long)BinaryPrimitives.ReadUInt64BigEndian(t[24..]);
            _offsets = new long[count];
            for (long i = 0; i < count; i++)
                _offsets[i] = ReadUInt((int)(tableAt + i * _offsetSize), _offsetSize);
            return ReadObject(top);
        }

        long ReadUInt(int at, int size)
        {
            long v = 0;
            for (int i = 0; i < size; i++) v = (v << 8) | b[at + i];
            return v;
        }

        (long count, int start) ReadCount(int at, int low)
        {
            if (low != 0xF) return (low, at + 1);
            int marker = b[at + 1];
            int size = 1 << (marker & 0xF);
            return (ReadUInt(at + 2, size), at + 2 + size);
        }

        object ReadObject(long index)
        {
            int at = (int)_offsets[index];
            int marker = b[at];
            int high = marker >> 4, low = marker & 0xF;
            switch (high)
            {
                case 0x0:
                    return low switch { 0x8 => false, 0x9 => true, _ => null! };
                case 0x1:
                {
                    int size = 1 << low;
                    if (size == 16) return BinaryPrimitives.ReadInt64BigEndian(b.AsSpan(at + 9)); // low 64 bits
                    // 1/2/4-byte ints are unsigned; 8-byte ints are signed, which the shift into a long gives us.
                    return ReadUInt(at + 1, size);
                }
                case 0x2:
                    return low == 2
                        ? BinaryPrimitives.ReadSingleBigEndian(b.AsSpan(at + 1))
                        : BinaryPrimitives.ReadDoubleBigEndian(b.AsSpan(at + 1));
                case 0x3:
                    return AppleEpoch.AddSeconds(BinaryPrimitives.ReadDoubleBigEndian(b.AsSpan(at + 1)));
                case 0x4:
                {
                    var (n, s) = ReadCount(at, low);
                    return b.AsSpan(s, (int)n).ToArray();
                }
                case 0x5:
                {
                    var (n, s) = ReadCount(at, low);
                    return Encoding.ASCII.GetString(b, s, (int)n);
                }
                case 0x6:
                {
                    var (n, s) = ReadCount(at, low);
                    return Encoding.BigEndianUnicode.GetString(b, s, (int)n * 2);
                }
                case 0x7:
                {
                    var (n, s) = ReadCount(at, low);
                    return Encoding.UTF8.GetString(b, s, (int)n);
                }
                case 0x8:
                    return ReadUInt(at + 1, low + 1);
                case 0xA:
                {
                    var (n, s) = ReadCount(at, low);
                    var list = new List<object>((int)n);
                    for (int i = 0; i < n; i++) list.Add(ReadObject(ReadUInt(s + i * _refSize, _refSize)));
                    return list;
                }
                case 0xD:
                {
                    var (n, s) = ReadCount(at, low);
                    var dict = new Dictionary<string, object>((int)n);
                    for (int i = 0; i < n; i++)
                    {
                        var k = ReadObject(ReadUInt(s + i * _refSize, _refSize));
                        var v = ReadObject(ReadUInt(s + (int)(n + i) * _refSize, _refSize));
                        dict[Convert.ToString(k, CultureInfo.InvariantCulture) ?? ""] = v;
                    }
                    return dict;
                }
                default:
                    throw new InvalidDataException($"Unsupported binary plist object 0x{marker:X2}.");
            }
        }
    }
}
