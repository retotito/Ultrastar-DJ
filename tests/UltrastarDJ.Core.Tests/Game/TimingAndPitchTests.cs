using UltrastarDJ.Core.Game;
using UltrastarDJ.Core.Songs;
using UltrastarDJ.Core.Timing;

namespace UltrastarDJ.Core.Tests.Game;

public class BeatMathTests
{
    [Fact]
    public void BpmIsQuadrupled()
    {
        // #BPM:120 → 480 beats/min → 125 ms per beat
        Assert.Equal(0.125, BeatMath.BeatLengthSec(120), 9);
        Assert.Equal(1.0, BeatMath.MsToBeats(120, 125), 9);
    }

    [Fact]
    public void BeatAt_IsNegativeBeforeGap()
    {
        Assert.True(BeatMath.BeatAt(gameTimeSec: 1.0, bpm: 120, gapMs: 2000) < 0);
        Assert.Equal(0, BeatMath.BeatAt(2.0, 120, 2000), 9);
    }

    [Fact]
    public void SecondsAt_RoundTripsBeatAt()
    {
        double sec = BeatMath.SecondsAt(37, 300.5, 16528);
        Assert.Equal(37, BeatMath.BeatAt(sec, 300.5, 16528), 6);
    }
}

public class PitchMatchingTests
{
    [Theory]
    [InlineData(60, 0, true)]     // C4 vs C4
    [InlineData(72, 0, true)]     // octave above still matches
    [InlineData(48, 0, true)]     // octave below
    [InlineData(61, 0, false)]    // semitone off on Hard
    [InlineData(-1, 0, false)]    // silence
    public void Matches_Hard_IsOctaveInvariantAndExact(double midi, int target, bool expected)
    {
        Assert.Equal(expected, PitchMatching.Matches(midi, target, Difficulty.Hard.ToleranceSemitones()));
    }

    [Fact]
    public void Matches_Easy_AllowsTwoSemitones()
    {
        Assert.True(PitchMatching.Matches(62, 0, Difficulty.Easy.ToleranceSemitones()));
        Assert.False(PitchMatching.Matches(63, 0, Difficulty.Easy.ToleranceSemitones()));
    }

    [Fact]
    public void OctaveDistance_FoldsToSixMax()
    {
        Assert.Equal(1, PitchMatching.OctaveDistance(60 + 11, 0));
        Assert.Equal(6, PitchMatching.OctaveDistance(60 + 6, 0));
    }

    [Fact]
    public void WrapToTargetOctave_LandsWithinSixSemitones()
    {
        double wrapped = PitchMatching.WrapToTargetOctave(60 + 26, 0);
        Assert.InRange(wrapped, -6, 6);
        Assert.Equal(2, wrapped);
    }

    [Fact]
    public void HzToMidi_A4Is69()
    {
        Assert.Equal(69, PitchMatching.HzToMidi(440), 9);
        Assert.Equal(60, PitchMatching.HzToMidi(261.6256), 3);
    }
}

public class PitchRingBufferTests
{
    [Fact]
    public void Median_RejectsSingleSpike()
    {
        PitchRingBuffer b = new(5);
        foreach (double v in (double[])[60, 60, 84, 60, 60])
        {
            b.Push(v);
        }

        Assert.Equal(60, b.Median());
    }

    [Fact]
    public void Median_IgnoresSilenceSamples()
    {
        PitchRingBuffer b = new(5);
        b.Push(-1);
        b.Push(62);
        b.Push(-1);

        Assert.Equal(62, b.Median());
    }

    [Fact]
    public void Median_EmptyOrAllSilent_IsMinusOne()
    {
        PitchRingBuffer b = new(3);
        Assert.Equal(-1, b.Median());
        b.Push(-1);
        Assert.Equal(-1, b.Median());
    }

    [Fact]
    public void Reset_ClearsHistory()
    {
        PitchRingBuffer b = new(3);
        b.Push(60);
        b.Reset();
        Assert.Equal(-1, b.Median());
    }
}

public class NoteLaneGeometryTests
{
    [Theory]
    [InlineData(1, 16)]
    [InlineData(2, 16)]
    [InlineData(3, 12)]
    [InlineData(4, 12)]
    public void RowCount_ShrinksForThreeOrMorePlayers(int players, int rows)
        => Assert.Equal(rows, NoteLaneGeometry.RowCount(players));

    [Fact]
    public void PitchToRow_HigherPitchIsHigherOnScreen()
    {
        int low = NoteLaneGeometry.PitchToRow(0, 4, 16);
        int high = NoteLaneGeometry.PitchToRow(6, 4, 16);
        Assert.True(high < low, "row 0 is the top");
    }

