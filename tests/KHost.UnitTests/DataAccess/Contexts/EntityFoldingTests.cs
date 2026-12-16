using KHost.DataAccess.Contexts;

namespace KHost.UnitTests.DataAccess.Contexts;

/// <summary>The rule every folded column is written with, and every search is compared against.</summary>
public class EntityFoldingTests
{
    [Theory]
    [InlineData("Beyoncé", "beyonce")]
    [InlineData("  Björk  ", "bjork")]
    [InlineData("AC/DC", "ac/dc")]
    public void Fold_StripsAccentsAndCase(string input, string expected)
        => Assert.Equal(expected, EntityFolding.Fold(input));

    /// <summary>Never null, so a folded value is always safe to compare against a stored one.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Fold_NothingIn_IsEmptyNotNull(string? input)
        => Assert.Equal(string.Empty, EntityFolding.Fold(input));

    /// <summary>Media resolves stylised spellings before folding; a roster name does not.</summary>
    [Fact]
    public void FoldMedia_AStylisedSpelling_MatchesThePlainName()
    {
        Assert.Equal(EntityFolding.Fold("kesha"), EntityFolding.FoldMedia("Ke$ha"));
        Assert.NotEqual(EntityFolding.Fold("kesha"), EntityFolding.Fold("Ke$ha"));
    }

    /// <summary>The folded path column is looked up by equality in place of an OrdinalIgnoreCase
    /// comparison, so the two must agree for every character, not just ASCII.</summary>
    [Fact]
    public void FoldPath_TwoCharactersFoldAlike_ExactlyWhenOrdinalIgnoreCaseCallsThemEqual()
    {
        var disagreements = new List<string>();
        for (var code = 0; code <= char.MaxValue; code++)
        {
            if (char.IsSurrogate((char)code)) continue;
            var text = ((char)code).ToString();
            foreach (var variant in new[] { EntityFolding.FoldPath(text), text.ToLowerInvariant(), text.ToUpperInvariant() })
            {
                var equal = string.Equals(text, variant, StringComparison.OrdinalIgnoreCase);
                var foldAlike = EntityFolding.FoldPath(text) == EntityFolding.FoldPath(variant);
                if (equal != foldAlike) disagreements.Add($"U+{code:X4} vs {variant}");
            }
        }

        Assert.Empty(disagreements);
    }

    /// <summary>Characters outside the basic plane come as surrogate pairs and fold as one.</summary>
    [Theory]
    [InlineData("/songs/\U00010428.mp4", "/SONGS/\U00010400.MP4")] // Deseret small/capital long I
    [InlineData("/songs/😀 Söng.mp4", "/SONGS/😀 SÖNG.MP4")]
    [InlineData("/songs/Kiſs.mp4", "/SONGS/KISS.MP4")] // long s uppercases to S, yet the comparison keeps them apart
    public void FoldPath_AgreesWithOrdinalIgnoreCase_OutsideTheBasicPlane(string path, string otherCase)
    {
        Assert.Equal(string.Equals(path, otherCase, StringComparison.OrdinalIgnoreCase),
            EntityFolding.FoldPath(path) == EntityFolding.FoldPath(otherCase));
        Assert.Equal(path.Length, EntityFolding.FoldPath(path).Length);
    }

    [Fact]
    public void FoldPath_NothingIn_IsEmptyNotNull()
        => Assert.Equal(string.Empty, EntityFolding.FoldPath(null));
}
