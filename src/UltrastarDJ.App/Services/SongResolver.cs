using UltrastarDJ.Core.Abstractions;
using UltrastarDJ.Core.Songs;
using UltrastarDJ.Infrastructure.Library;
using UltrastarDJ.App.Localization;

namespace UltrastarDJ.App.Services;

/// <summary>
/// Turns a library row into a playable <see cref="Song"/>: USDB rows get their txt (network/cache) and
/// YouTube id, local songs are read again from their file (headers and notes), every song is validated. Throws <see cref="SongLoadException"/>.
/// </summary>
public sealed class SongResolver(UsdbService usdb, LibraryService library)
{
    private readonly SongValidator _validator = new(new FileSystemExistence());

    public async Task<Song> ResolveAsync(Song song, CancellationToken ct = default)
    {
        // Unplugged drive: say so, instead of "audio file not found" (and never mark the song as broken).
        if (song.UsdbId is null && !library.IsReachableNow(song.SourceId))
        {
            throw new SongLoadException(SourceAvailability.NotConnected(library.SourceLabel(song.SourceId)));
        }

        if (song.UsdbId is { } usdbId)
        {
            song = await ResolveUsdbAsync(song, usdbId, ct).ConfigureAwait(false);
        }
        else if (song.TxtPath is not null)
        {
            song = await Task.Run(() => LoadLocal(song), ct).ConfigureAwait(false);
        }

        SongValidationResult v = _validator.Validate(song);
        if (!v.IsValid)
        {
            throw new SongLoadException(string.Join("\n", v.Errors.Select(e => e.Message)), songProblem: true);
        }

        if (v.Song.Notes is null || v.Song.Notes.Count == 0)
        {
            throw new SongLoadException(L.T("load.no_notes"), songProblem: true);
        }

        return v.Song;
    }

    // The whole file again, not only its notes: the library row may be older than an edit (GAP, BPM, media files).
    // A file that is gone is no broken song — the folder changed; a rescan tidies the library.
    private static Song LoadLocal(Song row)
    {
        Song? fresh;
        try
        {
            fresh = SongFileLoader.LoadFresh(row);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SongLoadException(L.T("load.txt_missing"), ex.Message);
        }

        return fresh ?? throw new SongLoadException(L.T("load.no_notes"), songProblem: true);
    }

    private async Task<Song> ResolveUsdbAsync(Song song, int usdbId, CancellationToken ct)
    {
        string txt;
        try
        {
            txt = await usdb.GetSongTxtAsync(usdbId, song.UsdbMtime, ct).ConfigureAwait(false);
        }
        catch (UsdbException ex)
        {
            throw new SongLoadException(ex.Message);
        }
        catch (IOException ex)
        {
            throw new SongLoadException(L.F("load.cannot_cache", ex.Message));
        }

        SongHeader h = UltraStarParser.ParseHeader(txt);
        if (h.YouTubeId is null)
        {
            throw new SongLoadException(L.T("load.no_youtube"), songProblem: true);
        }

        return song with
        {
            Bpm = h.Bpm ?? 0,
            GapMs = h.GapMs ?? 0,
            YouTubeId = h.YouTubeId,
            VideoGapSec = h.VideoGapSec,
            StartSec = h.StartSec,
            EndMs = h.EndMs,
            Voice1 = h.Voice1,
            Voice2 = h.Voice2,
            Notes = UltraStarParser.ParseNotes(txt),
        };
    }
}
