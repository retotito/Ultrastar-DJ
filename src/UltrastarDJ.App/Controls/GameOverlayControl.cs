using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using UltrastarDJ.App.Game;
using UltrastarDJ.Core.Game;
using UltrastarDJ.Core.Songs;
using UltrastarDJ.Core.Timing;

namespace UltrastarDJ.App.Controls;

/// <summary>
/// Draws the game on top of the video: one note lane per player (target bars, sung fill, playhead) — or none when
/// no player is assigned to this beamer (lyrics only, karaoke without scoring) —
/// the lyrics bar with syllable sweep and lead-in, a progress line and PERFECT flashes.
/// Geometry per phrase is cached; per frame only fills, playhead and sweep are computed.
/// </summary>
public sealed class GameOverlayControl : Control
{
    public static readonly StyledProperty<GameScene?> SceneProperty = AvaloniaProperty.Register<GameOverlayControl, GameScene?>(nameof(Scene));
    public static readonly StyledProperty<bool> IsRunningProperty = AvaloniaProperty.Register<GameOverlayControl, bool>(nameof(IsRunning));
    public static readonly StyledProperty<bool> ShowPianoRollLinesProperty = AvaloniaProperty.Register<GameOverlayControl, bool>(nameof(ShowPianoRollLines), true);
    public static readonly StyledProperty<NoteBarStyle> NoteBarStyleProperty = AvaloniaProperty.Register<GameOverlayControl, NoteBarStyle>(nameof(NoteBarStyle));
    /// <summary>Settings → Lyrics size: share of the screen height for the current line.</summary>
    public static readonly StyledProperty<LyricsSize> LyricsSizeProperty = AvaloniaProperty.Register<GameOverlayControl, LyricsSize>(nameof(LyricsSize));
    /// <summary>Slow computers (Settings → Reduce effects): no glows, sparkles, star bursts or golden shimmer — hits still show by their border.</summary>
    public static readonly StyledProperty<bool> ReduceEffectsProperty = AvaloniaProperty.Register<GameOverlayControl, bool>(nameof(ReduceEffects));

