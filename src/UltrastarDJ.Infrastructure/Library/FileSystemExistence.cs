using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.Infrastructure.Library;

/// <summary>Real file system for the validator.</summary>
public sealed class FileSystemExistence : IFileExistence
{
    public bool Exists(string path) => File.Exists(path);

    public string? ReadText(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// Reads a local song's txt again, whole: the file is the truth (it may have been edited since the library row was
/// written). Throws <see cref="IOException"/> / <see cref="UnauthorizedAccessException"/> when it cannot be read.
/// </summary>
public static class SongFileLoader
{
    /// <summary>Null when the file is no song any more (no title or artist).</summary>
    public static Song? LoadFresh(Song row)
        => row.TxtPath is null ? row : UltraStarParser.Reload(row, File.ReadAllText(row.TxtPath));

    /// <summary>The file's last change, to notice an edit later; null when it cannot be read.</summary>
    public static DateTime? LastWriteUtc(Song song)
        => song.TxtPath is { } p && File.Exists(p) ? File.GetLastWriteTimeUtc(p) : null;
}
