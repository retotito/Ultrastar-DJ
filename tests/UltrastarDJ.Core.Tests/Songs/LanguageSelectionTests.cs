using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.Core.Tests.Songs;

public class LanguageSelectionTests
{
    private static readonly LanguageSelection EnglishGerman = new(["English", "German"]);

    [Theory]
    [InlineData("English", true)]
    [InlineData("german", true)]
    [InlineData("French", false)]
    [InlineData("French, English", true)]
    [InlineData("Hungarian; Polish", false)]
    public void Shows_SongsWithAtLeastOneTickedLanguage(string language, bool shown)
    {
        Assert.Equal(shown, EnglishGerman.Shows(language));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ")]
    public void NoLanguage_ShownOnlyWhenItsEntryIsTicked(string? language)
    {
        Assert.False(EnglishGerman.Shows(language));
        Assert.True(new LanguageSelection(["English", LanguageSelection.NoLanguage]).Shows(language));
    }

    [Fact]
    public void NothingTicked_HidesEverything()
    {
        Assert.False(new LanguageSelection([]).Shows("English"));
    }

    [Fact]
    public void Counts_EachLanguageOnce_MostSongsFirst_NoLanguageCounted()
    {
        IReadOnlyList<(string Name, int Count)> counts = LanguageSelection.Counts(
            ["English", "French, English", "french", null, "German", "English"]);

        Assert.Equal([("English", 3), ("French", 2), ("German", 1), (LanguageSelection.NoLanguage, 1)], counts);
    }
}
