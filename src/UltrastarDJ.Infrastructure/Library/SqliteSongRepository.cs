using Dapper;
using Microsoft.Data.Sqlite;
using UltrastarDJ.Core.Abstractions;
using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.Infrastructure.Library;

/// <summary>
/// SQLite-backed library. One row per song header; notes are never stored (parsed on load). <c>song_files</c> remembers
/// each folder's song files (size, change time) for the quick check; emptying it makes the next check read every file.
/// Schema is created on first use; bump <see cref="SchemaVersion"/> and add a migration when columns change — and empty
/// <c>song_files</c> when the parser starts reading something new from the files.
/// </summary>
public sealed class SqliteSongRepository : ISongRepository, IDisposable
{
    // 2: is_duet. 3: song_files (an older library has none, so the first quick check reads every file once — which also
    // finds the duets a version-1 library never checked). 4: updated_unix_sec (from the remembered file times).
    private const int SchemaVersion = 4;
    private readonly string _connectionString;
    private readonly Lock _writeLock = new();

    // Must run before the first Query<Row>: Dapper builds the column map once, when it first deserialises the type.
    static SqliteSongRepository() => DefaultTypeMap.MatchNamesWithUnderscores = true;

    public SqliteSongRepository(AppPaths paths)
        : this(Path.Combine(paths.Data, "library.db"))
    {
    }

