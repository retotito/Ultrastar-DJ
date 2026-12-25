using UltrastarDJ.App.Localization;
using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltrastarDJ.App.Library;
using UltrastarDJ.App.Services;
using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.App.ViewModels;

/// <summary>A library row: the song plus what the table shows about its source.</summary>
public sealed record LibraryRow(Song Song, string Source, bool IsAvailable, LoadFailure? Failure = null, SongMark? Mark = null)
{
    public bool IsFavourite => Mark?.Favourite == true;
    /// <summary>Two voices (UltraStar duet) — the icon before the title, the rating filter's "Duets".</summary>
    public bool IsDuet => Song.IsDuet;
    /// <summary>Marked broken by the DJ (bad notes / timing) — still playable, never offered on the songbook.</summary>
    public bool IsBroken => Mark?.Broken == true;
    public string? BrokenTip => IsBroken ? (Mark!.Note is { } n ? L.F("library.marked_broken_note", n) : L.T("library.marked_broken")) : null;
    /// <summary>Blacklisted by the DJ: never offered to guests, hidden unless Layout shows it, loading asks first.</summary>
    public bool IsBlacklisted => Mark?.Blacklisted == true;
    public string FavouriteMenuText => IsFavourite ? L.T("library.remove_favourite") : L.T("library.favourite_menu");
    public string BrokenMenuText => IsBroken ? L.T("library.not_broken") : L.T("library.mark_broken");
    /// <summary>The last load failed for a reason of the song's own (<see cref="LoadFailureService"/>).</summary>
    public bool HasFailure => Failure is not null;
    public string? FailureTip => Failure is { } f
        ? L.F("library.load_failed_tip", f.AtUtc.ToLocalTime(), f.Reason)
        : null;
    public string Title => Song.Title;
    public string Artist => Song.Artist;
    public int? Year => Song.Year;
    public string? Language => Song.Language;
    public string? Genre => Song.Genre;
    public string? Edition => Song.Edition;
    public string? Creator => Song.Creator;
    /// <summary>The file's #BPM; USDB catalog entries without a txt yet have none.</summary>
    public string Bpm => Song.Bpm > 0 ? Song.Bpm.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : "—";
    public bool IsUsdb => Song.UsdbId is not null;
    /// <summary>
    /// When the song came into the library or was corrected: the date with the month as a word ("11 Dec 2026"), the
    /// time in the tooltip. Never "12/11/2026": .NET sees only the system language, not the region (macOS en-US with
    /// region Switzerland), so day and month could swap.
    /// </summary>
    public string Updated => UpdatedLocal is { } d ? L.F("date.short", d) : "—";
    public string? UpdatedTip => UpdatedLocal is { } d ? L.F("date.time", d) : null;
    private DateTime? UpdatedLocal => Song.UpdatedUnixSec is { } sec ? DateTimeOffset.FromUnixTimeSeconds(sec).LocalDateTime : null;
    public bool HasLocalAudio => Song.HasLocalAudio;
    public bool HasLocalVideo => Song.HasLocalVideo;
    /// <summary>USDB songs always play from YouTube; the id is only known once the txt is fetched.</summary>
    public bool HasYouTube => Song.HasYouTube || IsUsdb;
    public double Opacity => IsAvailable ? 1.0 : 0.4;
    /// <summary>Why a greyed row's Preview / queue / load are disabled.</summary>
    public string? UnavailableTip => IsAvailable ? null
        : IsUsdb ? L.T("library.usdb_offline") : SourceAvailability.NotConnected(Source);
    /// <summary>USDB popularity; "—" for local songs, empty for USDB songs under 100 views.</summary>
    public string Stars => Song.Stars is { } n ? new string('★', n) : "—";
}

/// <summary>An entry of the rating filter: exactly <see cref="Stars"/> stars, the DJ's favourites or broken songs, or no filter.</summary>
public sealed record RatingOption(int? Stars, string Label, bool Favourites = false, bool Broken = false, bool Duets = false, bool Blacklisted = false)
{
    /// <summary>Stars stay stars; the named entries ("Rating", "Favourites", …) are language-file keys.</summary>
    public string Text => Stars is null ? L.T(Label) : Label;

