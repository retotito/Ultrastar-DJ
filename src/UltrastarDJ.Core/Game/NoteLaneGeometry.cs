using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.Core.Game;

/// <summary>Pure geometry for the beamer's note lane; UI multiplies the 0..1 values by pixels.</summary>
public static class NoteLaneGeometry
{
    public static int RowCount(int playersOnScreen) => playersOnScreen <= 2 ? 16 : 12;

    /// <summary>Average pitch of a phrase — the lane is centred on it.</summary>
    public static double AveragePitch(LyricLine line)
    {
        int n = 0;
        double sum = 0;
        foreach (Note note in line.Notes)
        {
            if (note.IsScorable)
            {
                sum += note.UsPitch;
                n++;
            }
        }

        return n == 0 ? 0 : sum / n;
    }

    /// <summary>
    /// Row (0 = top) for a pitch, wrapping by octaves until it fits the visible window around <paramref name="avg"/>.
    /// Ported unchanged from the prototype / tuneperfect.
    /// </summary>
    public static int PitchToRow(int usPitch, double avg, int rowCount)
    {
        int p = usPitch;
        int min = (int)Math.Floor(avg - rowCount / 2.0);
        int max = min + rowCount - 1;
        while (p > max)
        {
            p -= 12;
        }

        while (p < min)
        {
            p += 12;
        }

        double offset = p - avg;
        return Math.Abs((int)Math.Ceiling(rowCount / 2.0 + offset) - rowCount) - 1;
    }

    /// <summary>Horizontal extent of a note within its phrase, both 0..1.</summary>
    public static (double X, double Width) NoteSpan(Note note, LyricLine line)
    {
        double phraseStart = line.FirstNoteBeat;
        double phraseBeats = Math.Max(1, line.EndBeat - phraseStart);
        return ((note.StartBeat - phraseStart) / phraseBeats, note.LengthBeats / phraseBeats);
    }

    /// <summary>
    /// The phrase to show at <paramref name="beat"/>, switched at the line breaks like UltraStar Deluxe (src/base/UNote.pas,
    /// Sing): the current line is the last one whose break ("- 120", its <see cref="LyricLine.StartBeat"/>) has come, so
    /// a line stays until the break after it and the chart decides how long a sung line stays visible. Before the first
    /// break the first line shows, after the last the last line. Two safety nets on top: a line never goes before it is
    /// sung plus <paramref name="extendBeats"/> (the mic delay, so its notes still fill), and the next line shows by its
    /// first note at the latest (a break set after it).
    /// </summary>
    /// <remarks>
    /// <paramref name="restBeats"/> (duets, where the voices take turns): a voice also rests in between — its next line
    /// shows at most that long before its first note, a sung line at most that long after its last (but never before
    /// the mic caught up); in between null. Without it (solo) a line always shows, as in UltraStar Deluxe.
    /// </remarks>
    public static LyricLine? ActiveLine(NoteTrack track, double beat, double extendBeats = 0, double? restBeats = null)
    {
        IReadOnlyList<LyricLine> lines = track.Lines;
        if (lines.Count == 0)
        {
            return null;
        }

        int current = 0;
        for (int i = 1; i < lines.Count; i++)
        {
            if (beat >= SwitchBeat(lines[i - 1], lines[i], extendBeats))
            {
                current = i;
            }
        }

        if (restBeats is not { } rest)
        {
            return lines[current];
        }

        double stayBeats = Math.Max(rest, extendBeats);
        LyricLine line = lines[current];
        if (beat < line.FirstNoteBeat - rest)
        {
            // Too early for this line: the one before may still stay a little after it was sung.
            return current > 0 && beat < lines[current - 1].EndBeat + stayBeats ? lines[current - 1] : null;
        }

        return beat < line.EndBeat + stayBeats ? line : null;
    }

    /// <summary>
    /// Whether the lyrics preview <paramref name="next"/> under <paramref name="line"/>. Solo (<paramref name="restBeats"/>
    /// null) always, as in UltraStar Deluxe; in a duet only when the voice does not rest in between (the gap at most
    /// twice the rest) — a preview 30 s ahead, while the other voice sings alone, suggested the voice goes on — and
    /// when <paramref name="otherVoice"/> is not on when <paramref name="next"/> starts: then both sing, the lyrics
    /// switch to two lines and a preview would vanish again right after it appeared.
    /// </summary>
    public static bool ShowsPreview(LyricLine line, LyricLine next, double? restBeats, NoteTrack? otherVoice = null)
        => restBeats is not { } rest
           || (next.FirstNoteBeat - line.EndBeat <= 2 * rest
               && (otherVoice is null || ActiveLine(otherVoice, next.FirstNoteBeat, 0, rest) is null));

    /// <summary>When <paramref name="next"/> takes over from <paramref name="previous"/> (see <see cref="ActiveLine"/>).</summary>
    public static double SwitchBeat(LyricLine previous, LyricLine next, double extendBeats = 0)
        => Math.Min(next.FirstNoteBeat, Math.Max(next.StartBeat, previous.EndBeat + extendBeats));

    // UltraStar Deluxe's threshold (src/base/UDraw.pas, SingDrawLyricHelper): a bar only before a wait of more than 8 beats.
    private const double LeadInMinBeats = 8;

    /// <summary>
    /// The lead-in bar before <paramref name="line"/>: 1 … 0 over the last <paramref name="windowBeats"/> before its
    /// first note, or null — outside that window, or after a pause of 8 beats or less since the previous line's last
    /// note (lines that follow closely get no bar; where the break sits does not matter). The song's first line
    /// (<paramref name="previousEndBeat"/> null) always gets it: its wait is usually the #GAP before beat 0.
    /// </summary>
    public static double? LeadInRemaining(LyricLine line, double beat, double windowBeats, double? previousEndBeat)
    {
        double leftBeats = line.FirstNoteBeat - beat;
        bool closeToPrevious = line.FirstNoteBeat - previousEndBeat <= LeadInMinBeats;
        if (closeToPrevious || leftBeats <= 0 || leftBeats > windowBeats)
        {
            return null;
        }

        return leftBeats / windowBeats;
    }
}
