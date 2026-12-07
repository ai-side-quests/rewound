namespace Rewound.Core.Diagnostics;

/// <summary>The app log, <c>logs\rewound.log</c> in the data folder (SPEC §12). Rotated at 1 MB, five files kept.</summary>
public static class AppLog
{
    const long MaxBytes = 1_000_000;
    const int Keep = 5;
    static readonly Lock Gate = new();

    public static string? FilePath { get; private set; }

    public static void Initialize(string dataFolder)
    {
        var dir = Directory.CreateDirectory(Path.Combine(dataFolder, "logs"));
        FilePath = Path.Combine(dir.FullName, "rewound.log");
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? e = null) => Write("ERROR", e is null ? message : $"{message}\n{e}");

    static void Write(string level, string message)
    {
        if (FilePath is null) return;
        lock (Gate)
        {
            try
            {
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes) Rotate();
                File.AppendAllText(FilePath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {level} {message}{Environment.NewLine}");
            }
            catch (IOException) { /* logging must never break the app */ }
        }
    }

    static void Rotate()
    {
        for (int i = Keep - 1; i >= 1; i--)
        {
            var from = $"{FilePath}.{i}";
            if (File.Exists(from)) File.Move(from, $"{FilePath}.{i + 1}", overwrite: true);
        }
        File.Move(FilePath!, $"{FilePath}.1", overwrite: true);
    }
}
