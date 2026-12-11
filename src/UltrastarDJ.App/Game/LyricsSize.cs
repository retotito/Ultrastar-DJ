namespace UltrastarDJ.App.Game;

/// <summary>
/// Size of the lyrics on the displays (Settings → Lyrics size), relative to the screen height so a level looks the same
/// on every beamer. Normal is 0: settings files from before the option get it.
/// </summary>
public enum LyricsSize
{
    /// <summary>6 % of the height, like UltraStar Deluxe.</summary>
    Normal = 0,
    /// <summary>4.5 % — about the size before the option.</summary>
    Small = 1,
    /// <summary>7.5 %.</summary>
    Large = 2,
    /// <summary>9 % — a small beamer in a big room.</summary>
    ExtraLarge = 3,
}