    /// <summary>The coloured icon of a special entry (favourites, duets, broken) — emoji could not take a colour.</summary>
    public string? Glyph => Favourites ? "favorite" : Duets ? "group" : Broken ? "report" : Blacklisted ? "block" : null;
    public string GlyphBrushKey => Favourites ? "BrushFavourite" : Duets ? "BrushDuet" : "BrushError";
    public bool HasGlyph => Glyph is not null;

    // An em space stands in for the icon where only the text is measured (FitWidestItem sizes the box by ToString).
    public override string ToString() => HasGlyph ? "\u2003 " + Text : Text;
}

/// <summary>An entry of the source filter. <see cref="Key"/> is a source id, or <see cref="AllKey"/>/<see cref="LocalKey"/>.</summary>
// IsAvailable false: an unplugged folder — greyed, still selectable (to see what is on the drive).
public sealed record SourceOption(string Key, string Label, bool IsAvailable = true)
{
    /// <summary>"All sources" / "All local folders" come from the language file; folder names and USDB as they are.</summary>
    public string Text => Key is AllKey or LocalKey ? L.T(Label) : Label;
    public double Opacity => IsAvailable ? 1.0 : 0.45;
    public const string AllKey = "*";
    public const string LocalKey = "*local";
    public override string ToString() => IsAvailable ? Text : L.F("library.source_not_connected", Text);
}

/// <summary>Centre panel: the song library with search, filters and sort. Row actions hand songs to preview, queue or game.</summary>
public sealed partial class LibraryViewModel : ViewModelBase
{
    // The first entry of each filter is "no filter" and is labelled with the filter's name.
    public const string AnyLanguage = "Language";
    public const string AnyGenre = "Genre";
    private static readonly RatingOption AnyRating = new(null, "library.filter_rating");
    private static readonly SourceOption AllSources = new(SourceOption.AllKey, "library.filter_all_sources");

    // Clearing Sources makes the ComboBox write null back into Source; that must not re-enter Refresh.
    private bool _rebuildingSources;
    // Same for Language / Genre: rebuilding their lists (a source switched on or off) makes the ComboBoxes write null.
    private bool _rebuildingLists;

    private readonly LibraryService _library;
    private readonly LoadFailureService _failures;
    private readonly SongMarksService _marks;
    private readonly AppSettingsService _settings;
    private bool _showBroken;
    private bool _showBlacklisted;
    // Layout → Only show selected languages (null: every language); compared by its settings to see a change.
    private LanguageSelection? _languageFilter;
    private (bool, string) _languagesKey;
    private readonly PreviewViewModel _preview;
    private readonly QueueViewModel _queue;
    private readonly NowPlayingViewModel _nowPlaying;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private int _shownCount;
    /// <summary>Songs left out by Layout → Only show selected languages (the footer says so; 0 = nothing hidden).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HiddenByLanguageText), nameof(HidesLanguages))] private int _hiddenByLanguage;
    public bool HidesLanguages => HiddenByLanguage > 0;
    [ObservableProperty] private LibraryRow? _selected;
    [ObservableProperty] private string _language = AnyLanguage;
    [ObservableProperty] private string _genre = AnyGenre;
    [ObservableProperty] private RatingOption? _rating = AnyRating;
    [ObservableProperty] private SongSort _sort = SongSort.Artist;
    /// <summary>Null while the ComboBox rebuilds its items; treated as "all sources".</summary>
    [ObservableProperty] private SourceOption? _source = AllSources;
    [ObservableProperty] private bool _descending;
    /// <summary>Song count per filter entry under the search and the other filters (FacetConverters labels the entries).</summary>
    [ObservableProperty] private SongFacets? _facets;

