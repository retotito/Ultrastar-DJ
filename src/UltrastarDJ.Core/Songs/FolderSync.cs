namespace UltrastarDJ.Core.Songs;

/// <summary>A song file's size and last-write time (UTC ticks): what the quick check compares, without opening it.</summary>
public readonly record struct FileStamp(long Size, long LastWriteTicks);

/// <summary>
/// The quick folder check: from a listing of the folder's song files (path → stamp) and what the library remembers,
/// which files to read again — new, or a different size or change time — and which are gone. A folder of thousands of
/// songs with nothing changed costs only the listing.
/// </summary>
public static class FolderSync
{
    /// <summary>Files to read (sorted), files whose songs leave the library (sorted).</summary>
    public sealed record Plan(IReadOnlyList<string> ToRead, IReadOnlyList<string> Removed);

    public static Plan Compare(IReadOnlyDictionary<string, FileStamp> onDisk, IReadOnlyDictionary<string, FileStamp> known)
    {
        List<string> toRead = [.. onDisk.Where(f => !known.TryGetValue(f.Key, out FileStamp was) || was != f.Value).Select(f => f.Key)];
        List<string> removed = [.. known.Keys.Where(path => !onDisk.ContainsKey(path))];
        toRead.Sort(StringComparer.Ordinal);
        removed.Sort(StringComparer.Ordinal);
        return new Plan(toRead, removed);
    }
}
