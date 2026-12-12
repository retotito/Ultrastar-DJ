using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.Core.Abstractions;

/// <summary>A place songs come from. <see cref="Path"/> is set for local folders.</summary>
public sealed record SongSource(string Id, SongSourceType Type, string Label, string? Path, bool Enabled = true)
{
    public static SongSource LocalFolder(string path)
        => new(Guid.NewGuid().ToString("N"), SongSourceType.LocalFolder, System.IO.Path.GetFileName(path.TrimEnd('/', '\\')), path);
}

public enum SongSourceType
{
    LocalFolder,
    Usdb,
}

/// <summary>Library persistence. Implementations are safe to call from any thread; queries return snapshots.</summary>
public interface ISongRepository
{
    /// <summary>The song files of a folder as last read (path → stamp), for the quick check (<see cref="FolderSync"/>).</summary>
    IReadOnlyDictionary<string, FileStamp> FileStamps(string sourceId);

    /// <summary>
    /// One quick check's result, in one transaction: the songs of <paramref name="readPaths"/> and
    /// <paramref name="removedPaths"/> leave, <paramref name="songs"/> (read from <paramref name="readPaths"/>) come in,
    /// and <paramref name="stamps"/> become the folder's remembered files (also those that are no song).
    /// </summary>
    void ApplyChanges(string sourceId, IReadOnlyList<string> readPaths, IReadOnlyList<Song> songs, IReadOnlyList<string> removedPaths,
        IReadOnlyDictionary<string, FileStamp> stamps);

    void RemoveSource(string sourceId);
    IReadOnlyList<Song> GetAll();
    int CountBySource(string sourceId);
}