    [Fact]
    public void PitchToRow_WrapsOctavesIntoWindow()
    {
        int inWindow = NoteLaneGeometry.PitchToRow(2, 0, 12);
        int octaveUp = NoteLaneGeometry.PitchToRow(14, 0, 12);
        Assert.Equal(inWindow, octaveUp);
        Assert.InRange(NoteLaneGeometry.PitchToRow(40, 0, 12), 0, 11);
    }

    // Phrases switch at the line break ("- 120"), like UltraStar Deluxe: a line stays until the break after it, the
    // next appears at its break. Safety nets: never before the old line is sung (+ mic delay), and the next line shows
    // by its first note at the latest.
    private static Note N(int start, int length = 4) => new(NoteType.Normal, start, length, 0, "x");

    private static NoteTrack Track(params LyricLine[] lines) => new(0, lines);

    [Fact]
    public void ActiveLine_BreakRightAfterAShortLine_SwitchesThere()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(5, [N(40)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 4.9));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 5));    // the next line shows during the pause
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 30));
    }

    [Fact]
    public void ActiveLine_BreakJustBeforeTheNextLine_KeepsTheShortLineDuringThePause()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(38, [N(40)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 20));   // sung at 0–4, still visible: the singer sees how it went
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 37.9));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 38));
    }

    [Fact]
    public void ActiveLine_LongPause_ShowsTheNextLineFromItsBreak()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(6, [N(400)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 100));  // a long solo: the next line is visible all along
    }

    [Fact]
    public void ActiveLine_SeveralBreaksInARow_TheLastOneCounts()
    {
        // The parser keeps the last "- n" before a line; a line whose break was overwritten gets the later one.
        LyricLine l1 = new(0, [N(0)]), l2 = new(30, [N(40)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 29));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 30));
    }

    [Fact]
    public void ActiveLine_BreakAfterTheNextLinesFirstNote_ShowsItAtItsFirstNoteAtTheLatest()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(50, [N(40)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 39.9));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 40));
    }

    [Fact]
    public void ActiveLine_BreakBeforeTheOldLineEnds_WaitsUntilItIsSung()
    {
        LyricLine l1 = new(0, [N(0, 10)]), l2 = new(5, [N(40)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 9.9));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 10));
    }

    [Fact]
    public void ActiveLine_MicDelay_KeepsTheOldLineUntilTheMicCaughtUp_ButNotPastTheNextFirstNote()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(5, [N(8)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 6, extendBeats: 3));   // break at 5, mic done at 4 + 3 = 7
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 7, extendBeats: 3));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 8, extendBeats: 10));  // capped at the next first note
    }

    [Fact]
    public void ActiveLine_BeforeTheFirstBreak_TheFirstLine_AfterTheLast_TheLastLine()
    {
        LyricLine l1 = new(0, [N(100)]), l2 = new(110, [N(120)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, -50));
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 0));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 9999));
    }

    // Duets: the voices take turns, so a voice rests in between — its next line shows at most restBeats before its
    // first note, a sung line at most restBeats after its last (still never before the mic caught up).
    private const double Rest = 12;

    [Fact]
    public void Duet_NextLine_ShowsOnlyShortlyBeforeItsFirstNote_EvenWithAnEarlyBreak()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(5, [N(100)]);
        NoteTrack t = Track(l1, l2);
        Assert.Null(NoteLaneGeometry.ActiveLine(t, 50, restBeats: Rest));
        Assert.Null(NoteLaneGeometry.ActiveLine(t, 87.9, restBeats: Rest));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 88, restBeats: Rest));
    }

    [Fact]
    public void Duet_SungLine_StaysAtMostRestBeatsAfterItsLastNote_EvenWithALateBreak()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(98, [N(100)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 15.9, restBeats: Rest));   // ends at 4, + 12
        Assert.Null(NoteLaneGeometry.ActiveLine(t, 16, restBeats: Rest));
    }

    [Fact]
    public void Duet_SungLine_EarlyBreak_StillStaysAfterItsLastNote()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(5, [N(100)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 10, restBeats: Rest));
    }

    [Fact]
    public void Duet_MicDelayLongerThanTheRest_KeepsTheLineUntilTheMicCaughtUp()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(98, [N(100)]);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(Track(l1, l2), 20, extendBeats: 20, restBeats: Rest));
    }

    [Fact]
    public void Duet_BeforeTheVoicesFirstLine_Nothing_ThenItShows()
    {
        LyricLine l1 = new(0, [N(200)]);
        NoteTrack t = Track(l1);
        Assert.Null(NoteLaneGeometry.ActiveLine(t, 100, restBeats: Rest));
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 190, restBeats: Rest));
        Assert.Null(NoteLaneGeometry.ActiveLine(t, 300, restBeats: Rest));   // after the voice's last line
    }

    [Fact]
    public void Duet_LinesThatFollowClosely_SwitchAtTheBreakAsInASolo()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(6, [N(8)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 5, restBeats: Rest));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 6, restBeats: Rest));
    }

    // No blink: a rest shorter than half the rest would show an empty lane for a moment — the lines switch at the
    // break instead (here 4 + 12 stays until 16, the next line would show from 30 − 12 = 18: 2 beats < 6).
    [Fact]
    public void Rest_ThatWouldBlink_KeepsTheLinesUp()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(20, [N(30)]);
        NoteTrack t = Track(l1, l2);
        Assert.Same(l1, NoteLaneGeometry.ActiveLine(t, 17, restBeats: Rest));
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(t, 20, restBeats: Rest));   // its break
    }

    [Fact]
    public void Rest_ThatWouldBlink_BreakEarly_ShowsTheNextLine()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(5, [N(30)]);
        Assert.Same(l2, NoteLaneGeometry.ActiveLine(Track(l1, l2), 17, restBeats: Rest));
    }

    [Fact]
    public void Rest_LongEnough_StillEmpty()
    {
        LyricLine l1 = new(0, [N(0)]), l2 = new(20, [N(40)]);   // empty from 16 to 28: 12 beats
        Assert.Null(NoteLaneGeometry.ActiveLine(Track(l1, l2), 20, restBeats: Rest));
    }

    // The preview of a voice's next line (under its current one): in a duet only when the voice does not rest in
    // between (gap up to twice the rest); solo always, as in UltraStar Deluxe.
    [Fact]
    public void Preview_Duet_NextLineAfterARest_NotShown()
        => Assert.False(NoteLaneGeometry.ShowsPreview(new LyricLine(0, [N(0)]), new LyricLine(5, [N(4 + 24 + 1)]), Rest));

    [Fact]
    public void Preview_Duet_NextLineWithoutARest_Shown()
        => Assert.True(NoteLaneGeometry.ShowsPreview(new LyricLine(0, [N(0)]), new LyricLine(5, [N(4 + 24)]), Rest));

    [Fact]
    public void Preview_Solo_AlwaysShown()
        => Assert.True(NoteLaneGeometry.ShowsPreview(new LyricLine(0, [N(0)]), new LyricLine(5, [N(1000)]), restBeats: null));

    [Fact]
    public void ActiveLine_EmptyTrack_IsNull() => Assert.Null(NoteLaneGeometry.ActiveLine(Track(), 10));

    // Lead-in bar: our look (centred above the line, shrinking over the last 3 s — here 12 beats) before a line that
    // follows a pause of more than 8 beats (UltraStar Deluxe's threshold), so it does not flash between lines that
    // follow closely. The pause counts from the previous line's last note — where the break sits does not matter.
    private const double Window = 12;

    [Fact]
    public void LeadIn_PauseOfExactly8Beats_NoBar() => Assert.Null(NoteLaneGeometry.LeadInRemaining(new LyricLine(10, [N(18)]), 12, Window, previousEndBeat: 10));

    [Fact]
    public void LeadIn_PauseOf9Beats_Bar() => Assert.Equal(9 / Window, NoteLaneGeometry.LeadInRemaining(new LyricLine(10, [N(19)]), 10, Window, previousEndBeat: 10));

    [Fact]
    public void LeadIn_LongPause_BreakRightBeforeTheLine_StillShows()
        => Assert.Equal(0.5, NoteLaneGeometry.LeadInRemaining(new LyricLine(98, [N(100)]), 94, Window, previousEndBeat: 4));

    [Fact]
    public void LeadIn_ShrinksOverTheWindow()
    {
        LyricLine line = new(0, [N(100)]);
        Assert.Null(NoteLaneGeometry.LeadInRemaining(line, 80, Window, previousEndBeat: 4));   // 20 beats to go: not yet
        Assert.Equal(1, NoteLaneGeometry.LeadInRemaining(line, 88, Window, previousEndBeat: 4));
        Assert.Equal(0.5, NoteLaneGeometry.LeadInRemaining(line, 94, Window, previousEndBeat: 4));
    }

    // Most files put the wait before the song into #GAP and the first note at beat 0: the song's first line always
    // gets the bar (no previous line).
    [Fact]
    public void LeadIn_FirstNoteAtBeat0_StillShowsBeforeIt()
        => Assert.Equal(0.5, NoteLaneGeometry.LeadInRemaining(new LyricLine(0, [N(0)]), -6, Window, previousEndBeat: null));

    [Fact]
    public void LeadIn_GoneAtTheFirstNote()
    {
        LyricLine line = new(0, [N(20)]);
        Assert.Null(NoteLaneGeometry.LeadInRemaining(line, 20, Window, previousEndBeat: null));
        Assert.Null(NoteLaneGeometry.LeadInRemaining(line, 25, Window, previousEndBeat: null));
    }
}
