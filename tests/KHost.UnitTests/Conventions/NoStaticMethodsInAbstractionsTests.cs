using System.Collections.Immutable;
using System.Xml.Linq;
using KHost.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace KHost.UnitTests.Conventions;

/// <summary>KH0001 needs both the analyzer reference and the .editorconfig severity to hold.</summary>
public class NoStaticMethodsInAbstractionsTests
{
    [Fact]
    public async Task Analyzer_StaticMethod_ReportsKH0001AtThatMethod()
    {
        const string source = "public class Sample { public static int Twice(int x) => x * 2; }";

        var diagnostics = await AnalyzeAsync(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NoStaticMethodsAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Equal("Twice", source[diagnostic.Location.SourceSpan.Start..diagnostic.Location.SourceSpan.End]);
    }

    [Fact]
    public async Task Analyzer_StaticLocalFunction_ReportsKH0001AtThatFunction()
    {
        const string source = "public class Sample { public int Twice(int x) { return Helper(x); static int Helper(int y) => y * 2; } }";

        var diagnostics = await AnalyzeAsync(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NoStaticMethodsAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Contains("'Helper'", diagnostic.GetMessage());
        Assert.Equal("Helper", source[diagnostic.Location.SourceSpan.Start..diagnostic.Location.SourceSpan.End]);
    }

    [Fact]
    public async Task Analyzer_InstanceMembersAndPlainLocalFunction_ReportNothing()
    {
        const string source = "public class Sample { public Sample() { } public int Value { get; set; } public int Twice(int x) { return Helper(x); int Helper(int y) => y * 2; } }";

        var diagnostics = await AnalyzeAsync(source);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Abstractions_ReferencesTheAnalyzer_AsAnAnalyzer()
    {
        var references = XDocument.Load(Path.Combine(SourceDirectory(), "KHost.Abstractions", "KHost.Abstractions.csproj"))
            .Descendants("ProjectReference")
            .Where(reference => reference.Attribute("Include")!.Value.Contains("KHost.Analyzers"))
            .ToList();

        var analyzer = Assert.Single(references);

        Assert.Equal("Analyzer", analyzer.Attribute("OutputItemType")?.Value);

        // Referencing the output as well would put the analyzer's assembly (and its Roslyn
        // dependencies) into what a plugin redistributes.
        Assert.Equal("false", analyzer.Attribute("ReferenceOutputAssembly")?.Value);
    }

    /// <summary>The descriptor ships Hidden so it can travel solution-wide; this raises it here.</summary>
    [Fact]
    public void Abstractions_RaisesTheRule_ToAnError()
    {
        var configuration = Path.Combine(SourceDirectory(), "KHost.Abstractions", ".editorconfig");

        Assert.True(File.Exists(configuration), $"KH0001 is only fatal via {configuration}, which is missing.");
        Assert.Contains("dotnet_diagnostic.KH0001.severity = error", File.ReadAllText(configuration));
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source)
    {
        var compilation = CSharpCompilation.Create(
            "Sample",
            [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        return await compilation
            .WithAnalyzers([new NoStaticMethodsAnalyzer()])
            .GetAnalyzerDiagnosticsAsync();
    }

    // Walked up rather than hardcoded: the depth from the test binary to the root changes with
    // BaseOutputPath, which this repo's build redirects.
    private static string SourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (directory.GetFiles("KHost.slnx").Length > 0)
                return Path.Combine(directory.FullName, "src");
        }

        throw new InvalidOperationException(
            $"No KHost.slnx above {AppContext.BaseDirectory}, so the repository root could not be found.");
    }
}
