using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltrastarDJ.App.Library;
using UltrastarDJ.App.Localization;
using UltrastarDJ.App.Services;
using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.App.ViewModels;

/// <summary>
/// Layout panel: which library columns are shown (Title always is), whether broken / blacklisted songs are, and
/// which languages (Only show selected languages). Persisted in the app settings.
/// </summary>
public sealed partial class LayoutPanelViewModel : ViewModelBase
{
    // The field shows this many ticked languages by name, then "+N".
    private const int SummaryNames = 3;

    private readonly AppSettingsService _settings;
    private readonly LibraryService _library;
    // Tick all / none and rebuilding the list set many boxes at once: one save at the end.
    private bool _batch;

    [ObservableProperty] private bool _showBrokenSongs;
    [ObservableProperty] private bool _showBlacklistedSongs;
    [ObservableProperty] private bool _onlySelectedLanguages;
    [ObservableProperty] private IReadOnlyList<LanguageToggle> _languages = [];

    public LayoutPanelViewModel(AppSettingsService settings, LibraryService library)
    {
        _settings = settings;
        _library = library;
        _showBrokenSongs = settings.ShowBrokenSongs;
        _showBlacklistedSongs = settings.ShowBlacklistedSongs;
        _onlySelectedLanguages = settings.OnlySelectedLanguages;
        IReadOnlySet<LibraryColumn> visible = settings.VisibleColumns;
        Columns = [.. LibraryColumns.All.Select(c => new ColumnToggle(c, visible.Contains(c), settings))];
        BuildLanguages();
        library.Changed += () => Dispatcher.UIThread.Post(BuildLanguages);
    }

    public IReadOnlyList<ColumnToggle> Columns { get; }

    /// <summary>The field under the switch: "English, German, Spanish +2", or that nothing is ticked.</summary>
    public string LanguageSummary
    {
        get
        {
            List<string> ticked = [.. Languages.Where(l => l.IsChecked).Select(l => l.Label)];
            return ticked.Count == 0 ? L.T("layout.languages_none")
                : string.Join(", ", ticked.Take(SummaryNames)) + (ticked.Count > SummaryNames ? $"  +{ticked.Count - SummaryNames}" : "");
        }
    }

    partial void OnShowBrokenSongsChanged(bool value) => _settings.SetShowBrokenSongs(value);
    partial void OnShowBlacklistedSongsChanged(bool value) => _settings.SetShowBlacklistedSongs(value);

    partial void OnOnlySelectedLanguagesChanged(bool value)
    {
        // First time on: an empty library would puzzle — start with English and the app's own language.
        if (value && !_settings.HasLanguageSelection)
        {
            HashSet<string> start = new(StringComparer.OrdinalIgnoreCase) { "English", AppLanguageName() };
            SetTicks(l => start.Contains(l.Name));
        }

        _settings.SetOnlySelectedLanguages(value);
    }

    [RelayCommand]
    private void TickAll() => SetTicks(l => true);

    [RelayCommand]
    private void TickNone() => SetTicks(l => false);

    // Every language of the library with its song count (most songs first); ticks from the settings.
    private void BuildLanguages()
    {
        HashSet<string> ticked = new(_settings.SelectedLanguages, StringComparer.OrdinalIgnoreCase);
        Languages = [.. LanguageSelection.Counts(_library.Songs.Select(s => s.Language))
            .Select(e => new LanguageToggle(e.Name, e.Count, ticked.Contains(e.Name), OnTickChanged))];
        OnPropertyChanged(nameof(LanguageSummary));
    }

    private void SetTicks(Func<LanguageToggle, bool> tick)
    {
        _batch = true;
        foreach (LanguageToggle l in Languages)
        {
            l.IsChecked = tick(l);
        }

        _batch = false;
        Save();
    }

    private void OnTickChanged()
    {
        if (!_batch)
        {
            Save();
        }
    }

    // Ticks of languages no longer in the library (a source switched off) are kept: they come back with it.
    private void Save()
    {
        HashSet<string> listed = new(Languages.Select(l => l.Name), StringComparer.OrdinalIgnoreCase);
        _settings.SetSelectedLanguages([
            .. _settings.SelectedLanguages.Where(l => !listed.Contains(l)),
            .. Languages.Where(l => l.IsChecked).Select(l => l.Name)]);
        OnPropertyChanged(nameof(LanguageSummary));
    }

    // Song files name languages in English ("German"), so the app's language is looked up by its English name.
    private static string AppLanguageName()
    {
        try
        {
            return CultureInfo.GetCultureInfo(Translations.Instance.Code).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return "English";
        }
    }
}

public sealed partial class ColumnToggle(LibraryColumn column, bool visible, AppSettingsService settings) : ObservableObject
{
    [ObservableProperty] private bool _isVisible = visible;

    public string Label => LibraryColumns.Label(column);

    partial void OnIsVisibleChanged(bool value) => settings.SetColumnVisible(column, value);
}

/// <summary>One language in Layout → Only show selected languages, with its song count in the whole library.</summary>
public sealed partial class LanguageToggle(string name, int count, bool isChecked, Action changed) : ObservableObject
{
    [ObservableProperty] private bool _isChecked = isChecked;

    /// <summary>As in the song files; <see cref="LanguageSelection.NoLanguage"/> for songs without one.</summary>
    public string Name { get; } = name;
    public string Label => Name == LanguageSelection.NoLanguage ? L.T("layout.no_language") : Name;
    public string CountText => count.ToString("N0", Translations.Instance.Culture);

    partial void OnIsCheckedChanged(bool value) => changed();
}
