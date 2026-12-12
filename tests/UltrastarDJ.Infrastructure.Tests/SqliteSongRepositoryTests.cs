using Microsoft.Extensions.Logging.Abstractions;
using UltrastarDJ.Core.Songs;
using UltrastarDJ.Infrastructure.Library;

namespace UltrastarDJ.Infrastructure.Tests;

public sealed class SqliteSongRepositoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "usdj-tests", Guid.NewGuid().ToString("N"));

    public SqliteSongRepositoryTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static Song Song(string id, string source = "s1") => new()
    {
        Id = id, SourceId = source, Title = "Title " + id, Artist = "Artist", Bpm = 300.5, GapMs = 16528,
        Year = 1999, Language = "English", TxtPath = "/x/" + id + ".txt", AudioPath = "/x/a.mp3", YouTubeId = "dQw4w9WgXcQ", VideoGapSec = 19.5, EndMs = 120000,
        IsDuet = true, UpdatedUnixSec = 1_700_000_000,
    };

    private static Dictionary<string, FileStamp> Stamps(params Song[] songs)
        => songs.ToDictionary(s => s.TxtPath!, _ => new FileStamp(10, 20), StringComparer.Ordinal);

    private static void Add(SqliteSongRepository repo, string source, params Song[] songs)
        => repo.ApplyChanges(source, songs.Select(s => s.TxtPath!).ToList(), songs, [], Stamps(songs));

    [Fact]
    public void OldLibrary_GetsTheDuetColumn_AndItsSongsAreReadAgain()
    {
        // A library written before duets and remembered files (schema 1): its songs have no stamp, so the quick check
        // reads each one again (or drops it when the file is gone).
        string db = Path.Combine(_dir, "lib.db");
        using (Microsoft.Data.Sqlite.SqliteConnection c = new($"Data Source={db}"))
        {
            c.Open();
            using Microsoft.Data.Sqlite.SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE songs (id TEXT PRIMARY KEY, source_id TEXT NOT NULL, title TEXT NOT NULL, artist TEXT NOT NULL,
                    bpm REAL NOT NULL, gap_ms REAL NOT NULL, year INTEGER, language TEXT, genre TEXT, edition TEXT, creator TEXT,
                    txt_path TEXT, audio_path TEXT, video_path TEXT, cover_path TEXT, background_path TEXT, youtube_id TEXT,
                    video_gap_sec REAL, start_sec REAL, end_ms REAL, usdb_id INTEGER, usdb_views INTEGER);
                INSERT INTO songs (id, source_id, title, artist, bpm, gap_ms, txt_path) VALUES ('s1::a', 's1', 'Old', 'Artist', 300, 0, '/x/a.txt');
                PRAGMA user_version=1;
                """;
            cmd.ExecuteNonQuery();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using SqliteSongRepository repo = new(db);

        Assert.False(Assert.Single(repo.GetAll()).IsDuet);
        KeyValuePair<string, FileStamp> stamp = Assert.Single(repo.FileStamps("s1"));
        Assert.Equal("/x/a.txt", stamp.Key);
        Assert.Equal(new FileStamp(-1, -1), stamp.Value);
    }

    [Fact]
    public void Version3Library_TakesUpdatedFromTheRememberedFileTimes()
    {
        string db = Path.Combine(_dir, "lib.db");
        using (SqliteSongRepository repo = new(db))
        {
            Add(repo, "s1", Song("s1::a") with { UpdatedUnixSec = null });
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using (Microsoft.Data.Sqlite.SqliteConnection c = new($"Data Source={db}"))
        {
            c.Open();
            using Microsoft.Data.Sqlite.SqliteCommand cmd = c.CreateCommand();
            cmd.CommandText = $"ALTER TABLE songs DROP COLUMN updated_unix_sec; UPDATE song_files SET mtime = {FolderSync.Ticks(1_600_000_000)}; PRAGMA user_version=3;";
            cmd.ExecuteNonQuery();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using SqliteSongRepository again = new(db);
        Assert.Equal(1_600_000_000, Assert.Single(again.GetAll()).UpdatedUnixSec);
    }

    [Fact]
    public void ApplyChanges_RoundTripsAllColumns_AndRemembersTheFiles()
    {
        using SqliteSongRepository repo = new(Path.Combine(_dir, "lib.db"));
        Song original = Song("s1::a");

        Add(repo, "s1", original);

        Assert.Equal(original, Assert.Single(repo.GetAll()));
        Assert.Equal(Stamps(original), repo.FileStamps("s1"));
    }

    [Fact]
    public void ApplyChanges_ReplacesReadFiles_DropsRemovedOnes_KeepsTheRest()
    {
        using SqliteSongRepository repo = new(Path.Combine(_dir, "lib.db"));
        Song a = Song("s1::a"), b = Song("s1::b"), c = Song("s1::c");
        Add(repo, "s1", a, b, c);
        Add(repo, "s2", Song("s2::d", "s2"));

        Song newA = a with { Title = "Edited" };
        Dictionary<string, FileStamp> stamps = Stamps(newA, c);
        repo.ApplyChanges("s1", [a.TxtPath!], [newA], [b.TxtPath!], stamps);

        Assert.Equal(["Edited", "Title s1::c", "Title s2::d"], repo.GetAll().Select(s => s.Title).Order());
        Assert.Equal(stamps, repo.FileStamps("s1"));
        Assert.Single(repo.FileStamps("s2"));
    }

    [Fact]
    public void ApplyChanges_AFileThatIsNoSongAnyMore_LeavesTheLibrary()
    {
        using SqliteSongRepository repo = new(Path.Combine(_dir, "lib.db"));
        Song a = Song("s1::a");
        Add(repo, "s1", a);

        repo.ApplyChanges("s1", [a.TxtPath!], [], [], Stamps(a));

        Assert.Empty(repo.GetAll());
        Assert.Single(repo.FileStamps("s1"));
    }

    [Fact]
    public void RemoveSource_DeletesItsSongsAndFiles()
    {
        using SqliteSongRepository repo = new(Path.Combine(_dir, "lib.db"));
        Add(repo, "s1", Song("s1::a"));

        repo.RemoveSource("s1");

        Assert.Empty(repo.GetAll());
        Assert.Empty(repo.FileStamps("s1"));
    }

    [Fact]
    public void Reopen_KeepsData()
    {
        string db = Path.Combine(_dir, "lib.db");
        using (SqliteSongRepository repo = new(db))
        {
            Add(repo, "s1", Song("s1::a"));
        }

        using SqliteSongRepository again = new(db);
        Assert.Single(again.GetAll());
        Assert.Single(again.FileStamps("s1"));
    }

    [Fact]
    public async Task Scanner_FindsTxtFilesRecursively_AndRemembersNonSongs()
    {
        string songs = Path.Combine(_dir, "songs", "Artist - Title");
        Directory.CreateDirectory(songs);
        await File.WriteAllTextAsync(Path.Combine(songs, "Artist - Title.txt"), "#TITLE:Title\n#ARTIST:Artist\n#MP3:a.mp3\n: 0 1 0 la\nE\n");
        await File.WriteAllTextAsync(Path.Combine(songs, "notes.txt"), "just a note, not a song\n");

        LocalFolderScanner scanner = new(NullLogger<LocalFolderScanner>.Instance);
        LocalFolderScanner.Changes? result = await scanner.CheckAsync("src", Path.Combine(_dir, "songs"), new Dictionary<string, FileStamp>());

        Assert.NotNull(result);
        Song song = Assert.Single(result.Songs);
        Assert.Equal("Title", song.Title);
        Assert.Equal(Path.Combine(songs, "a.mp3"), song.AudioPath);
        Assert.Equal(2, result.Stamps.Count);
    }

    [Fact]
    public async Task Scanner_ReadsOnlyChangedFiles()
    {
        string folder = Path.Combine(_dir, "songs");
        Directory.CreateDirectory(folder);
        string one = Path.Combine(folder, "one.txt"), two = Path.Combine(folder, "two.txt");
        await File.WriteAllTextAsync(one, "#TITLE:One\n#ARTIST:A\n#MP3:a.mp3\n: 0 1 0 la\nE\n");
        await File.WriteAllTextAsync(two, "#TITLE:Two\n#ARTIST:A\n#MP3:a.mp3\n: 0 1 0 la\nE\n");
        File.SetLastWriteTimeUtc(one, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        LocalFolderScanner scanner = new(NullLogger<LocalFolderScanner>.Instance);
        LocalFolderScanner.Changes first = (await scanner.CheckAsync("src", folder, new Dictionary<string, FileStamp>()))!;
        // A folder's first check: each song at its file's own time.
        Assert.Equal(new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), first.Songs.Single(x => x.Title == "One").UpdatedUnixSec);

        await File.WriteAllTextAsync(two, "#TITLE:Two edited\n#ARTIST:A\n#MP3:a.mp3\n: 0 1 0 la\nE\n");
        File.SetLastWriteTimeUtc(two, DateTime.UtcNow.AddMinutes(1));
        File.Delete(one);
        LocalFolderScanner.Changes second = (await scanner.CheckAsync("src", folder, first.Stamps))!;

        Assert.Equal([two], second.ReadPaths);
        Assert.Equal("Two edited", Assert.Single(second.Songs).Title);
        Assert.Equal([one], second.RemovedPaths);
        // The corrected file counts as updated now (not at its own, later change time).
        Assert.InRange(second.Songs[0].UpdatedUnixSec!.Value, DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds(), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task Scanner_MissingFolder_ChangesNothing()
    {
        LocalFolderScanner scanner = new(NullLogger<LocalFolderScanner>.Instance);
        Assert.Null(await scanner.CheckAsync("src", Path.Combine(_dir, "unplugged"), new Dictionary<string, FileStamp>()));
    }
}
