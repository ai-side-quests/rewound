namespace Rewound.Core.Health;

/// <summary>What a repair did, or would do in a dry run.</summary>
public sealed record Mp3RepairResult(string Path, long JunkBytes, long OldSize, long NewSize, bool Applied, string? BackupPath, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
/// Repairs a damaged MP3 (SPEC §10): cuts the junk between the ID3 tag and the real audio. The tag (with its artwork)
/// and the audio are copied byte for byte, with no re-encoding, and the file is replaced in place so iTunes keeps the
/// entry's play count and playlists. The original is kept next to it as a .bak.
///
/// The repaired copy is always written and checked first, in the same folder. A dry run stops there and deletes it;
/// only <c>apply</c> swaps it in.
/// </summary>
public static class Mp3Repair
{
    public const string TempSuffix = ".rewound-tmp";

    public static Mp3RepairResult Repair(string path, bool apply)
    {
        long oldSize = 0;
        Mp3RepairResult Fail(string why, long junk = 0) => new(path, junk, oldSize, oldSize, false, null, why);

        if (!File.Exists(path)) return Fail("The file isn't there any more.");
        oldSize = new FileInfo(path).Length;
        Mp3Inspection before;
        try { before = Mp3Inspector.Inspect(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail($"Couldn't read it: {e.Message}"); }
        if (!before.IsDamaged) return Fail("It isn't damaged (any more), so it was left alone.");

        string temp = path + TempSuffix;
        try
        {
            using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var dst = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                Copy(src, dst, before.DataStart);                  // the tag and its padding, as they are
                src.Position = before.StreamStart!.Value;          // skip the junk
                src.CopyTo(dst);                                   // the audio, and any tag at the end
            }

            long newSize = new FileInfo(temp).Length;
            var after = Mp3Inspector.Inspect(temp);
            if (newSize != oldSize - before.JunkBytes || after.JunkBytes != 0 || after.StreamFormat != before.StreamFormat
                || after.StreamStart != before.DataStart)
            {
                TryDelete(temp);
                return Fail("The repaired copy didn't check out, so the file was left alone.", before.JunkBytes);
            }
            if (!apply)
            {
                TryDelete(temp);
                return new(path, before.JunkBytes, oldSize, newSize, false, null, null);
            }

            string backup = BackupPath(path);
            File.Replace(temp, path, backup, ignoreMetadataErrors: true);
            return new(path, before.JunkBytes, oldSize, newSize, true, backup, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            return Fail(e is IOException && e.HResult == unchecked((int)0x80070020)
                ? "Another program has the file open (is iTunes playing it?). Try again after it stops."
                : $"Couldn't repair it: {e.Message}", before.JunkBytes);
        }
    }

    /// <summary><c>song.mp3.bak</c>, or <c>song.mp3.2.bak</c> and so on if that's taken.</summary>
    public static string BackupPath(string path)
    {
        string backup = path + ".bak";
        for (int n = 2; File.Exists(backup); n++) backup = $"{path}.{n}.bak";
        return backup;
    }

    static void Copy(Stream src, Stream dst, long count)
    {
        var buffer = new byte[81920];
        while (count > 0)
        {
            int n = src.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (n == 0) throw new EndOfStreamException();
            dst.Write(buffer, 0, n);
            count -= n;
        }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
