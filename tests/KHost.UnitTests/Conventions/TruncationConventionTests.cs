namespace KHost.UnitTests.Conventions;

/// <summary>Text cut short with "…" is written one way, in one place: the console's
/// <c>shared/_truncate.scss</c> mixins, and the karaoke screen's own two rules. A name, title or
/// artist can be any length, and a block that hand-rolls its own cut tends to miss one of the
/// properties it needs (the wrap, the min-width) and spill instead.</summary>
public class TruncationConventionTests
{
    private const string ConsoleMixins = "src/KHost.UserInterface/wwwroot/scss/shared/_truncate.scss";

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "KHost.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    [Fact]
    public void ConsoleStylesheets_CutTextOnlyThroughTheTruncateMixins()
    {
        var root = RepositoryRoot();
        var ui = Path.Combine(root, "src", "KHost.UserInterface");

        var offenders = Directory.EnumerateFiles(Path.Combine(ui, "wwwroot", "scss"), "*.scss", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(ui, "Components"), "*.scss", SearchOption.AllDirectories))
            .Where(file => Relative(root, file) != ConsoleMixins)
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(x => x.line.Contains("text-overflow") || x.line.Contains("line-clamp"))
            .Select(x => $"{Relative(root, x.file)}:{x.index + 1}: {x.line.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0,
            $"Use @include truncate.one-line or truncate.lines(n) from shared/_truncate.scss:{Environment.NewLine}{string.Join(Environment.NewLine, offenders)}");
    }

    [Fact]
    public void TheMixins_CutWithAnEllipsis_OneLineOrSeveral()
    {
        var mixins = File.ReadAllText(Path.Combine(RepositoryRoot(), ConsoleMixins));

        Assert.Contains("@mixin one-line", mixins);
        Assert.Contains("@mixin lines(", mixins);
        Assert.Contains("text-overflow: ellipsis", mixins);
        Assert.Contains("-webkit-line-clamp", mixins);
    }

    /// <summary>The karaoke screen has no stylesheet compiler, so its cuts are checked here instead:
    /// the "Up next" card's name and song can be any length, and the card must stay on the screen.</summary>
    [Theory]
    [InlineData("#nextSinger .kh-next__singer", "-webkit-line-clamp: 2", "overflow-wrap: anywhere")]
    [InlineData("#nextSinger .kh-next__song", "text-overflow: ellipsis", "white-space: nowrap")]
    [InlineData("#nextSinger .kh-next__panel", "max-width: 100%", "min-width: 0")]
    public void TheScreensUpNextCard_CutsLongWordsInsideTheCard(string selector, string first, string second)
    {
        var html = File.ReadAllText(Path.Combine(RepositoryRoot(), "src/KHost.LocalScreen/screen-ui/index.html"));

        var rules = System.Text.RegularExpressions.Regex.Matches(html, System.Text.RegularExpressions.Regex.Escape(selector) + @"\s*\{([^}]*)\}")
            .Select(m => m.Groups[1].Value)
            .ToList();
        var body = string.Join(";", rules);

        Assert.Contains(first, body);
        Assert.Contains(second, body);
    }

    /// <summary>The break music card names whatever the provider is playing, so a long title or
    /// artist is cut to one line with "…" inside the card rather than wrapping onto more.</summary>
    [Theory]
    [InlineData(".kh-break-music__title")]
    [InlineData(".kh-break-music__artist")]
    public void TheScreensBreakMusicCard_KeepsTitleAndArtistOnOneLine(string selector)
    {
        var html = File.ReadAllText(Path.Combine(RepositoryRoot(), "src/KHost.LocalScreen/screen-ui/index.html"));

        var body = string.Join(";", System.Text.RegularExpressions.Regex.Matches(html, System.Text.RegularExpressions.Regex.Escape(selector) + @"\s*\{([^}]*)\}")
            .Select(m => m.Groups[1].Value));

        Assert.Contains("white-space: nowrap", body);
        Assert.Contains("overflow: hidden", body);
        Assert.Contains("text-overflow: ellipsis", body);
    }
}
