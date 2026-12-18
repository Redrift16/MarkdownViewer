using System.Text.Json;

namespace MarkdownViewer.Core;

// Section, Block and Item are fingerprints. No document text is written to the history file.
public sealed record ReadingMark(string Edge, uint Section = 0, uint Block = 0, int Index = 0,
    int Row = -1, uint Item = 0, double Offset = 0, double Ratio = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => Edge is "start" or "end" or "block" &&
        Index >= 0 && Row >= -1 && Ratio is >= 0 and <= 1 && Math.Abs(Offset) <= 10_000_000;
}

public sealed record RecentFile(string Path, ReadingMark Mark);

public sealed class ReadingHistory(string file)
{
    public const int Capacity = 12;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    public IReadOnlyList<RecentFile> Read()
    {
        try
        {
            var list = JsonSerializer.Deserialize<RecentFile[]>(File.ReadAllText(file), Json) ?? [];
            return list.Where(r => r is { Path.Length: > 0, Mark.Valid: true } &&
                    Path.IsPathFullyQualified(r.Path) && LocalDocument.IsMarkdown(r.Path))
                .DistinctBy(r => r.Path, Paths).Take(Capacity).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public ReadingMark? Find(string path) => Read().FirstOrDefault(r => Paths.Equals(r.Path, path))?.Mark;

    private FileStream Lock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    public void Clear()
    {
        using var gate = Lock();
        File.Delete(file);
    }

    public void Remember(string path, ReadingMark mark)
    {
        if (!mark.Valid) return;
        // Multiple EXE instances may be reading different documents. Merge against the current list.
        using var gate = Lock();
        var updated = Read().Where(r => !Paths.Equals(r.Path, path))
            .Prepend(new RecentFile(path, mark)).Take(Capacity);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(updated, Json));
        File.Move(temp, file, overwrite: true);
    }
}
