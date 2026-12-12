using Microsoft.Extensions.Logging;
using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.Infrastructure.Library;

/// <summary>
/// The quick folder check: lists every <c>.txt</c> under a folder (recursively) with its size and change time, and reads
/// only the files that are new or changed since the library last saw them (<see cref="FolderSync"/>). A folder of
/// thousands of songs with nothing changed costs only the listing — no file is opened.
/// </summary>
public sealed class LocalFolderScanner(ILogger<LocalFolderScanner> log)
{
    /// <summary>Files to read in this check, and songs read so far.</summary>
    public sealed record Progress(int Found, int Parsed);

    /// <summary>
    /// What changed: the files read (<see cref="Songs"/> are the songs among them), the files gone, and every song file
    /// now in the folder with its stamp (to remember for the next check).
    /// </summary>
    public sealed record Changes(IReadOnlyList<string> ReadPaths, IReadOnlyList<Song> Songs, IReadOnlyList<string> RemovedPaths,
        IReadOnlyDictionary<string, FileStamp> Stamps)
    {
        public bool IsEmpty => ReadPaths.Count == 0 && RemovedPaths.Count == 0;
    }

    /// <summary>Null when the folder is not there (an unplugged drive): its songs stay as they were.</summary>
    public async Task<Changes?> CheckAsync(string sourceId, string folder, IReadOnlyDictionary<string, FileStamp> known,
        IProgress<Progress>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder))
        {
            log.LogWarning("Source folder missing: {Folder}", folder);
            return null;
        }

        return await Task.Run(() =>
        {
            Dictionary<string, FileStamp> onDisk = new(StringComparer.Ordinal);
            EnumerationOptions opts = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*.txt", opts))
            {
                ct.ThrowIfCancellationRequested();
                onDisk[file.FullName] = new FileStamp(file.Length, file.LastWriteTimeUtc.Ticks);
            }

            FolderSync.Plan plan = FolderSync.Compare(onDisk, known);
            bool folderKnown = FolderSync.IsKnown(known);
            long nowUnixSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            List<Song> songs = [];
            int read = 0;
            progress?.Report(new Progress(plan.ToRead.Count, 0));
            foreach (string txt in plan.ToRead)
            {
                ct.ThrowIfCancellationRequested();
                read++;
                try
                {
                    if (UltraStarParser.ParseSong(txt, sourceId, File.ReadAllText(txt)) is { } song)
                    {
                        FileStamp? was = known.TryGetValue(txt, out FileStamp k) ? k : null;
                        songs.Add(song with { UpdatedUnixSec = FolderSync.UpdatedUnixSec(onDisk[txt], was, folderKnown, nowUnixSec) });
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Not remembered: the next check tries it again.
                    onDisk.Remove(txt);
                    log.LogDebug(ex, "Skipping unreadable {File}", txt);
                }

                if (read % 50 == 0)
                {
                    progress?.Report(new Progress(plan.ToRead.Count, songs.Count));
                }
            }

            progress?.Report(new Progress(plan.ToRead.Count, songs.Count));
            log.LogInformation("Checked {Folder}: {Files} txt files, {Read} read ({Songs} songs), {Removed} gone",
                folder, onDisk.Count, plan.ToRead.Count, songs.Count, plan.Removed.Count);
            return new Changes(plan.ToRead, songs, plan.Removed, onDisk);
        }, ct).ConfigureAwait(false);
    }
}
