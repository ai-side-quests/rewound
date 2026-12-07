using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Rewound.Core.Diagnostics;

/// <summary>
/// "Create diagnostic file" (SPEC §12): the phone database's layout, row counts and media_type mix, plus versions and the
/// app log. No song names, playlist names or other personal data: only table and column names and numbers.
/// </summary>
public static class Diagnostic
{
    public static string Create(string outputZip, string? pullFolder, string? logFile, string appVersion)
    {
        using var zip = ZipFile.Open(outputZip, ZipArchiveMode.Create);
        var info = new StringBuilder()
            .AppendLine($"Rewound {appVersion}")
            .AppendLine($"Windows {Environment.OSVersion.Version}, .NET {Environment.Version}")
            .AppendLine($"Created {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}");
        Add(zip, "versions.txt", info.ToString());

        if (pullFolder != null && File.Exists(Path.Combine(pullFolder, "MediaLibrary.sqlitedb")))
            Add(zip, "phone-database-layout.txt", Layout(pullFolder));

        if (logFile != null && File.Exists(logFile))
        {
            using var fs = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            Add(zip, "rewound.log", reader.ReadToEnd());
        }
        return outputZip;
    }

    /// <summary>Table names, column names and row counts of a pulled phone database, and the media_type distribution.</summary>
    public static string Layout(string pullFolder)
    {
        var scratch = Directory.CreateTempSubdirectory("rewound-diag-");
        try
        {
            foreach (var f in Directory.GetFiles(pullFolder, "MediaLibrary.sqlitedb*"))
                File.Copy(f, Path.Combine(scratch.FullName, Path.GetFileName(f)));
            using var conn = new SqliteConnection($"Data Source={Path.Combine(scratch.FullName, "MediaLibrary.sqlitedb")};Pooling=False");
            conn.Open();
            var sb = new StringBuilder();
            var tables = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name";
                using var r = cmd.ExecuteReader();
                while (r.Read()) tables.Add(r.GetString(0));
            }
            foreach (var t in tables)
            {
                var q = t.Replace("\"", "\"\"");
                using var count = conn.CreateCommand();
                count.CommandText = $"SELECT COUNT(*) FROM \"{q}\"";
                long rows = (long)count.ExecuteScalar()!;
                using var cols = conn.CreateCommand();
                cols.CommandText = $"PRAGMA table_info(\"{q}\")";
                var names = new List<string>();
                using (var r = cols.ExecuteReader()) while (r.Read()) names.Add(r.GetString(1));
                sb.AppendLine($"{t} ({rows:N0} rows): {string.Join(", ", names)}");
            }
            if (tables.Contains("item"))
            {
                using var mt = conn.CreateCommand();
                mt.CommandText = "SELECT media_type, COUNT(*) FROM item GROUP BY media_type ORDER BY media_type";
                try
                {
                    using var r = mt.ExecuteReader();
                    sb.AppendLine().Append("media_type counts:");
                    while (r.Read()) sb.Append($" {r.GetValue(0)}={r.GetInt64(1)}");
                    sb.AppendLine();
                }
                catch (SqliteException) { sb.AppendLine("media_type: (no such column)"); }
            }
            return sb.ToString();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { scratch.Delete(true); } catch (IOException) { }
        }
    }

    static void Add(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(text);
    }
}
