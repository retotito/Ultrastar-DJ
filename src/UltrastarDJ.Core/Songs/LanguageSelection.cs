namespace UltrastarDJ.Core.Songs;

/// <summary>
/// Layout → Only show selected languages (docs/04-ui.md "Library"): the languages the DJ ticked. A song shows when at
/// least one of its <c>#LANGUAGE</c> entries is ticked (a bilingual song stays), one without a language when
/// <see cref="NoLanguage"/> is. Library only — the songbook, requests and the queue show every song.
/// </summary>
public sealed class LanguageSelection(IEnumerable<string> ticked)
{
    /// <summary>The entry for songs without a language.</summary>
    public const string NoLanguage = "";

    private readonly HashSet<string> _ticked = new(ticked, StringComparer.OrdinalIgnoreCase);

    public bool Shows(string? language)
    {
        IReadOnlyList<string> entries = ValueList.Split(language, ValueList.LanguageSeparators);
        if (entries.Count == 0)
        {
            return _ticked.Contains(NoLanguage);
        }

        foreach (string entry in entries)
        {
            if (_ticked.Contains(entry))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Every language once (first spelling wins) with its song count, most songs first; <see cref="NoLanguage"/> last.</summary>
    public static IReadOnlyList<(string Name, int Count)> Counts(IEnumerable<string?> languages)
    {
        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
        List<string> order = [];
        int none = 0;
        foreach (string? text in languages)
        {
            IReadOnlyList<string> entries = ValueList.Split(text, ValueList.LanguageSeparators);
            if (entries.Count == 0)
            {
                none++;
                continue;
            }

            foreach (string entry in entries.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (counts.TryAdd(entry, 1))
                {
                    order.Add(entry);
                }
                else
                {
                    counts[entry]++;
                }
            }
        }

        List<(string Name, int Count)> result = [.. order
            .Select(name => (name, counts[name]))
            .OrderByDescending(e => e.Item2)
            .ThenBy(e => e.name, StringComparer.OrdinalIgnoreCase)];
        if (none > 0)
        {
            result.Add((NoLanguage, none));
        }

        return result;
    }
}
