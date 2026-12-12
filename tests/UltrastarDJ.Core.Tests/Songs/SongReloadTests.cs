using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.Core.Tests.Songs;

// Loading a local song reads its whole txt again, so an edit (new GAP, BPM, notes) counts even when the library row
// is older; and "same media" decides whether Play again can keep the loaded video instead of fetching it again.
public class SongReloadTests
{
    private const string Txt = "#TITLE:Title\n#ARTIST:Artist\n#MP3:a.mp3\n#VIDEO:v.mp4\n#BPM:300\n#GAP:1000\n: 0 4 60 la\nE\n";

    private static Song Row() => UltraStarParser.ParseSong("/songs/x/x.txt", "src", Txt)!;

    [Fact]
    public void Reload_TakesTheFilesHeadersAndNotes_AndKeepsTheRowsId()
    {
        Song row = Row() with { Id = "src::old-id", UpdatedUnixSec = 1234 };
        string edited = Txt.Replace("#GAP:1000", "#GAP:1660").Replace("#BPM:300", "#BPM:650").Replace(": 0 4 60 la", ": 0 4 60 la\n: 8 2 62 li");

        Song fresh = UltraStarParser.Reload(row, edited)!;

        Assert.Equal("src::old-id", fresh.Id);
        Assert.Equal(1234, fresh.UpdatedUnixSec);
        Assert.Equal(1660, fresh.GapMs);
        Assert.Equal(650, fresh.Bpm);
        Assert.Equal(2, Assert.Single(fresh.Notes!).Lines.Sum(l => l.Notes.Count));
    }

    [Fact]
    public void Reload_FileWithoutTitle_IsNoSong() => Assert.Null(UltraStarParser.Reload(Row(), "#ARTIST:Artist\n: 0 4 60 la\nE\n"));

    [Fact]
    public void SameMedia_OnlyTimingChanged() => Assert.True(Row().HasSameMediaAs(Row() with { GapMs = 5, Bpm = 1 }));

    [Fact]
    public void SameMedia_VideoGapChanged_IsNotTheSame() => Assert.False(Row().HasSameMediaAs(Row() with { VideoGapSec = 2.5 }));

    [Fact]
    public void SameMedia_OtherAudio_IsNotTheSame() => Assert.False(Row().HasSameMediaAs(Row() with { AudioPath = "/songs/x/b.mp3" }));
}