    public SqliteSongRepository(string dbPath)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath, Cache = SqliteCacheMode.Shared }.ToString();
        using SqliteConnection c = Open();
        c.Execute("PRAGMA journal_mode=WAL;");
        long version = c.ExecuteScalar<long>("PRAGMA user_version;");
        if (version == 0)
        {
            c.Execute(Schema);
        }

        if (version == 1)
        {
            c.Execute("ALTER TABLE songs ADD COLUMN is_duet INTEGER NOT NULL DEFAULT 0;");
        }

        if (version is 1 or 2)
        {
            c.Execute(FilesSchema);
        }

        if (version is >= 1 and < 4)
        {
            c.Execute($"""
                ALTER TABLE songs ADD COLUMN updated_unix_sec INTEGER;
                UPDATE songs SET updated_unix_sec = (SELECT (f.mtime - {DateTime.UnixEpoch.Ticks}) / {TimeSpan.TicksPerSecond} FROM song_files f
                    WHERE f.source_id = songs.source_id AND f.txt_path = songs.txt_path AND f.mtime >= 0);
                """);
        }

        if (version < SchemaVersion)
        {
            c.Execute($"PRAGMA user_version={SchemaVersion};");
        }
    }

    private const string FilesSchema = """
        CREATE TABLE IF NOT EXISTS song_files (
            source_id TEXT NOT NULL,
            txt_path TEXT NOT NULL,
            size INTEGER NOT NULL,
            mtime INTEGER NOT NULL,
            PRIMARY KEY (source_id, txt_path)
        );
        """;

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS songs (
            id TEXT PRIMARY KEY,
            source_id TEXT NOT NULL,
            title TEXT NOT NULL,
            artist TEXT NOT NULL,
            bpm REAL NOT NULL,
            gap_ms REAL NOT NULL,
            year INTEGER,
            language TEXT,
            genre TEXT,
            edition TEXT,
            creator TEXT,
            txt_path TEXT,
            audio_path TEXT,
            video_path TEXT,
            cover_path TEXT,
            background_path TEXT,
            youtube_id TEXT,
            video_gap_sec REAL,
            start_sec REAL,
            end_ms REAL,
            usdb_id INTEGER,
            usdb_views INTEGER,
            is_duet INTEGER NOT NULL DEFAULT 0,
            updated_unix_sec INTEGER
        );
        CREATE INDEX IF NOT EXISTS ix_songs_source ON songs(source_id);
        CREATE INDEX IF NOT EXISTS ix_songs_artist_title ON songs(artist COLLATE NOCASE, title COLLATE NOCASE);
        """ + FilesSchema;

    public IReadOnlyDictionary<string, FileStamp> FileStamps(string sourceId)
    {
        // Songs without a remembered file (a library from before song_files) count with an impossible stamp: the check
        // reads them again, or removes them when their file is gone.
        using SqliteConnection c = Open();
        return c.Query<(string Path, long Size, long Mtime)>(
                """
                SELECT txt_path, size, mtime FROM song_files WHERE source_id = @sourceId
                UNION ALL
                SELECT txt_path, -1, -1 FROM songs WHERE source_id = @sourceId AND txt_path IS NOT NULL
                    AND txt_path NOT IN (SELECT txt_path FROM song_files WHERE source_id = @sourceId)
                """, new { sourceId })
            .ToDictionary(f => f.Path, f => new FileStamp(f.Size, f.Mtime), StringComparer.Ordinal);
    }

    public void ApplyChanges(string sourceId, IReadOnlyList<string> readPaths, IReadOnlyList<Song> songs, IReadOnlyList<string> removedPaths,
        IReadOnlyDictionary<string, FileStamp> stamps)
    {
        lock (_writeLock)
        {
            using SqliteConnection c = Open();
            using SqliteTransaction tx = c.BeginTransaction();
            // A file read again leaves first: it may be no song any more, or its song changed.
            c.Execute("DELETE FROM songs WHERE source_id = @sourceId AND txt_path = @path",
                readPaths.Concat(removedPaths).Select(path => new { sourceId, path }), tx);
            c.Execute(
                """
                INSERT OR REPLACE INTO songs (id, source_id, title, artist, bpm, gap_ms, year, language, genre, edition, creator,
                    txt_path, audio_path, video_path, cover_path, background_path, youtube_id, video_gap_sec, start_sec, end_ms, usdb_id, usdb_views, is_duet, updated_unix_sec)
                VALUES (@Id, @SourceId, @Title, @Artist, @Bpm, @GapMs, @Year, @Language, @Genre, @Edition, @Creator,
                    @TxtPath, @AudioPath, @VideoPath, @CoverPath, @BackgroundPath, @YouTubeId, @VideoGapSec, @StartSec, @EndMs, @UsdbId, @UsdbViews, @IsDuet, @UpdatedUnixSec)
                """,
                songs.Select(Row.From), tx);
            c.Execute("DELETE FROM song_files WHERE source_id = @sourceId", new { sourceId }, tx);
            c.Execute("INSERT INTO song_files (source_id, txt_path, size, mtime) VALUES (@sourceId, @path, @size, @mtime)",
                stamps.Select(f => new { sourceId, path = f.Key, size = f.Value.Size, mtime = f.Value.LastWriteTicks }), tx);
            tx.Commit();
        }
    }

    public void RemoveSource(string sourceId)
    {
        lock (_writeLock)
        {
            using SqliteConnection c = Open();
            using SqliteTransaction tx = c.BeginTransaction();
            c.Execute("DELETE FROM songs WHERE source_id = @sourceId", new { sourceId }, tx);
            c.Execute("DELETE FROM song_files WHERE source_id = @sourceId", new { sourceId }, tx);
            tx.Commit();
        }
    }

    public IReadOnlyList<Song> GetAll()
    {
        using SqliteConnection c = Open();
        return c.Query<Row>("SELECT * FROM songs ORDER BY artist COLLATE NOCASE, title COLLATE NOCASE").Select(r => r.ToSong()).ToList();
    }

    public int CountBySource(string sourceId)
    {
        using SqliteConnection c = Open();
        return c.ExecuteScalar<int>("SELECT COUNT(*) FROM songs WHERE source_id = @sourceId", new { sourceId });
    }

    private SqliteConnection Open()
    {
        SqliteConnection c = new(_connectionString);
        c.Open();
        return c;
    }

    public void Dispose() => SqliteConnection.ClearAllPools();

    // Dapper maps snake_case columns onto these PascalCase members (see the static constructor).
    private sealed class Row
    {
        public string Id { get; set; } = "";
        public string SourceId { get; set; } = "";
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public double Bpm { get; set; }
        public double GapMs { get; set; }
        public int? Year { get; set; }
        public string? Language { get; set; }
        public string? Genre { get; set; }
        public string? Edition { get; set; }
        public string? Creator { get; set; }
        public string? TxtPath { get; set; }
        public string? AudioPath { get; set; }
        public string? VideoPath { get; set; }
        public string? CoverPath { get; set; }
        public string? BackgroundPath { get; set; }
        public string? YouTubeId { get; set; }
        public double? VideoGapSec { get; set; }
        public double? StartSec { get; set; }
        public double? EndMs { get; set; }
        public int? UsdbId { get; set; }
        public int? UsdbViews { get; set; }
        public bool IsDuet { get; set; }
        public long? UpdatedUnixSec { get; set; }

        public static Row From(Song s) => new()
        {
            Id = s.Id, SourceId = s.SourceId, Title = s.Title, Artist = s.Artist, Bpm = s.Bpm, GapMs = s.GapMs, Year = s.Year,
            Language = s.Language, Genre = s.Genre, Edition = s.Edition, Creator = s.Creator, TxtPath = s.TxtPath,
            AudioPath = s.AudioPath, VideoPath = s.VideoPath, CoverPath = s.CoverPath, BackgroundPath = s.BackgroundPath,
            YouTubeId = s.YouTubeId, VideoGapSec = s.VideoGapSec, StartSec = s.StartSec, EndMs = s.EndMs, UsdbId = s.UsdbId, UsdbViews = s.UsdbViews, IsDuet = s.IsDuet,
            UpdatedUnixSec = s.UpdatedUnixSec,
        };

        public Song ToSong() => new()
        {
            Id = Id, SourceId = SourceId, Title = Title, Artist = Artist, Bpm = Bpm, GapMs = GapMs, Year = Year,
            Language = Language, Genre = Genre, Edition = Edition, Creator = Creator, TxtPath = TxtPath,
            AudioPath = AudioPath, VideoPath = VideoPath, CoverPath = CoverPath, BackgroundPath = BackgroundPath,
            YouTubeId = YouTubeId, VideoGapSec = VideoGapSec, StartSec = StartSec, EndMs = EndMs, UsdbId = UsdbId, UsdbViews = UsdbViews, IsDuet = IsDuet,
            UpdatedUnixSec = UpdatedUnixSec,
        };
    }
}
