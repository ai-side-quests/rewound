using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rewound.Core.Health;

public enum HealthIssueKind
{
    /// <summary>iTunes lists the song, but its file is gone (iTunes shows "!").</summary>
    MissingFile,
    /// <summary>A purchase iTunes knows about but hasn't downloaded.</summary>
    CloudOnly,
    /// <summary>An MP3 with junk before its audio that players read as a bogus frame.</summary>
    DamagedMp3,
    /// <summary>A song on the phone with no file behind it (often a store item that was delisted).</summary>
    PhoneCantPlay,
    /// <summary>No artist or genre, or a title or artist that looks like a file name or web address.</summary>
    MissingDetails,
}

/// <summary>One problem with one song.</summary>
public sealed record HealthIssue
{
    public required HealthIssueKind Kind { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public int Plays { get; init; }
    public string? ITunesPid { get; init; }
    public string? PhonePid { get; init; }
    /// <summary>The file on this PC, when there is (or was) one.</summary>
    public string? Path { get; init; }
    /// <summary>What's wrong, in a sentence.</summary>
    public string Detail { get; init; } = "";
    /// <summary>Damaged MP3s: the junk's size.</summary>
    public long? JunkBytes { get; init; }
}

/// <summary>The result of one library health scan (SPEC §10). Saved as health.json in the data folder.</summary>
public sealed record HealthReport
{
    public const string FileName = "health.json";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public DateTimeOffset ScannedAt { get; init; }
    /// <summary>Where iTunes was read from, for the person reading the report.</summary>
    public string? ITunesSource { get; init; }
    public int ITunesSongs { get; init; }
    /// <summary>When the phone's database was copied (the latest pull), or null if no phone was read.</summary>
    public DateTimeOffset? PhonePulledAt { get; init; }
    public int PhoneSongs { get; init; }
    /// <summary>MP3 files that were opened and checked.</summary>
    public int Mp3sChecked { get; init; }
    public IReadOnlyList<HealthIssue> Issues { get; init; } = [];

    public int Count(HealthIssueKind kind) => Issues.Count(i => i.Kind == kind);
    public IEnumerable<HealthIssue> Of(HealthIssueKind kind) => Issues.Where(i => i.Kind == kind);

    /// <summary>The report without the given files' issues of one kind (after they were repaired).</summary>
    public HealthReport Without(HealthIssueKind kind, IEnumerable<string> paths)
    {
        var gone = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return this with { Issues = Issues.Where(i => i.Kind != kind || i.Path is null || !gone.Contains(i.Path)).ToList() };
    }

    public void Save(string dataFolder)
    {
        Directory.CreateDirectory(dataFolder);
        string path = System.IO.Path.Combine(dataFolder, FileName), temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The last saved scan, or null if there's none (or it can't be read).</summary>
    public static HealthReport? Load(string dataFolder)
    {
        string path = System.IO.Path.Combine(dataFolder, FileName);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<HealthReport>(File.ReadAllText(path), Json) : null; }
        catch (JsonException) { return null; }
    }
}
