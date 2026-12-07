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
}
