using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Rewound.Core.Diagnostics;

/// <summary>
/// Spots the setup that makes iTunes take about 5 minutes to open (NOTES §6): "Sync with this iPhone over Wi-Fi"
/// is on for a device, so at every start iTunes tries to wake it through Bonjour, and no Bonjour service is
/// installed, so it waits until that times out. Only reads iTunes' preferences file and the registry.
/// </summary>
public static class WifiSyncCheck
{
    const string PrefsName = "com.apple.iTunes.plist";
    const string TokensKey = "MobileDeviceWakeupTokens";

    /// <summary>Screenshot mode only: report the problem whatever this PC's setup is.</summary>
    public static bool Pretend { get; set; }

    /// <summary>How many devices have Wi-Fi sync on while Bonjour is missing; 0 when iTunes should open normally.</summary>
    public static int SlowStartDevices()
    {
        if (Pretend) return 1;
        if (BonjourInstalled()) return 0;
        int devices = 0;
        foreach (var path in PrefsFiles())
        {
            try { devices = Math.Max(devices, WifiSyncDevices(File.ReadAllBytes(path))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                AppLog.Error($"Couldn't read iTunes' preferences at {path}.", e);
            }
        }
        return devices;
    }

    /// <summary>iTunes' preferences: the Microsoft Store version's (in its package folder), then the desktop version's.</summary>
    public static IEnumerable<string> PrefsFiles()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string packages = Path.Combine(local, "Packages");
        if (Directory.Exists(packages))
            foreach (var dir in Directory.EnumerateDirectories(packages, "AppleInc.iTunes_*"))
            {
                string path = Path.Combine(dir, "LocalCache", "Roaming", "Apple Computer", "Preferences", PrefsName);
                if (File.Exists(path)) yield return path;
            }
        string roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Apple Computer", "Preferences", PrefsName);
        if (File.Exists(roaming)) yield return roaming;
    }

    /// <summary>Apple's Bonjour service (from its own installer, or the desktop iTunes installer).</summary>
    public static bool BonjourInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Bonjour Service");
            return key != null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>The devices iTunes would wake for Wi-Fi sync: the entries of its wakeup tokens. Binary or XML plist.</summary>
    public static int WifiSyncDevices(byte[] plist)
    {
        if (plist.Length >= 8 && Encoding.ASCII.GetString(plist, 0, 8) == "bplist00")
            return BinaryPlist.DictCount(plist, TokensKey);
        try
        {
            // Apple's XML plists start with a DOCTYPE: skip it rather than fetch or parse the DTD.
            using var reader = System.Xml.XmlReader.Create(new MemoryStream(plist),
                new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null });
            var dict = XDocument.Load(reader).Root?.Element("dict");
            var key = dict?.Elements("key").FirstOrDefault(k => k.Value == TokensKey);
            return key?.ElementsAfterSelf().FirstOrDefault() is { Name.LocalName: "dict" } tokens ? tokens.Elements("key").Count() : 0;
        }
        catch (System.Xml.XmlException e) { throw new InvalidDataException("Not a plist.", e); }
    }
}

/// <summary>
/// Just enough of Apple's binary plist format (bplist00) to look up a top-level key: strings, dictionaries and
/// object references. Bad data throws InvalidDataException.
/// </summary>
static class BinaryPlist
{
    /// <summary>How many entries the dictionary under the top-level <paramref name="key"/> has; 0 when it's absent or not a dictionary.</summary>
    public static int DictCount(byte[] data, string key)
    {
        try
        {
            var p = new Reader(data);
            var top = p.Dict(p.Top);
            if (top is null) return 0;
            foreach (var (k, v) in top)
                if (p.String(k) == key) return p.Dict(v)?.Count ?? 0;
            return 0;
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Damaged binary plist.", e);
        }
    }

    sealed class Reader
    {
        readonly byte[] _d;
        readonly int _offsetSize, _refSize;
        readonly long _count, _table;
        public long Top { get; }

        public Reader(byte[] d)
        {
            if (d.Length < 40) throw new InvalidDataException("Too short for a binary plist.");
            _d = d;
            int t = d.Length - 32;
            _offsetSize = d[t + 6];
            _refSize = d[t + 7];
            _count = (long)UInt(t + 8, 8);
            Top = (long)UInt(t + 16, 8);
            _table = (long)UInt(t + 24, 8);
            if (_offsetSize is < 1 or > 8 || _refSize is < 1 or > 8 || Top >= _count || _table + _count * _offsetSize > t)
                throw new InvalidDataException("Bad binary plist trailer.");
        }

        ulong UInt(long at, int size)
        {
            ulong v = 0;
            for (int i = 0; i < size; i++) v = (v << 8) | _d[checked((int)(at + i))];
            return v;
        }

        int Offset(long obj)
        {
            if (obj < 0 || obj >= _count) throw new InvalidDataException("Bad object reference.");
            return checked((int)UInt(_table + obj * _offsetSize, _offsetSize));
        }

        /// <summary>An object's marker, and its length (with the long form, a following integer).</summary>
        (int Type, int Length, int Start) Head(long obj)
        {
            int at = Offset(obj);
            int marker = _d[at];
            int length = marker & 0xF;
            int start = at + 1;
            if (length == 0xF)
            {
                int intMarker = _d[start];
                if (intMarker >> 4 != 0x1) throw new InvalidDataException("Bad length.");
                int size = 1 << (intMarker & 0xF);
                length = checked((int)UInt(start + 1, size));
                start += 1 + size;
            }
            return (marker >> 4, length, start);
        }

        public List<(long Key, long Value)>? Dict(long obj)
        {
            var (type, n, start) = Head(obj);
            if (type != 0xD) return null;
            var list = new List<(long, long)>(n);
            for (int i = 0; i < n; i++)
                list.Add(((long)UInt(start + (long)i * _refSize, _refSize), (long)UInt(start + (long)(n + i) * _refSize, _refSize)));
            return list;
        }

        public string? String(long obj)
        {
            var (type, n, start) = Head(obj);
            return type switch
            {
                0x5 => Encoding.ASCII.GetString(_d, start, n),
                0x6 => Encoding.BigEndianUnicode.GetString(_d, start, n * 2),
                0x7 => Encoding.UTF8.GetString(_d, start, n),
                _ => null,
            };
        }
    }
}
