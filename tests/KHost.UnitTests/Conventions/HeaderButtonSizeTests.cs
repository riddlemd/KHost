using System.Text.RegularExpressions;

namespace KHost.UnitTests.Conventions;

/// <summary>A panel header's buttons are the singer queue's row buttons' size: a 26px box with a 12px
/// glyph (<c>.kh-button--icon-minimal</c>). Read off the stylesheets, as the sizes live nowhere else.</summary>
public class HeaderButtonSizeTests
{
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "KHost.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    private static string Scss(string name)
        => File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "KHost.UserInterface", "wwwroot", "scss", "components", "panels", name));

    /// <summary>The declarations directly inside the first block opened by <paramref name="selector"/>,
    /// nested blocks left out.</summary>
    private static string Block(string scss, string selector)
    {
        var start = scss.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{selector} not found");
        var depth = 0;
        var own = new System.Text.StringBuilder();
        for (var i = scss.IndexOf('{', start); i < scss.Length; i++)
        {
            if (scss[i] == '{') { depth++; continue; }
            if (scss[i] == '}' && --depth == 0) break;
            if (depth == 1) own.Append(scss[i]);
        }
        return own.ToString();
    }

    private static string? Value(string block, string property)
        => Regex.Match(block, $@"(?m)^\s*{Regex.Escape(property)}:\s*([^;]+);") is { Success: true } m ? m.Groups[1].Value.Trim() : null;

    [Theory]
    [InlineData("_header-toggle.scss", ".kh-header-toggle")]
    [InlineData("_song-controls.scss", "&__trigger")]
    public void HeaderButtons_AreTheRowButtonsBox(string file, string selector)
    {
        var block = Block(Scss(file), selector);

        Assert.Equal("26px", Value(block, "width"));
        Assert.Equal("26px", Value(block, "height"));
        Assert.Equal("center", Value(block, "justify-content"));
        Assert.Equal("0", Value(block, "padding"));
    }

    [Theory]
    [InlineData("_header-toggle.scss", "&__icon")]
    [InlineData("_song-controls.scss", "&__icon")]
    public void HeaderButtons_CarryTheRowButtonsGlyph(string file, string selector)
        => Assert.Equal("12px", Value(Block(Scss(file), selector), "font-size"));
}
