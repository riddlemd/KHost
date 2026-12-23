using System.Text;
using System.Text.RegularExpressions;

namespace KHost.UnitTests.Conventions;

// Scoped SCSS owns every visual rule. A runtime value reaches it as a --custom-property set
// inline (SongControlSlider.razor), so a literal property in markup is always a rule in the wrong file.
public partial class RazorStyleConventionTests
{
    [Fact]
    public void Razor_HasNoStyleElementsInlineCodeBlocksOrLiteralInlineStyles()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();

        foreach (var file in RazorFiles(Path.Combine(root, "src")))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetRelativePath(root, file);

            if (StyleElement().IsMatch(text))
                offenders.Add($"{name}: <style> element");
            if (CodeBlock().IsMatch(text))
                offenders.Add($"{name}: inline @code block; use a code-behind partial");
            foreach (var declaration in LiteralDeclarations(text))
                offenders.Add($"{name}: literal inline style `{declaration}`");
        }

        Assert.True(
            offenders.Count == 0,
            $"Move these into the component's .razor.scss; inline style may only set --custom-properties:{Environment.NewLine}{string.Join(Environment.NewLine, offenders)}");
    }

    /// <summary>A list takes the list class: the text-box class on a select draws right only because
    /// a fallback rule copies the list's look, and it misses every rule written for selects.</summary>
    [Fact]
    public void Razor_SelectsUseTheListClass_NotTheTextBoxClass()
    {
        var root = RepositoryRoot();

        var offenders = RazorFiles(Path.Combine(root, "src"))
            .Where(file => SelectWithTextBoxClass().IsMatch(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(root, file))
            .ToList();

        Assert.True(offenders.Count == 0, $"Use kh-form-select on these selects:{Environment.NewLine}{string.Join(Environment.NewLine, offenders)}");
    }

    // The rule's own checks: Razor takes a style attribute in either kind of quote.
    [Theory]
    [InlineData("<div style=\"color: red\"></div>")]
    [InlineData("<div style='color: red'></div>")]
    [InlineData("<div style = 'width: @(Pct)%'></div>")]
    [InlineData("<div style='--kh-x: @(Pct)%; color: red'></div>")]
    public void LiteralDeclarations_FlagsALiteralStyleInEitherQuote(string markup)
    {
        Assert.NotEmpty(LiteralDeclarations(markup));
    }

    [Theory]
    [InlineData("<div style=\"--kh-x: @(Pct.ToString(\"F1\"))%\"></div>")]
    [InlineData("<div style='--kh-x: @(Pct)%'></div>")]
    [InlineData("<div style=\"@Style\"></div>")]
    [InlineData("<div style='@Style'></div>")]
    public void LiteralDeclarations_PassesCustomPropertiesAndBareExpressions(string markup)
    {
        Assert.Empty(LiteralDeclarations(markup));
    }

    // A bare `@Expr` value is built in C# and cannot be read from markup; the code-behind owns it.
    internal static IEnumerable<string> LiteralDeclarations(string text)
    {
        foreach (Match start in StyleAttribute().Matches(text))
        {
            var value = ReadValue(text, start.Index + start.Length, start.Groups["quote"].Value[0]);
            foreach (var declaration in value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (declaration.StartsWith("--", StringComparison.Ordinal) || BareExpression().IsMatch(declaration))
                    continue;
                yield return declaration;
            }
        }
    }

    // Razor expressions can hold quotes of their own (`@(x.ToString("F1"))`), so the closing quote
    // is the first one (of the kind that opened the value) outside a balanced `@( ... )`. Each
    // expression collapses to `@()`.
    private static string ReadValue(string text, int index, char quote)
    {
        var value = new StringBuilder();
        while (index < text.Length && text[index] != quote)
        {
            if (text[index] == '@' && index + 1 < text.Length && text[index + 1] == '(')
            {
                var depth = 0;
                index++;
                do
                {
                    if (text[index] == '(') depth++;
                    else if (text[index] == ')') depth--;
                    index++;
                } while (depth > 0 && index < text.Length);
                value.Append("@()");
                continue;
            }

            value.Append(text[index++]);
        }

        return value.ToString();
    }

    private static IEnumerable<string> RazorFiles(string directory) =>
        Directory.EnumerateFiles(directory, "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj" or "node_modules"));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return directory!.FullName;
    }

    [GeneratedRegex(@"<style[\s>]", RegexOptions.IgnoreCase)]
    private static partial Regex StyleElement();

    [GeneratedRegex(@"^\s*@code\s*\{", RegexOptions.Multiline)]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"\sstyle\s*=\s*(?<quote>[""'])", RegexOptions.IgnoreCase)]
    private static partial Regex StyleAttribute();

    [GeneratedRegex(@"<select\b[^>]*\bclass\s*=\s*""[^""]*\bkh-form-control\b", RegexOptions.IgnoreCase)]
    private static partial Regex SelectWithTextBoxClass();

    [GeneratedRegex(@"^@[A-Za-z_][A-Za-z0-9_.]*$")]
    private static partial Regex BareExpression();
}