    private static readonly FontFamily Font = FontFamily.Parse("fonts:Inter#Inter");
    private static readonly Typeface Regular = new(Font, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface Bold = new(Font, FontStyle.Normal, FontWeight.Bold);
    // How long after its beat a sung pitch still settles in the mic pipeline's smoothing.
    private const double PitchSettleMs = 100;
    private static readonly IBrush LyricsBackdrop = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0));
    private static readonly IBrush LyricsText = Brushes.White;
    private static readonly IBrush LyricsNext = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush LeadIn = new SolidColorBrush(Color.Parse("#4F8EF7"));
    private static readonly IBrush PianoLine = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush TimePill = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush ProgressTrack = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

    private const double ProgressBarH = 6;
    private const double LeadInSec = 3.0;
    // Gap between the bottom of the lyrics / time pills and the progress bar.
    private const double AboveBar = 8;
    // Room above the current line for the lead-in bar (drawn 10 px above it, 6 px high) plus a little air.
    private const double LeadInRoom = 22;

    // ── Note bar look (prototype NoteLane.svelte) ──
    private sealed record BarLook(IBrush Background);
    private static readonly BarLook WhiteBars = new(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)));
    private static readonly BarLook BlackBars = new(new SolidColorBrush(Color.FromArgb(115, 0, 0, 0)));
    private static readonly Color Gold = Color.FromRgb(255, 210, 60);
    private static readonly IBrush GoldBarBg = new SolidColorBrush(Gold, 0.2);
    // Every bar's outer border: the player's colour, the correct pulse, a lit rap / freestyle note's flare.
    private const double BorderPx = 3;
    // A subtle dark shadow outside every bar (off with Reduce effects); transparent inside, so it does not darken the
    // see-through bar.
    private static readonly BoxShadows DarkShadow = new(new BoxShadow { Blur = 10, Color = Color.FromArgb(140, 0, 0, 0) });
    // Golden: a thin gold line inside the player's border (the border itself says who sings), clear of it.
    private const double GoldInset = BorderPx + 1;
    private static readonly Pen GoldInnerPen = new(new SolidColorBrush(Gold, 0.9), 1.5);
    private static readonly IBrush BadgeBg = new SolidColorBrush(Colors.Black, 0.6);
    private static readonly IBrush GoldBadge = new SolidColorBrush(Gold);
    private static readonly IBrush SyllableShadow = new SolidColorBrush(Colors.Black, 0.6);
    // Correct pulse: 0.5 s, peak at 40 % (prototype keyframes note-correct-pulse / -golden, rap-border-glow).
    private const double PulseSec = 0.5;

    // One redraw per display refresh while the game runs (TopLevel.RequestAnimationFrame), not a free-running timer:
    // frames land evenly on vsync, so the gliding fill and lyrics sweep move without judder.
    private bool _animating;
    private readonly Dictionary<int, PhraseCache> _phraseCache = [];
    private readonly Dictionary<int, LyricLine?> _shownLine = [];

    static GameOverlayControl()
    {
        AffectsRender<GameOverlayControl>(SceneProperty, ReduceEffectsProperty, LyricsSizeProperty);
        IsRunningProperty.Changed.AddClassHandler<GameOverlayControl>((c, _) => c.UpdateTimer());
        SceneProperty.Changed.AddClassHandler<GameOverlayControl>((c, _) => { c._phraseCache.Clear(); c._shownLine.Clear(); c.UpdateTimer(); });
    }

    public GameOverlayControl()
    {
    }

    public GameScene? Scene { get => GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    public bool IsRunning { get => GetValue(IsRunningProperty); set => SetValue(IsRunningProperty, value); }
    public bool ShowPianoRollLines { get => GetValue(ShowPianoRollLinesProperty); set => SetValue(ShowPianoRollLinesProperty, value); }
    public NoteBarStyle NoteBarStyle { get => GetValue(NoteBarStyleProperty); set => SetValue(NoteBarStyleProperty, value); }
    public bool ReduceEffects { get => GetValue(ReduceEffectsProperty); set => SetValue(ReduceEffectsProperty, value); }
    public LyricsSize LyricsSize { get => GetValue(LyricsSizeProperty); set => SetValue(LyricsSizeProperty, value); }

    private void RequestFrame()
        => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(now =>
        {
            if (_animating)
            {
                // How evenly frames come (FrameMonitor): a computer that cannot keep up gets the Reduce effects hint.
                if (_lastFrame is { } last)
                {
                    FrameMonitor.Record((now - last).TotalMilliseconds);
                }

                _lastFrame = now;
                InvalidateVisual();
                RequestFrame();
            }
        });

    private TimeSpan? _lastFrame;

    private void UpdateTimer()
    {
        if (IsRunning && Scene is not null && IsAttachedToVisualTree())
        {
            if (!_animating)
            {
                _animating = true;
                RequestFrame();
            }
        }
        else
        {
            _animating = false;
            _lastFrame = null;
            InvalidateVisual();
        }
    }

    private bool IsAttachedToVisualTree() => _attached;

    private bool _attached;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        _animating = false;
    }

    // ── Layout ──────────────────────────────────────────────────────────

    public override void Render(DrawingContext context)
    {
        DrawingContext ctx = context;
        GameScene? scene = Scene;
        if (scene is null)
        {
            return;
        }

        Rect bounds = new(Bounds.Size);
        double pos = scene.PositionSec();
        double beat = scene.Session.BeatAt(pos);
        // Bottom strip: progress bar flush with the bottom edge; above it one backdrop holding the lyrics (anchored
        // to the bar) and the elapsed / remaining pills at its sides.
        // Font sizes follow the screen; the lyrics strip is exactly as high as its content (lead-in bar, current line,
        // next line, gap to the progress bar) so no empty band sits above the words.
        // The current line a share of the screen height (Settings → Lyrics size; Normal = UltraStar Deluxe's 6 %), no
        // cap — a fixed cap made it tiny on big screens; too-wide lines shrink to fit. The preview 70 % of it.
        double mainSize = Math.Max(16, bounds.Height * LyricsHeightShare(LyricsSize));
        double nextSize = mainSize * 0.7;
        double lyricsH = LeadInRoom + mainSize * 1.35 + nextSize * 1.3 + AboveBar;
        double timeSize = Math.Clamp(bounds.Height * 0.022, 13, 22);
        Rect bar = new(0, bounds.Height - ProgressBarH, bounds.Width, ProgressBarH);
        Rect lyricsArea = new(0, bar.Y - lyricsH, bounds.Width, lyricsH);

        lock (scene.Sync)
        {
            CollectVoices(scene, beat, pos);
            // Both voices of a duet on this display: like UltraStar Deluxe, voice 1's lyrics on a strip at the top,
            // voice 2's at the bottom, each with its line and the next — always there, full size; the lanes between.
            bool split = _voices.Count == 2;
            Rect topArea = new(0, 0, bounds.Width, split ? lyricsH : 0);
            Rect lanesArea = new(0, topArea.Bottom, bounds.Width, lyricsArea.Y - topArea.Bottom);

            int n = scene.Players.Count;
            if (n > 0)
            {
                // Voice 1's singer on top, next to its lyrics.
                bool swap = n == 2 && VoiceIndex(scene, scene.Players[0]) > VoiceIndex(scene, scene.Players[1]);
                // A lone singer's lane is no taller than one of two, centred: stretched over the whole height an octave
                // jump sent the eyes across the screen; this way every screen has the same note spacing.
                double laneH = lanesArea.Height / Math.Max(n, 2);
                double laneTop = lanesArea.Y + (lanesArea.Height - laneH * n) / 2;
                for (int i = 0; i < n; i++)
                {
                    ScenePlayer p = scene.Players[swap ? n - 1 - i : i];
                    Rect lane = new(lanesArea.X, laneTop + i * laneH, lanesArea.Width, laneH);
                    DrawLane(ctx, lane.Deflate(new Thickness(24, 12)), scene, p, beat, pos, n, label: !split);
                }
            }

            double rest = RestBeats(scene.Session.Song);
            bool duet = IsDuet(scene.Session.Song);
            double bpm = scene.Session.Song.Bpm;
            ctx.FillRectangle(LyricsBackdrop, new Rect(0, lyricsArea.Y, bounds.Width, lyricsH + ProgressBarH));
            if (split)
            {
                ctx.FillRectangle(LyricsBackdrop, topArea);
                DrawLyrics(ctx, topArea, _voices[0], beat, bpm, rest, duet, mainSize, nextSize, ref _lyricsTop);
                DrawLyrics(ctx, lyricsArea, _voices[1], beat, bpm, rest, duet, mainSize, nextSize, ref _lyrics);
                // Each singer's name, score and mic meter inside their lyrics strip, next to their lane — voice 1's at
                // the foot of the top strip, voice 2's at the head of the bottom one; always there, also while resting.
                if (n == 2)
                {
                    bool swap = VoiceIndex(scene, scene.Players[0]) > VoiceIndex(scene, scene.Players[1]);
                    double labelSize = LabelSize((lanesArea.Height / n) - 24);
                    DrawPlayerLabel(ctx, scene, scene.Players[swap ? 1 : 0], labelSize, 24, topArea.Bottom - LabelInset, above: true);
                    DrawPlayerLabel(ctx, scene, scene.Players[swap ? 0 : 1], labelSize, 24, lyricsArea.Y + LabelInset, above: false);
                }
            }
            else if (_voices.Count == 1)
            {
                DrawLyrics(ctx, lyricsArea, _voices[0], beat, bpm, rest, duet, mainSize, nextSize, ref _lyrics);
            }

            // Always the lead-in blue: the bar is the song's progress, not who sings (it changed colour with the voice).
            DrawTimes(ctx, lyricsArea, bar, scene, LeadIn, timeSize);
            // After every mic meter (lanes and duet labels): each falls by the time since the last frame.
            AdvanceMeterClock();
        }
    }

    /// <summary>
    /// Prototype's SongProgress: elapsed (left) and remaining (right) in pills, the bar under them. Times come from
    /// <see cref="SongTimeline"/> (#START, #END, #GAP, #VIDEOGAP and the media length are already in it).
    /// </summary>
    private void DrawTimes(DrawingContext ctx, Rect lyricsArea, Rect bar, GameScene scene, IBrush fill, double size)
    {
        ctx.FillRectangle(ProgressTrack, bar);
        if (scene.Timeline is not { } timeline)
        {
            return;
        }

        double t = scene.ClockSec();
        ctx.FillRectangle(fill, bar.WithWidth(bar.Width * timeline.Fraction(t)));

        const double side = 24;
        double y = bar.Y - AboveBar - size * 1.6;
        FormattedText elapsed = Pill(ref _elapsedText, timeline.Elapsed(t), size);
        DrawPill(ctx, elapsed, size, new Point(lyricsArea.X + side, y), alignRight: false);
        DrawPill(ctx, Pill(ref _remainingText, timeline.Remaining(t), size), size, new Point(lyricsArea.Right - side, y), alignRight: true);
        // Slowed down to practise: the singers see why ("0.75×" next to the elapsed time).
        if (Math.Abs(scene.Session.Speed - 1) > 0.001)
        {
            double elapsedWidth = elapsed.Width + size * 1.2;
            DrawPill(ctx, SpeedPill(scene.Session.Speed, size), size, new Point(lyricsArea.X + side + elapsedWidth + size * 0.5, y), alignRight: false);
        }
    }

    private (double Speed, double Size, FormattedText Text)? _speedText;

    private FormattedText SpeedPill(double speed, double size)
    {
        if (_speedText is not { } c || c.Speed != speed || c.Size != size)
        {
            _speedText = c = (speed, size, new FormattedText(Services.PlaybackService.SpeedLabel(speed), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Regular, size, LyricsText));
        }

        return c.Text;
    }


    // Time pill texts change once a second: rebuilt only then.
    private (int Sec, double Size, FormattedText Text)? _elapsedText;
    private (int Sec, double Size, FormattedText Text)? _remainingText;

    private static FormattedText Pill(ref (int Sec, double Size, FormattedText Text)? cache, double seconds, double size)
    {
        int sec = (int)Math.Floor(seconds);
        if (cache is not { } c || c.Sec != sec || c.Size != size)
        {
            cache = c = (sec, size, new FormattedText(Clock(sec), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Regular, size, LyricsText));
        }

        return c.Text;
    }

    private static void DrawPill(DrawingContext ctx, FormattedText ft, double size, Point at, bool alignRight)
    {
        double w = ft.Width + size * 1.2;
        double h = size * 1.6;
        Rect pill = new(alignRight ? at.X - w : at.X, at.Y, w, h);
        ctx.DrawRectangle(TimePill, null, new RoundedRect(pill, h / 2));
        ctx.DrawText(ft, new Point(pill.X + (w - ft.Width) / 2, pill.Y + (h - ft.Height) / 2));
    }

    private static string Clock(int s) => $"{s / 60}:{s % 60:00}";

    // ── Note lane ───────────────────────────────────────────────────────

    // label: the player's name, score and mic meter at the lane's top left (always, also while the lane is empty); off
    // when the duet layout puts them into the lyrics strips.
    private void DrawLane(DrawingContext ctx, Rect lane, GameScene scene, ScenePlayer player, double beat, double pos, int playersOnScreen, bool label = true)
    {
        LaneState state = scene.Lanes[player.Id];
        bool plain = ReduceEffects;
        // What this player's mic is singing now (song beat − mic delay): the sung fill grows up to it, like the scorer.
        double sungBeat = scene.Session.SungBeatAt(pos, player.Id);
        // Pages turn at the line breaks (UltraStar Deluxe), but never before the mic has caught up with the last note
        // (plus the pitch smoothing), so a Bluetooth speaker's long delay still fills it.
        double extend = MicExtendBeats(scene, player.Id, beat, pos);
        LyricLine? line = NoteLaneGeometry.ActiveLine(state.Track, beat, extend, RestBeats(scene.Session.Song));
        LogPageTurn(scene, player.Id, line, sungBeat);
        double labelSize = LabelSize(lane.Height);
        if (label)
        {
            DrawPlayerLabel(ctx, scene, player, labelSize, lane.X, lane.Y - 4, above: false);
        }

        if (line is null)
        {
            return;
        }

        int rows = NoteLaneGeometry.RowCount(playersOnScreen);
        PhraseCache cache = GetPhraseCache(player.Id, line, rows);
        double rowH = lane.Height / rows;
        // Prototype sizes: ≤ 2 players per beamer 16 rows, bars ≥ 40 px, radius 8; 3–4 players 12 rows, ≥ 28 px, radius 4.
        double barH = Math.Max(rowH * 0.8, playersOnScreen <= 2 ? 40 : 28);
        double radius = playersOnScreen <= 2 ? 8 : 4;
        BarLook look = NoteBarStyle == NoteBarStyle.Black ? BlackBars : WhiteBars;
        PlayerPaint paint = Paint(player.Color);

        PlayerScorer scorer = scene.Session.Scorer(player.Id);

        // A stave, as in UltraStar Deluxe (a semitone = half a line spacing): a line through the middle of every second
        // semitone row, so notes sit alternately on a line and in the space between two — never "just above / below".
        if (ShowPianoRollLines)
        {
            for (int r = 0; r < rows; r += 2)
            {
                double y = Math.Round(lane.Y + (r + 0.5) * rowH);
                ctx.FillRectangle(PianoLine, new Rect(lane.X, y, lane.Width, 1));
            }
        }

        // First every bar's subtle dark shadow, so bars read on bright video — all before any bar, so a neighbour's
        // shadow never lies over a bar close beside it. (A dark outline as well was tried: it worked, but looked heavy.)
        if (!plain)
        {
            foreach (NoteBox box in cache.Boxes)
            {
                RoundedRect edge = new RoundedRect(BoxRect(box, lane, rowH, barH), radius).Inflate(BorderPx / 2, BorderPx / 2);
                ctx.DrawRectangle(Brushes.Transparent, null, edge, DarkShadow);
            }
        }

        // Bars with their correct fill inside, syllable and badge.
        foreach (NoteBox box in cache.Boxes)
        {
            Rect rect = BoxRect(box, lane, rowH, barH);
            RoundedRect rr = new(rect, radius);
            DrawBar(ctx, rr, box.Note, paint, state, scorer, beat, pos, look, plain);
            if (!HasFill(box.Note))
            {
                if (box.Note.Type == NoteType.RapGolden && !plain && state.LitAt.ContainsKey(box.Note.StartBeat))
                {
                    ScoreEffects.DrawGoldenSparkles(ctx, rect, rect.X, rect.Right, pos, box.Note.StartBeat, null);
                }

                DrawSyllable(ctx, box, rect);
                DrawBadge(ctx, box.Note, rect, state);
                if (!plain)
                {
                    DrawNoteStars(ctx, box.Note, rect, scorer, sungBeat, pos, scene.Session.Song.Bpm);
                }

                continue;
            }

            // The fill stays inside the border (the stroke's inner half lies within the bar's edge).
            using (ctx.PushClip(rr.Deflate(BorderPx / 2, BorderPx / 2)))
            {
                IBrush fill = paint.Fill;
                foreach ((double from, double to, BeatResult result) in SungSegments(box.Note, state, sungBeat))
                {
                    if (result.Correct)
                    {
                        ctx.FillRectangle(fill, new Rect(BeatX(lane, cache, from), rect.Y, Math.Max(2, BeatX(lane, cache, to) - BeatX(lane, cache, from)), rect.Height));
                    }
                }
            }

            if (box.Note.Type == NoteType.Golden && !plain)
            {
                foreach ((double from, double to, BeatResult result) in SungSegments(box.Note, state, sungBeat))
                {
                    if (result.Correct)
                    {
                        // The segment ending at the sung beat is being hit right now: its edge twinkles.
                        bool hitting = sungBeat < box.Note.EndBeat && Math.Abs(to - sungBeat) < 0.001;
                        double x1 = BeatX(lane, cache, to);
                        ScoreEffects.DrawGoldenSparkles(ctx, rect, BeatX(lane, cache, from), x1, pos, box.Note.StartBeat + (int)from, hitting ? x1 : null);
                    }
                }
            }

            DrawSyllable(ctx, box, rect);
            DrawBadge(ctx, box.Note, rect, state);
            if (!plain)
            {
                DrawNoteStars(ctx, box.Note, rect, scorer, sungBeat, pos, scene.Session.Song.Bpm);
            }
        }

        // Wrong pitch: the player's colour at half strength, on the row actually sung (above the bars).
        IBrush wrong = paint.Wrong;
        foreach (NoteBox box in cache.Boxes)
        {
            if (!HasFill(box.Note))
            {
                continue;
            }

            foreach ((double from, double to, BeatResult result) in SungSegments(box.Note, state, sungBeat))
            {
                if (!result.Correct)
                {
                    int row = NoteLaneGeometry.PitchToRow((int)Math.Round(result.RowPitch), cache.AvgPitch, rows);
                    double x0 = BeatX(lane, cache, from);
                    Rect r = new(x0, lane.Y + row * rowH + (rowH - barH) / 2, Math.Max(2, BeatX(lane, cache, to) - x0), barH);
                    ctx.DrawRectangle(wrong, null, new RoundedRect(r, radius));
                }
            }
        }

        // End of a phrase: the 100 % star burst, then the rating word above everything (USDX, see ScoreEffects).
        if (scene.Ratings.TryGetValue(player.Id, out PhraseResult rated))
        {
            if (!plain)
            {
                ScoreEffects.DrawBurst(ctx, lane, rated, pos, paint.StarHalo);
            }

            _effects.DrawRating(ctx, lane, rated, pos, paint.TextGlow);
        }
    }

    // ── Mic meter: five bars after the name, so a singer sees their mic works ──
    private const int MeterBars = 5;
    // Bars fall back at this rate (full height per second × 2.5): quick, but readable like a mixer meter.
    private const double MeterFallPerSec = 2.5;
    // Each bar moves at its own pace so the meter looks alive; driven by loudness only (no FFT on the audio thread).
    private static readonly (double Speed, double Phase)[] MeterWobble = [(9.1, 0.0), (12.7, 1.3), (7.9, 2.1), (11.3, 0.7), (8.6, 2.8)];
    private readonly Dictionary<int, double[]> _meter = [];
    private readonly System.Diagnostics.Stopwatch _meterClock = System.Diagnostics.Stopwatch.StartNew();
    private double _meterLastSec;

    /// <summary>Bars as tall as the name's capitals, standing on its baseline; dots when the mic is silent.</summary>
    private static double MicMeterWidth(double fontSize)
    {
        double w = Math.Max(2, fontSize * 0.13);
        return MeterBars * w + (MeterBars - 1) * w * 0.7;
    }

    // How far a duet singer's label sits inside its lyrics strip.
    private const double LabelInset = 10;

    private static double LabelSize(double laneHeight) => Math.Max(14, laneHeight * 0.06);

    /// <summary>
    /// The mic meter, then "Name   score" (after the label the meter moved whenever the score got a digit wider), from
    /// <paramref name="x"/>; its top at <paramref name="y"/>, or its bottom when <paramref name="above"/>.
    /// </summary>
    private void DrawPlayerLabel(DrawingContext ctx, GameScene scene, ScenePlayer player, double labelSize, double x, double y, bool above)
    {
        PlayerScorer scorer = scene.Session.Scorer(player.Id);
        if (!_labels.TryGetValue(player.Id, out (int Score, double Size, FormattedText Text) lab) || lab.Score != scorer.Score || lab.Size != labelSize)
        {
            lab = (scorer.Score, labelSize, new FormattedText($"{player.Name}   {scorer.Score}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, labelSize, player.Brush));
            _labels[player.Id] = lab;
        }

        FormattedText label = lab.Text;
        double top = above ? y - label.Height : y;
        DrawMicMeter(ctx, new Point(x, top + label.Baseline), labelSize, player, scene.MicActivity(player.Id));
        ctx.DrawText(label, new Point(x + MicMeterWidth(labelSize) + labelSize * 0.5, top));
    }

    private void DrawMicMeter(DrawingContext ctx, Point baseline, double fontSize, ScenePlayer player, double activity)
    {
        if (!_meter.TryGetValue(player.Id, out double[]? bars))
        {
            bars = new double[MeterBars];
            _meter[player.Id] = bars;
        }

        double now = _meterClock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _meterLastSec, 0, 0.1);
        double capHeight = fontSize * 0.72;
        double w = Math.Max(2, fontSize * 0.13);
        double gap = w * 0.7;
        for (int i = 0; i < MeterBars; i++)
        {
            (double speed, double phase) = MeterWobble[i];
            double target = activity * (0.55 + 0.45 * (0.5 + 0.5 * Math.Sin(now * speed + phase)));
            bars[i] = target >= bars[i] ? target : Math.Max(target, bars[i] - MeterFallPerSec * dt);
            double h = Math.Max(w, capHeight * bars[i]);
            Rect r = new(baseline.X + i * (w + gap), baseline.Y - h, w, h);
            ctx.DrawRectangle(player.Brush, null, new RoundedRect(r, w / 2));
        }
    }

    // One clock step per frame for all lanes (DrawMicMeter runs once per player).
    private void AdvanceMeterClock() => _meterLastSec = _meterClock.Elapsed.TotalSeconds;

    /// <summary>Any voice recorded on the note (freestyle ticks carry their beat when the mic is not silent).</summary>
    private static bool Heard(Note note, LaneState state)
    {
        for (int b = note.StartBeat; b < note.EndBeat; b++)
        {
            if (state.Results.ContainsKey(b))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Rap shows a hit on its border only (any voice counts, so a fill would just paint the whole bar);
    /// freestyle is not scored. Prototype NoteLane: neither gets a sung fill.
    /// </summary>
    private static bool HasFill(Note note) => !note.IsRap && note.Type != NoteType.Freestyle;

    /// <summary>USDX perfect note: every beat right, and the mic is past its end (not while it is still sung).</summary>
    // Normal and rap notes flash once when sung perfectly; golden ones (and golden rap) keep their twinkling stars.
    private static void DrawNoteStars(DrawingContext ctx, Note note, Rect rect, PlayerScorer scorer, double sungBeat, double pos, double bpm)
    {
        if (sungBeat < note.EndBeat || !scorer.IsNotePerfect(note))
        {
            return;
        }

        bool hasBadge = note.IsRap || note.Type == NoteType.Golden;
        if (note.Type is NoteType.Normal or NoteType.Rap)
        {
            ScoreEffects.DrawNoteFlash(ctx, rect, BeatMath.BeatsToMs(bpm, sungBeat - note.EndBeat) / 1000, hasBadge);
        }
        else
        {
            ScoreEffects.DrawNoteStars(ctx, rect, pos, note.StartBeat, hasBadge);
        }
    }

    private static double BeatX(Rect lane, PhraseCache cache, double beat) => lane.X + lane.Width * (beat - cache.PhraseStart) / cache.PhraseBeats;

    // Reused per call (each caller iterates the result before the next call): no list per note per frame.
    private static readonly List<(double From, double To, BeatResult Result)> SegmentBuffer = [];

    /// <summary>
    /// Sung segments of one note: consecutive scored beats with the same verdict (and, when wrong, the same row).
    /// The beat being sung right now ends at the continuous <paramref name="sungBeat"/> instead of its whole-beat
    /// end (USDX SingDrawPlayerLine: right − (1 − frac(MidBeatD))) — the edge glides instead of jumping per beat.
    /// </summary>
    private static List<(double From, double To, BeatResult Result)> SungSegments(Note note, LaneState state, double sungBeat)
    {
        List<(double From, double To, BeatResult Result)> list = SegmentBuffer;
        list.Clear();
        int segStart = -1;
        BeatResult seg = default;
        for (int b = note.StartBeat; b <= note.EndBeat; b++)
        {
            bool has = b < note.EndBeat && state.Results.TryGetValue(b, out _);
            BeatResult cur = has ? state.Results[b] : default;
            bool same = has && segStart >= 0 && cur.Correct == seg.Correct && (cur.Correct || Math.Abs(cur.RowPitch - seg.RowPitch) < 0.5);
            if (!same)
            {
                if (segStart >= 0)
                {
                    double end = Math.Floor(sungBeat) == b - 1 ? Math.Max(b - 1, sungBeat) : b;
                    list.Add((segStart, end, seg));
                }

                segStart = has ? b : -1;
                seg = cur;
            }
        }

        return list;
    }

    /// <summary>One target bar in the prototype's look, with its effects (timestamps kept in <see cref="LaneState"/>).</summary>
    private static void DrawBar(DrawingContext ctx, RoundedRect rr, Note note, PlayerPaint paint, LaneState state, PlayerScorer scorer,
        double beat, double pos, BarLook look, bool plain)
    {
        bool correct = note.IsScorable && note.LengthBeats > 0 && scorer.CorrectBeats(note) * 2 >= note.LengthBeats;
        if (correct)
        {
            state.CorrectSince.TryAdd(note.StartBeat, pos);
        }

        switch (note.Type)
        {
            case NoteType.Golden:
                // Golden: the player's border and glow (who sings), a shimmering gold tint and a gold line inside it
                // (what it is); the sung fill is the player's colour with gold sparkles.
                using (ctx.PushOpacity(plain ? 1 : 0.875 + 0.125 * Math.Sin(2 * Math.PI * pos / 1.4)))
                {
                    ctx.DrawRectangle(GoldBarBg, null, rr);
                }

                ctx.DrawRectangle(Brushes.Transparent, paint.Border, rr, Halo(paint.Glow, plain));
                ctx.DrawRectangle(null, GoldInnerPen, rr.Deflate(GoldInset, GoldInset));

                if (correct)
                {
                    DrawPulse(ctx, rr, Color.FromRgb(255, 215, 0), pos - state.CorrectSince[note.StartBeat], golden: true, plain);
                }

                break;

            case NoteType.Rap or NoteType.RapGolden:
                // Rap: lit by a hit (any voice in the note counts).
                if (scorer.CorrectBeats(note) > 0)
                {
                    state.LitAt.TryAdd(note.StartBeat, pos);
                }

                DrawLit(ctx, rr, paint, look, note, state, pos, plain, freestyle: false);
                break;

            case NoteType.Freestyle:
                // Freestyle: not scored — the player's voice alone lights it, like a rap hit.
                if (Heard(note, state))
                {
                    state.LitAt.TryAdd(note.StartBeat, pos);
                }

                DrawLit(ctx, rr, paint, look, note, state, pos, plain, freestyle: true);
                break;

            default:
                // Normal: see-through (white or black style), border tinted with the player's colour, soft glow.
                // No white flash once ≥ 50 % is right (tried): it took the player's colour off the border and drew the eye.
                ctx.DrawRectangle(look.Background, paint.Border, rr, Halo(paint.Glow, plain));

                break;
        }
    }

    /// <summary>≥ 50 % correct: the border flares (peak at 40 % of 0.5 s) and settles to a lasting glow.</summary>
    private static void DrawPulse(DrawingContext ctx, RoundedRect rr, Color color, double sinceSec, bool golden, bool plain)
    {
        double t = Math.Clamp(sinceSec / PulseSec, 0, 1);
        if (t >= 1)
        {
            ctx.DrawRectangle(Brushes.Transparent, golden ? SettledGold : SettledWhite, rr, Halo(golden ? SettledGoldGlow : SettledWhiteGlow, plain));
            return;
        }

        (double border, double glow, double blur) = t < 0.4
            ? (Lerp(0.6, 1, t / 0.4), Lerp(0, golden ? 0.75 : 0.5, t / 0.4), Lerp(0, golden ? 14 : 10, t / 0.4))
            : (Lerp(1, golden ? 0.9 : 0.7, (t - 0.4) / 0.6), Lerp(golden ? 0.75 : 0.5, golden ? 0.4 : 0.25, (t - 0.4) / 0.6), Lerp(golden ? 14 : 10, golden ? 8 : 6, (t - 0.4) / 0.6));
        // A transparent fill, not null: Avalonia draws no shadow for an unfilled shape (the glow never showed).
        ctx.DrawRectangle(Brushes.Transparent, new Pen(new SolidColorBrush(color, border), BorderPx), rr, plain ? default : GlowOf(color, glow, blur));
    }

    private static void DrawSyllable(DrawingContext ctx, NoteBox box, Rect rect)
    {
        if (box.Label is not { } text || rect.Width <= text.Width + 6)
        {
            return;
        }

        Point at = new(rect.X + (rect.Width - text.Width) / 2, rect.Y + (rect.Height - text.Height) / 2);
        ctx.DrawText(box.Shadow!, at + new Point(0, 1));
        ctx.DrawText(text, at);
    }


    /// <summary>
    /// Rap and freestyle: the player's border and glow like every note (who sings); the inside says what it is — rap
    /// diagonal stripes ("speak, no pitch"), freestyle dots ("free, not scored"), both in the player's colour. Lit
    /// (<see cref="LaneState.LitAt"/>: a rap hit, a voice on a freestyle note) the whole bar fills with the player's
    /// colour (freestyle lighter: it is not scored), fading in (ease-out) while the glow flares and settles like the
    /// correct pulse — they have no sung fill to follow the voice. Golden rap adds golden's gold line inside the border.
    /// </summary>
    private static void DrawLit(DrawingContext ctx, RoundedRect rr, PlayerPaint paint, BarLook look, Note note, LaneState state, double pos,
        bool plain, bool freestyle)
    {
        bool golden = note.Type == NoteType.RapGolden;
        ctx.DrawRectangle(look.Background, null, rr);
        bool lit = state.LitAt.TryGetValue(note.StartBeat, out double litAt);
        double k = lit ? Math.Clamp((pos - litAt) / PulseSec, 0, 1) : 0;
        double fullFill = freestyle ? PlayerPaint.WashOpacity : PlayerPaint.LitOpacity;
        if (lit)
        {
            ctx.DrawRectangle(k >= 1 ? (freestyle ? paint.Wash : paint.Lit) : new SolidColorBrush(paint.Color, fullFill * (1 - (1 - k) * (1 - k))), null, rr);
        }

        using (ctx.PushClip(rr))
        {
            if (freestyle)
            {
                DrawDots(ctx, rr.Rect, lit ? paint.DotOnFill : paint.Dot);
            }
            else
            {
                DrawStripes(ctx, rr.Rect, lit ? paint.StripeOnFill : paint.Stripe);
            }
        }

        if (!lit || k >= 1)
        {
            ctx.DrawRectangle(Brushes.Transparent, paint.Border, rr, Halo(lit ? paint.SettledGlow : paint.Glow, plain));
        }
        else
        {
            (double border, double glow, double blur) = k < 0.4
                ? (Lerp(0.5, 1, k / 0.4), Lerp(0, 0.85, k / 0.4), Lerp(0, 18, k / 0.4))
                : (Lerp(1, 0.8, (k - 0.4) / 0.6), Lerp(0.85, 0.35, (k - 0.4) / 0.6), Lerp(18, 6, (k - 0.4) / 0.6));
            ctx.DrawRectangle(Brushes.Transparent, new Pen(new SolidColorBrush(paint.Color, border), BorderPx), rr, plain ? default : GlowOf(paint.Color, glow, blur));
        }

        if (golden)
        {
            ctx.DrawRectangle(null, GoldInnerPen, rr.Deflate(GoldInset, GoldInset));
        }
    }

    private const double StripeStep = 12;
    private const double DotStep = 10;

    // 45° lines across the bar (clipped by the caller).
    private static void DrawStripes(DrawingContext ctx, Rect r, Pen pen)
    {
        for (double x = r.X - r.Height; x < r.Right; x += StripeStep)
        {
            ctx.DrawLine(pen, new Point(x, r.Bottom), new Point(x + r.Height, r.Y));
        }
    }

    // Two rows of dots, at a quarter and three quarters of the height (the syllable sits in the middle).
    private static void DrawDots(DrawingContext ctx, Rect r, IBrush brush)
    {
        double radius = Math.Max(1.2, r.Height * 0.04);
        for (int row = 0; row < 2; row++)
        {
            double y = r.Y + r.Height * (row == 0 ? 0.25 : 0.75);
            double offset = row == 0 ? 0 : DotStep / 2;
            for (double x = r.X + DotStep / 2 + offset; x < r.Right - 2; x += DotStep)
            {
                ctx.DrawEllipse(brush, null, new Point(x, y), radius, radius);
            }
        }
    }

    /// <summary>"R" (rap; golden rap: a gold R), "F" (freestyle), a gold "★" (golden) above the bar's right end.</summary>
    private static readonly Dictionary<(string, IBrush), FormattedText> Badges = [];

    private static void DrawBadge(DrawingContext ctx, Note note, Rect rect, LaneState state)
    {
        (string? mark, IBrush? brush) = note.Type switch
        {
            // The type's letter, always the same colour: white, a gold R for golden rap (the bar itself shows the hit).
            NoteType.Rap => ("R", Brushes.White),
            NoteType.RapGolden => ("R", GoldBadge),
            NoteType.Freestyle => ("F", Brushes.White),
            NoteType.Golden => ("★", GoldBadge),
            _ => (null, null),
        };
        if (mark is null)
        {
            return;
        }

        if (!Badges.TryGetValue((mark, brush!), out FormattedText? ft))
        {
            ft = new FormattedText(mark, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, 12, brush!);
            Badges[(mark, brush!)] = ft;
        }

        Rect bg = new(rect.Right - 3 - ft.Width - 4, rect.Y - 2 - ft.Height - 2, ft.Width + 4, ft.Height + 2);
        ctx.DrawRectangle(BadgeBg, null, new RoundedRect(bg, 2));
        ctx.DrawText(ft, new Point(bg.X + 2, bg.Y + 1));
    }

    /// <summary>No glow when the DJ reduced effects: blurred shadows are the costliest thing a display draws.</summary>
    private static BoxShadows Halo(BoxShadows glow, bool plain) => plain ? default : glow;

    /// <summary>
    /// A CSS <c>box-shadow: 0 0 blur color</c> as the prototype wrote it. One Avalonia shadow with the same numbers is
    /// far fainter than the browser's (the settled rap and correct glows were all but invisible), so it is drawn as
    /// two: a tight bright one hugging the border and a wide soft one — the smooth halo the Tauri app had.
    /// </summary>
    private static BoxShadows GlowOf(Color color, double alpha, double blur)
    {
        Color Tint(double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), color.R, color.G, color.B);
        return new(new BoxShadow { Blur = blur * 0.7, Color = Tint(alpha * 2.5) }, [new BoxShadow { Blur = blur * 2.2, Color = Tint(alpha * 1.4) }]);
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;

    /// <summary>Everything a lane draws in a player's colour, built once per colour (no per-frame brushes or pens).</summary>
    private sealed class PlayerPaint(Color c)
    {
        // A lit rap note: a little below the sung fill (0.85) — the whole bar lights at once, the syllable stays
        // readable. A lit freestyle note lighter still: it is not scored.
        public const double LitOpacity = 0.7;
        public const double WashOpacity = 0.45;
        public Color Color { get; } = c;
        public IBrush Fill { get; } = new SolidColorBrush(c, 0.85);
        public IBrush Lit { get; } = new SolidColorBrush(c, LitOpacity);
        public IBrush Wash { get; } = new SolidColorBrush(c, WashOpacity);
        public Pen Stripe { get; } = new(new SolidColorBrush(c, 0.35), 3);
        public Pen StripeOnFill { get; } = new(new SolidColorBrush(Colors.Black, 0.15), 3);
        public IBrush Dot { get; } = new SolidColorBrush(c, 0.7);
        public IBrush DotOnFill { get; } = new SolidColorBrush(Colors.White, 0.35);
        public BoxShadows SettledGlow { get; } = GlowOf(c, 0.35, 6);
        public IBrush Wrong { get; } = new SolidColorBrush(c, 0.5);
        // The player's colour itself, opaque: mixed with the bars' see-through white it came out lighter than the fill.
        public Pen Border { get; } = new(new SolidColorBrush(c), BorderPx);
        public BoxShadows Glow { get; } = GlowOf(c, 0.3, 7);
        public IBrush TextGlow { get; } = new SolidColorBrush(c, 0.35);
        public IBrush StarHalo { get; } = new SolidColorBrush(c, 0.85);
    }

    private readonly Dictionary<Color, PlayerPaint> _paint = [];
    // "Name   score" per player, rebuilt when the score changes.
    private readonly Dictionary<int, (int Score, double Size, FormattedText Text)> _labels = [];
    private readonly ScoreEffects _effects = new();

    private PlayerPaint Paint(Color c) => _paint.TryGetValue(c, out PlayerPaint? p) ? p : _paint[c] = new PlayerPaint(c);

    // The settled state of the correct pulse (t ≥ 1) is constant: drawn with fixed objects.
    private static readonly Pen SettledWhite = new(new SolidColorBrush(Colors.White, 0.7), BorderPx);
    private static readonly BoxShadows SettledWhiteGlow = GlowOf(Colors.White, 0.25, 6);
    private static readonly Pen SettledGold = new(new SolidColorBrush(Color.FromRgb(255, 215, 0), 0.9), BorderPx);
    private static readonly BoxShadows SettledGoldGlow = GlowOf(Color.FromRgb(255, 215, 0), 0.4, 8);

    private static Rect BoxRect(NoteBox box, Rect lane, double rowH, double barH)
        => new(lane.X + lane.Width * box.X, lane.Y + box.Row * rowH + (rowH - barH) / 2, Math.Max(3, lane.Width * box.Width), barH);

    // In long pauses the lane rests: a line shows only 4 s before its first note (the singer still reads it before the
    // 3 s lead-in bar), a sung line stays 4 s — the intro, a solo, the outro, and a duet's waiting voice. Tried in
    // duets first; UltraStar Deluxe shows a line the whole pause.
    private const double RestMs = 4000;

    /// <summary>The rest around each line (NoteLaneGeometry.ActiveLine), solo and duet.</summary>
    private static double RestBeats(Song song) => BeatMath.MsToBeats(song.Bpm, RestMs);

    private static bool IsDuet(Song song) => song.Notes is { Count: > 1 };

    /// <summary>Which voice of the song the player sings (0 = voice 1).</summary>
    private static int VoiceIndex(GameScene scene, ScenePlayer player)
    {
        NoteTrack track = scene.Lanes[player.Id].Track;
        IReadOnlyList<NoteTrack> voices = scene.Session.Song.Notes!;
        for (int i = 0; i < voices.Count; i++)
        {
            if (ReferenceEquals(voices[i], track))
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>How far the player's mic lags behind the song, in beats, plus the pitch smoothing.</summary>
    private static double MicExtendBeats(GameScene scene, int playerId, double beat, double pos)
        => beat - scene.Session.SungBeatAt(pos, playerId) + BeatMath.MsToBeats(scene.Session.Song.Bpm, PitchSettleMs);

    // One line per page turn: how much of the last note the mic had not delivered yet (0 = the page was complete).
    private void LogPageTurn(GameScene scene, int playerId, LyricLine? line, double sungBeat)
    {
        if (_shownLine.TryGetValue(playerId, out LyricLine? before) && !ReferenceEquals(before, line) && before is not null)
        {
            double bpm = scene.Session.Song.Bpm;
            double missingMs = Math.Max(0, BeatMath.BeatsToMs(bpm, before.EndBeat - sungBeat));
            string gap = line is null ? "-" : $"{BeatMath.BeatsToMs(bpm, line.FirstNoteBeat - before.EndBeat):F0} ms";
            Serilog.Log.Debug("Page turn P{Player}: phrase ending at beat {End}, mic at beat {Sung:F1} → {Missing:F0} ms of the last note not shown, pause to the next phrase {Gap}",
                playerId, before.EndBeat, sungBeat, missingMs, gap);
        }

        _shownLine[playerId] = line;
    }

    private PhraseCache GetPhraseCache(int playerId, LyricLine line, int rows)
    {
        if (_phraseCache.TryGetValue(playerId, out PhraseCache? c) && ReferenceEquals(c.Line, line) && c.Rows == rows)
        {
            return c;
        }

        double avg = NoteLaneGeometry.AveragePitch(line);
        double phraseStart = line.FirstNoteBeat;
        double phraseBeats = Math.Max(1, line.EndBeat - phraseStart);
        List<NoteBox> boxes = [];
        foreach (Note n in line.Notes)
        {
            (double x, double w) = NoteLaneGeometry.NoteSpan(n, line);
            // One text per colour, built once: changing a FormattedText's brush makes Avalonia lay it out again, and
            // per frame that piled up font faces until macOS killed the app (see ScoreEffects).
            bool labelled = n.LengthBeats >= 2 && n.Syllable.Trim().Length > 0;
            FormattedText? label = labelled ? SyllableText(n.Syllable.Trim(), Brushes.White) : null;
            FormattedText? shadow = labelled ? SyllableText(n.Syllable.Trim(), SyllableShadow) : null;
            boxes.Add(new NoteBox(n, x, w, NoteLaneGeometry.PitchToRow(n.UsPitch, avg, rows), label, shadow));
        }

        PhraseCache cache = new(line, rows, avg, phraseStart, phraseBeats, boxes);
        _phraseCache[playerId] = cache;
        return cache;
    }

    // ── Lyrics ──────────────────────────────────────────────────────────

    // sweep: colour of the sung part of a syllable — the first player's, or the lead-in blue without players.
    // Texts of the current lyric line, built once per line and size — not per frame (each frame's garbage costs GC
    // pauses, and a GC pause stalls the audio callbacks on the same CoreAudio thread → crackling).
    // Size / Width: what it was built for (the cache key); FitSize: the font size the line got (smaller when it did not fit).
    private sealed record LyricsCache(LyricLine Line, double Size, double Width, IBrush Sweep, FormattedText[] Parts, FormattedText[] Swept, double Total, double FitSize, FormattedText? Next);
    private LyricsCache? _lyrics;
    private LyricsCache? _lyricsTop;

    // The voices this display shows lyrics for, with the colour each sweeps in: its singers' voices (each in the colour
    // of the first player singing it here), or — no singer on this display — every voice of the song, neutral.
    // Reused per frame: no allocation.
    private readonly List<(NoteTrack Track, IBrush Sweep, double Extend)> _voices = new(2);

    /// <summary>
    /// The voices whose lyrics this display shows, voice 1 first; the lyrics turn with the singer's lane.
    /// </summary>
    private void CollectVoices(GameScene scene, double beat, double pos)
    {
        _voices.Clear();
        foreach (ScenePlayer p in scene.Players)
        {
            NoteTrack t = scene.Lanes[p.Id].Track;
            bool known = false;
            foreach ((NoteTrack Track, IBrush Sweep, double Extend) seen in _voices)
            {
                known |= ReferenceEquals(seen.Track, t);
            }

            if (!known)
            {
                _voices.Add((t, p.Brush, MicExtendBeats(scene, p.Id, beat, pos)));
            }
        }

        if (_voices.Count == 2 && VoiceIndex(scene, scene.Players[0]) > VoiceIndex(scene, scene.Players[1]))
        {
            (_voices[0], _voices[1]) = (_voices[1], _voices[0]);
        }

        if (_voices.Count == 0)
        {
            foreach (NoteTrack t in scene.Session.Song.Notes!)
            {
                _voices.Add((t, LeadIn, 0));
            }
        }
    }

    // area: a lyrics strip (bottom, or the duet's top one) — the line above its preview, anchored to the strip's foot.
    // cache: the slot this strip's line is cached in. rest: the lane's rest; duet: tinted text, lead-in bar in
    // the singer's colour).
    private static void DrawLyrics(DrawingContext ctx, Rect area, (NoteTrack Track, IBrush Sweep, double Extend) voice, double beat, double bpm,
        double rest, bool duet, double mainSize, double nextSize, ref LyricsCache? cache)
    {
        (NoteTrack track, IBrush sweep, double extend) = voice;
        LyricLine? line = NoteLaneGeometry.ActiveLine(track, beat, extend, rest);
        if (line is null)
        {
            return;
        }

        LyricsCache c = cache is { } cached && ReferenceEquals(cached.Line, line) && cached.Size == mainSize && cached.Width == area.Width && ReferenceEquals(cached.Sweep, sweep)
            ? cached
            : (cache = BuildLyrics(track, line, mainSize, nextSize, sweep, rest, duet, area.Width));

        // Anchored to the strip's foot: the next phrase ends just above it, the current line above that.
        double y = area.Bottom - AboveBar - nextSize * 1.3 - mainSize * 1.35;
        // A shrunk line stays vertically centred in its slot.
        double lineY = y + (mainSize - c.FitSize) * 0.6;

        // Current phrase centred, each syllable swept by its beat progress.
        double x = area.X + (area.Width - c.Total) / 2;
        for (int i = 0; i < c.Parts.Length; i++)
        {
            Note n = line.Notes[i];
            FormattedText ft = c.Parts[i];
            ctx.DrawText(ft, new Point(x, lineY));
            double progress = Math.Clamp((beat - n.StartBeat) / Math.Max(1, n.LengthBeats), 0, 1);
            if (progress > 0)
            {
                using (ctx.PushClip(new Rect(x, lineY, ft.WidthIncludingTrailingWhitespace * progress, ft.Height)))
                {
                    ctx.DrawText(c.Swept[i], new Point(x, lineY));
                }
            }

            x += ft.WidthIncludingTrailingWhitespace;
        }

        // Lead-in bar: shrinks to the centre over the last 3 s before the first note — only when the line's first note
        // comes more than 8 beats after its break, so it does not flash between lines that follow closely.
        if (NoteLaneGeometry.LeadInRemaining(line, beat, BeatMath.MsToBeats(bpm, LeadInSec * 1000), PreviousEndBeat(track, line)) is { } remaining)
        {
            double w = area.Width * 0.3 * remaining;
            // In a duet in the singer's colour, like the line it announces.
            ctx.FillRectangle(duet ? sweep : LeadIn, new Rect(area.X + (area.Width - w) / 2, y - 10, w, 6));
        }

        if (c.Next is { } next)
        {
            ctx.DrawText(next, new Point(area.X + (area.Width - next.Width) / 2, y + mainSize * 1.35));
        }
    }

    /// <summary>Where the line before <paramref name="line"/> ends; null for the song's first line.</summary>
    private static double? PreviousEndBeat(NoteTrack track, LyricLine line)
    {
        IReadOnlyList<LyricLine> lines = track.Lines;
        for (int i = 1; i < lines.Count; i++)
        {
            if (ReferenceEquals(lines[i], line))
            {
                return lines[i - 1].EndBeat;
            }
        }

        return null;
    }

    private static double LyricsHeightShare(LyricsSize size) => size switch
    {
        LyricsSize.Small => 0.045,
        LyricsSize.Large => 0.075,
        LyricsSize.ExtraLarge => 0.09,
        _ => 0.06,
    };

    // Free room at each side of a lyrics line; the preview keeps the time pills' corners free (they sit beside it).
    private const double LyricsMargin = 24;
    private const double PreviewWidthShare = 0.7;

    /// <summary>
    /// The line's texts. A line wider than the strip gets a smaller font until it fits, as in UltraStar Deluxe (no
    /// scrolling: the singer must see the whole line ahead) — so a bigger font or a narrow window never cuts it off.
    /// </summary>
    private static LyricsCache BuildLyrics(NoteTrack track, LyricLine line, double mainSize, double nextSize, IBrush sweep, double rest, bool duet, double width)
    {
        // White and swept copy of every syllable, built once per line (never re-coloured while drawing). In a duet the
        // white — and the grey preview of the next line — takes a tint of the singer's colour, so each line shows whose
        // it is; solo stays white / grey (several players often sing the same line).
        IBrush text = duet ? Tinted(sweep) : LyricsText;
        FormattedText[] parts = new FormattedText[line.Notes.Count];
        FormattedText[] swept = new FormattedText[line.Notes.Count];
        double maxWidth = Math.Max(1, width - 2 * LyricsMargin);
        double size = mainSize;
        double total = BuildParts(line, size, text, sweep, parts, swept);
        if (total > maxWidth)
        {
            // Text width grows with the font size; a hair less so rounding never leaves it a pixel too wide.
            size = mainSize * maxWidth / total * 0.99;
            total = BuildParts(line, size, text, sweep, parts, swept);
        }

        LyricLine? nextLine = null;
        for (int i = 0; i < track.Lines.Count - 1; i++)
        {
            if (ReferenceEquals(track.Lines[i], line))
            {
                // Only when the lane does not rest before it (else 30 s ahead).
                nextLine = NoteLaneGeometry.ShowsPreview(line, track.Lines[i + 1], rest) ? track.Lines[i + 1] : null;
                break;
            }
        }

        FormattedText? next = null;
        if (nextLine is not null)
        {
            string preview = string.Concat(nextLine.Notes.Select(n => n.Syllable));
            IBrush previewBrush = duet ? text : LyricsNext;
            next = new FormattedText(preview, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Regular, nextSize, previewBrush);
            double previewMax = width * PreviewWidthShare;
            if (next.Width > previewMax)
            {
                next = new FormattedText(preview, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Regular, nextSize * previewMax / next.Width * 0.99, previewBrush);
            }
        }

        return new LyricsCache(line, mainSize, width, sweep, parts, swept, total, size, next);
    }

    /// <summary>Every syllable in white and swept colour at <paramref name="size"/>; returns the line's width.</summary>
    private static double BuildParts(LyricLine line, double size, IBrush text, IBrush sweep, FormattedText[] parts, FormattedText[] swept)
    {
        double total = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = new FormattedText(line.Notes[i].Syllable, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, size, text);
            swept[i] = new FormattedText(line.Notes[i].Syllable, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, size, sweep);
            total += parts[i].WidthIncludingTrailingWhitespace;
        }

        return total;
    }

    // How much of the singer's colour goes into a duet line's white.
    private const double DuetTint = 0.5;

    private static IBrush Tinted(IBrush colour)
    {
        if (colour is not ISolidColorBrush { Color: var c })
        {
            return LyricsText;
        }

        static byte Mix(byte channel) => (byte)Math.Round(255 + (channel - 255) * DuetTint);
        return new SolidColorBrush(Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B)));
    }

    private static FormattedText SyllableText(string text, IBrush brush)
        => new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Regular, 16, brush);

    private sealed record NoteBox(Note Note, double X, double Width, int Row, FormattedText? Label, FormattedText? Shadow);
    private sealed record PhraseCache(LyricLine Line, int Rows, double AvgPitch, double PhraseStart, double PhraseBeats, IReadOnlyList<NoteBox> Boxes);
}
