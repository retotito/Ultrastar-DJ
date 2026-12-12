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

    /// <summary>The library has checked this folder before (at least one file with a real stamp).</summary>
    public static bool IsKnown(IReadOnlyDictionary<string, FileStamp> known) => known.Values.Any(s => s.Size >= 0);

    /// <summary>
    /// When a song just read from its file counts as updated (the library's "Updated" column, Unix seconds). In a
    /// folder checked before, a new or changed file came in or was corrected now (a copied-in file keeps an old change
    /// time). On a folder's first check, or for a file never stamped (a library from before), the file's own change
    /// time: a newly added folder sorts by its files' dates instead of all "today".
    /// </summary>
    public static long UpdatedUnixSec(FileStamp onDisk, FileStamp? was, bool folderKnown, long nowUnixSec)
        => folderKnown && was is not { Size: < 0 }
            ? nowUnixSec
            : Math.Min(nowUnixSec, (onDisk.LastWriteTicks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerSecond);

    /// <summary>UTC ticks of a Unix time (tests, and stamps built from one).</summary>
    public static long Ticks(long unixSec) => DateTime.UnixEpoch.Ticks + unixSec * TimeSpan.TicksPerSecond;
}
