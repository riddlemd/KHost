namespace KHost.Abstractions.Models;

// How the "Up next" card is drawn, beyond its colours. Each zero value is the card as it was drawn
// before these existed, so a venue that never sets one looks as it always has.

/// <summary>How much the picture behind the card's panel is blurred.</summary>
public enum NextSingerPanelBlur
{
    /// <summary>The picture shows through as it is.</summary>
    Off = 0,
    /// <summary>A slight blur.</summary>
    Light = 1,
    /// <summary>A heavy blur: only shapes and colours show through.</summary>
    Strong = 2,
}

/// <summary>The line drawn round the card's panel.</summary>
public enum NextSingerPanelEdge
{
    /// <summary>No line.</summary>
    None = 0,
    /// <summary>A thin line.</summary>
    Thin = 1,
    /// <summary>A thick line.</summary>
    Thick = 2,
}

/// <summary>The edge drawn round each of the card's words.</summary>
public enum NextSingerWordEdge
{
    /// <summary>No edge.</summary>
    None = 0,
    /// <summary>An outline round each letter.</summary>
    Outline = 1,
    /// <summary>A soft drop shadow under each letter.</summary>
    Shadow = 2,
    /// <summary>A wide, soft glow round each letter.</summary>
    Glow = 3,
}

/// <summary>How big the singer's name is drawn.</summary>
public enum NextSingerNameSize
{
    /// <summary>The card's own size.</summary>
    Medium = 0,
    /// <summary>A fifth smaller.</summary>
    Small = 1,
    /// <summary>A quarter larger.</summary>
    Large = 2,
}