    public LibraryViewModel(LibraryService library, PreviewViewModel preview, QueueViewModel queue, NowPlayingViewModel nowPlaying, AppSettingsService settings,
        LoadFailureService failures, SongMarksService marks, UsdbTextDownloader texts, UsdbTextStore textStore)
    {
        _texts = texts;
        _textStore = textStore;
        texts.Changed += () => Dispatcher.UIThread.Post(OnTextsChanged);
        textStore.Changed += () => Dispatcher.UIThread.Post(OnTextsChanged);
        _failures = failures;
        _marks = marks;
        _settings = settings;
        failures.Changed += () => Dispatcher.UIThread.Post(Refresh);
        marks.Changed += Refresh;
        // Layout → Show broken / blacklisted songs (the other app settings do not touch the rows).
        settings.Changed += OnSettingsChanged;
        _showBroken = settings.ShowBrokenSongs;
        _showBlacklisted = settings.ShowBlacklistedSongs;
        (_languageFilter, _languagesKey) = (settings.LanguageFilter, LanguagesKey(settings));
        Table = new LibraryTableLayout(settings);
        _library = library;
        _preview = preview;
        _queue = queue;
        _nowPlaying = nowPlaying;
        _nowPlaying.LoadAvailabilityChanged += () =>
        {
            LoadIntoGameCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(LoadSongTip));
        };
        Refresh();
        _library.Changed += () => Dispatcher.UIThread.Post(Refresh);
        _library.AvailabilityChanged += () => Dispatcher.UIThread.Post(Refresh);
    }

    private readonly UsdbTextDownloader _texts;
    private readonly UsdbTextStore _textStore;

    // ── Footer: USDB song texts downloading for offline use (Song Sources → USDB) ──

    /// <summary>Shown while texts are still missing for the chosen mode (downloading, paused or waiting).</summary>
    public bool TextsVisible => _texts.Target > 0 && !_texts.IsComplete;
    public bool TextsActive => _texts.IsActive;
    public string TextsText => L.F("library.texts_progress", _texts.PercentText, _texts.Done, _texts.Target)
        + (_texts.IsActive ? "" : _textStore.Paused ? L.T("library.texts_paused_suffix") : L.T("library.texts_waiting_suffix"));
    public string TextsTip => _texts.IsActive
        ? L.F("library.texts_tip_active", Hours(_texts.Remaining))
        : _textStore.Paused ? L.T("library.texts_tip_paused")
        : L.T("library.texts_tip_waiting");

    public static string Hours(TimeSpan t) => t.TotalHours >= 1 ? L.F("time.hours", t.TotalHours) : L.F("time.minutes", Math.Max(1, Math.Ceiling(t.TotalMinutes)));

    private void OnTextsChanged()
    {
        OnPropertyChanged(nameof(TextsVisible));
        OnPropertyChanged(nameof(TextsActive));
        OnPropertyChanged(nameof(TextsText));
        OnPropertyChanged(nameof(TextsTip));
    }

    /// <summary>Replaced wholesale on every refresh: 27k USDB rows through ObservableCollection.Add would stall the UI.</summary>
    [ObservableProperty] private IReadOnlyList<LibraryRow> _rows = [];
    // Swapped whole, never filled entry by entry: each entry added made the drop-down re-measure all of them
    // (FitWidestItem) — thousands of genres took a tick in Layout's language list 4 s.
    [ObservableProperty] private IReadOnlyList<string> _languages = [AnyLanguage];
    [ObservableProperty] private IReadOnlyList<string> _genres = [AnyGenre];
    /// <summary>A search or any of rating/language/genre/source set: Clear is active (it clears them all).</summary>
    public bool HasActiveFilters => Search.Length > 0 || Rating?.Stars is not null || Rating?.Favourites == true || Rating?.Broken == true || Rating?.Blacklisted == true || Rating?.Duets == true || Language != AnyLanguage || Genre != AnyGenre
        || Source?.Key is not (null or SourceOption.AllKey);

    // Each filter on its own, so the bar can mark the ones in use (docs/04-ui.md "Library").
    public bool IsSearchActive => Search.Length > 0;
    public bool IsRatingActive => Rating is not null && Rating != AnyRating;
    public bool IsLanguageActive => Language != AnyLanguage;
    public bool IsGenreActive => Genre != AnyGenre;
    public bool IsSourceActive => Source?.Key is not (null or SourceOption.AllKey);

    [RelayCommand]
    private void ClearSearch() => Search = "";

    [RelayCommand(CanExecute = nameof(HasActiveFilters))]
    private void ClearFilters()
    {
        Search = "";
        Rating = AnyRating;
        Language = AnyLanguage;
        Genre = AnyGenre;
        Source = AllSources;
    }

    private static readonly RatingOption[] BaseRatings = [AnyRating, new(null, "library.filter_favourites", Favourites: true), new(null, "library.filter_duets", Duets: true), new(1, "★"), new(2, "★★"), new(3, "★★★"), new(4, "★★★★")];
    private static readonly RatingOption BrokenRating = new(null, "library.filter_broken", Broken: true);
    private static readonly RatingOption BlacklistedRating = new(null, "library.filter_blacklisted", Blacklisted: true);

    /// <summary>"Broken" / "Blacklisted" only while those songs are shown (Layout): hidden songs cannot be filtered on.</summary>
    public IReadOnlyList<RatingOption> Ratings =>
        [.. BaseRatings, .. _showBroken ? [BrokenRating] : Array.Empty<RatingOption>(), .. _showBlacklisted ? [BlacklistedRating] : Array.Empty<RatingOption>()];

    private void OnSettingsChanged()
    {
        if (_languagesKey != LanguagesKey(_settings))
        {
            (_languageFilter, _languagesKey) = (_settings.LanguageFilter, LanguagesKey(_settings));
            Refresh();
        }

        if (_showBroken == _settings.ShowBrokenSongs && _showBlacklisted == _settings.ShowBlacklistedSongs)
        {
            return;
        }

        // Swapping the list makes the ComboBox drop its selection: keep it, unless its entry is gone.
        _showBroken = _settings.ShowBrokenSongs;
        _showBlacklisted = _settings.ShowBlacklistedSongs;
        RatingOption keep = (Rating is { Broken: true } && !_showBroken) || (Rating is { Blacklisted: true } && !_showBlacklisted)
            ? AnyRating : Rating ?? AnyRating;
        OnPropertyChanged(nameof(Ratings));
        Rating = keep;
        OnPropertyChanged(nameof(Rating));
        Refresh();
    }
    public ObservableCollection<SourceOption> Sources { get; } = [AllSources];

    public string SortIndicator(SongSort column) => Sort == column ? (Descending ? " ▼" : " ▲") : "";
    public string ArtistHeader => L.T("column.artist") + SortIndicator(SongSort.Artist);
    public string TitleHeader => L.T("column.title") + SortIndicator(SongSort.Title);
    public string YearHeader => L.T("column.year") + SortIndicator(SongSort.Year);
    public string LanguageHeader => L.T("column.language") + SortIndicator(SongSort.Language);
    public string SourceHeader => L.T("column.source") + SortIndicator(SongSort.Source);
    public string RatingHeader => L.T("column.rating") + SortIndicator(SongSort.Rating);
    public string GenreHeader => L.T("column.genre") + SortIndicator(SongSort.Genre);
    public string EditionHeader => L.T("column.edition") + SortIndicator(SongSort.Edition);
    public string CreatorHeader => L.T("column.creator") + SortIndicator(SongSort.Creator);
    public string BpmHeader => L.T("column.bpm") + SortIndicator(SongSort.Bpm);
    public string UpdatedHeader => L.T("column.updated") + SortIndicator(SongSort.Updated);

    /// <summary>Column widths and visibility (Layout panel).</summary>
    public LibraryTableLayout Table { get; }

    [RelayCommand]
    private void SortBy(SongSort column)
    {
        if (Sort == column)
        {
            Descending = !Descending;
        }
        else
        {
            Sort = column;
            // A date is wanted newest first ("what came in?").
            Descending = column == SongSort.Updated;
        }

        OnPropertyChanged(nameof(ArtistHeader));
        OnPropertyChanged(nameof(TitleHeader));
        OnPropertyChanged(nameof(YearHeader));
        OnPropertyChanged(nameof(LanguageHeader));
        OnPropertyChanged(nameof(SourceHeader));
        OnPropertyChanged(nameof(RatingHeader));
        OnPropertyChanged(nameof(GenreHeader));
        OnPropertyChanged(nameof(EditionHeader));
        OnPropertyChanged(nameof(CreatorHeader));
        OnPropertyChanged(nameof(BpmHeader));
        OnPropertyChanged(nameof(UpdatedHeader));
        Refresh();
    }

    /// <summary>Double-click / Enter. Concurrent: a new song while one still loads takes over (never blocked).</summary>
    [RelayCommand(CanExecute = nameof(IsPlayable), AllowConcurrentExecutions = true)]
    private Task PreviewAsync(LibraryRow? row) => row is not { IsAvailable: true } ? Task.CompletedTask : _preview.LoadCommand.ExecuteAsync(row.Song);

    // Greyed rows (drive unplugged, USDB offline) can't be previewed, queued or loaded; Details stays.
    private static bool IsPlayable(LibraryRow? row) => row is { IsAvailable: true };

    /// <summary>The DJ window shows the Details popup (it owns the overlay).</summary>
    public event Action<LibraryRow>? DetailsRequested;

    [RelayCommand]
    private void ShowDetails(LibraryRow? row)
    {
        if (row is not null)
        {
            DetailsRequested?.Invoke(row);
        }
    }

    [RelayCommand]
    private void ToggleFavourite(LibraryRow? row)
    {
        if (row is not null)
        {
            _marks.SetFavourite(row.Song, !row.IsFavourite);
        }
    }

    // Layout → Show broken / blacklisted songs off: those marks leave the list, its filters and counts.
    private IReadOnlySet<string>? HiddenIds() => (_showBroken, _showBlacklisted) switch
    {
        (true, true) => null,
        (false, true) => _marks.BrokenIds,
        (true, false) => _marks.BlacklistedIds,
        _ => new HashSet<string>([.. _marks.BrokenIds, .. _marks.BlacklistedIds]),
    };

    [RelayCommand]
    private void ToggleBroken(LibraryRow? row)
    {
        if (row is not null)
        {
            _marks.SetBroken(row.Song, !row.IsBroken);
        }
    }

    [RelayCommand(CanExecute = nameof(IsPlayable))]
    private void AddToQueue(LibraryRow? row)
    {
        if (row is not null)
        {
            _queue.Add(row.Song);
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadIntoGame), AllowConcurrentExecutions = true)]
    private Task LoadIntoGameAsync(LibraryRow? row) => row is null ? Task.CompletedTask : _nowPlaying.LoadCommand.ExecuteAsync(row.Song);

    private bool CanLoadIntoGame(LibraryRow? row) => _nowPlaying.CanLoadSong && IsPlayable(row);

    public string LoadSongTip => _nowPlaying.LoadSongTip;

    public Task PreviewSelectedAsync() => PreviewAsync(Selected);

    partial void OnSearchChanged(string value) => Refresh();
    partial void OnLanguageChanged(string value)
    {
        if (!_rebuildingLists)
        {
            Refresh();
        }
    }

    partial void OnGenreChanged(string value)
    {
        if (!_rebuildingLists)
        {
            Refresh();
        }
    }
    partial void OnRatingChanged(RatingOption? value) => Refresh();

    partial void OnSourceChanged(SourceOption? value)
    {
        if (!_rebuildingSources)
        {
            Refresh();
        }
    }

    private static (bool, string) LanguagesKey(AppSettingsService s) => (s.OnlySelectedLanguages, string.Join('\n', s.SelectedLanguages));

    public string HiddenByLanguageText => L.F("library.hidden_by_language", HiddenByLanguage.ToString("N0", Translations.Instance.Culture));

    private void Refresh()
    {
        // Hidden languages are not part of the library at all here: counts, filter lists and search leave them out.
        IReadOnlyList<Song> library = _library.Songs;
        LanguageSelection? only = _languageFilter;
        IReadOnlyList<Song> all = only is null ? library : [.. library.Where(s => only.Shows(s.Language))];
        HiddenByLanguage = library.Count - all.Count;
        TotalCount = all.Count;
        RefreshFilterValues(all);

        SongQuery query = new()
        {
            Search = Search,
            Language = Language == AnyLanguage ? null : Language,
            Genre = Genre == AnyGenre ? null : Genre,
            Stars = Rating?.Stars,
            FavouritesOnly = Rating?.Favourites == true,
            FavouriteIds = _marks.FavouriteIds,
            BrokenOnly = Rating?.Broken == true,
            DuetsOnly = Rating?.Duets == true,
            BrokenIds = _marks.BrokenIds,
            BlacklistedOnly = Rating?.Blacklisted == true,
            BlacklistedIds = _marks.BlacklistedIds,
            Hidden = HiddenIds(),
            SourceIds = SelectedSourceIds(),
            SortBy = Sort,
            Descending = Descending,
        };
        Facets = SongFacets.Of(all, query);
        // Rows are new records each time (a mark changed, a song was checked): the chosen song stays chosen, so the
        // DJ can go on with the keyboard (H, then G…) without picking it again.
        string? selectedId = Selected?.Song.Id;
        Rows = query.Apply(all, _library.SourceLabel)
            .Select(s => new LibraryRow(s, _library.SourceLabel(s.SourceId), _library.IsAvailable(s.SourceId), _failures.For(s), _marks.For(s)))
            .ToList();
        Selected = selectedId is null ? null : Rows.FirstOrDefault(r => r.Song.Id == selectedId);
        ShownCount = Rows.Count;
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(IsSearchActive));
        OnPropertyChanged(nameof(IsRatingActive));
        OnPropertyChanged(nameof(IsLanguageActive));
        OnPropertyChanged(nameof(IsGenreActive));
        OnPropertyChanged(nameof(IsSourceActive));
        ClearFiltersCommand.NotifyCanExecuteChanged();
    }

    private HashSet<string>? SelectedSourceIds() => Source?.Key switch
    {
        null or SourceOption.AllKey => null,
        SourceOption.LocalKey => _library.Sources.Select(s => s.Id).ToHashSet(),
        string id => [id],
    };

    private void RefreshFilterValues(IReadOnlyList<Song> all)
    {
        // Each language / genre once, never "French, English" (ValueList, as usdb_syncer). Rebuilding a list makes its
        // ComboBox write null into the filter (shown as an empty selection): keep the choice, restore it afterwards —
        // or "no filter" if that value is gone with a switched-off source — and re-announce it so the box shows it.
        string keepLanguage = Language;
        string keepGenre = Genre;
        _rebuildingLists = true;
        // A shown bilingual song would bring its hidden language back into the list: only shown languages are offered.
        LanguageSelection? only = _languageFilter;
        List<string> languages = [AnyLanguage, .. ValueList.Distinct(all.Select(s => s.Language), ValueList.LanguageSeparators).Where(l => only?.Shows(l) ?? true)];
        List<string> genres = [AnyGenre, .. ValueList.Distinct(all.Select(s => s.Genre), ValueList.GenreSeparators)];
        bool rebuilt = false;
        if (!Languages.SequenceEqual(languages))
        {
            Languages = languages;
            rebuilt = true;
        }

        if (!Genres.SequenceEqual(genres))
        {
            Genres = genres;
            rebuilt = true;
        }

        if (rebuilt)
        {
            Language = keepLanguage is not null && Languages.Contains(keepLanguage) ? keepLanguage : AnyLanguage;
            Genre = keepGenre is not null && Genres.Contains(keepGenre) ? keepGenre : AnyGenre;
            OnPropertyChanged(nameof(Language));
            OnPropertyChanged(nameof(Genre));
        }

        _rebuildingLists = false;
        List<SourceOption> sources = [AllSources];
        int folders = _library.Sources.Count(s => s.Enabled);
        if (folders > 1 || (folders > 0 && _library.UsdbCount > 0))
        {
            sources.Add(new SourceOption(SourceOption.LocalKey, "library.filter_local_folders"));
        }

        // Switched-off folders are not in the library, so not in the filter either.
        sources.AddRange(_library.Sources.Where(s => s.Enabled).Select(s => new SourceOption(s.Id, s.Label, _library.IsAvailable(s.Id))));
        if (_library.UsdbCount > 0)
        {
            sources.Add(new SourceOption(UsdbCatalogEntry.SourceId, "USDB"));
        }

        if (!Sources.SequenceEqual(sources))
        {
            SourceOption? keep = Source;
            _rebuildingSources = true;
            Sources.Clear();
            foreach (SourceOption o in sources)
            {
                Sources.Add(o);
            }

            // By key: a drive coming or going changes the option (greyed), not the DJ's choice.
            Source = sources.FirstOrDefault(o => o.Key == keep?.Key) ?? AllSources;
            _rebuildingSources = false;
        }

    }

}
