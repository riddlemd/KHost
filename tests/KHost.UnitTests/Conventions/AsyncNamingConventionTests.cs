using System.Reflection;
using System.Runtime.CompilerServices;

namespace KHost.UnitTests.Conventions;

// .editorconfig cannot express this: naming rules have no return-type predicate, so they key
// off the `async` keyword and never see `Task Foo() => Bar()`.
public class AsyncNamingConventionTests
{
    private static readonly Assembly[] Assemblies = HostAssemblies.All;

    [Fact]
    public void TaskReturningMethods_AcrossAllAssemblies_EndInAsync()
    {
        var offenders = Find(Assemblies.SelectMany(a => a.GetTypes()));

        Assert.True(
            offenders.Length == 0,
            $"Task-returning methods must end in 'Async':{Environment.NewLine}{string.Join(Environment.NewLine, offenders)}");
    }

    [Fact]
    public void Find_FlagsATaskMethodKHostNamed()
        => Assert.Equal([$"{typeof(OwnName).FullName}.Load"], Find([typeof(OwnName)]));

    /// <summary>An override keeps the name the library gave it (Velopack's update sources, for one): KHost
    /// can't rename it, so it is the library's convention, not KHost's.</summary>
    [Fact]
    public void Find_PassesAnOverrideOfALibrarysMethod()
        => Assert.Empty(Find([typeof(LibraryOverride)]));

    internal static string[] Find(IEnumerable<Type> types) => types
        .Where(t => !t.IsDefined(typeof(CompilerGeneratedAttribute), false))
        .SelectMany(t => t.GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.DeclaredOnly))
        .Where(m => !m.IsSpecialName
                 && !m.IsDefined(typeof(CompilerGeneratedAttribute), false)
                 && !m.Name.Contains('<'))
        .Where(ReturnsTask)
        .Where(m => !m.Name.EndsWith("Async", StringComparison.Ordinal))
        .Where(m => m.GetBaseDefinition().DeclaringType?.Assembly == m.DeclaringType!.Assembly)
        .Select(m => $"{m.DeclaringType!.FullName}.{m.Name}")
        .Distinct()
        .Order()
        .ToArray();

    private sealed class OwnName
    {
        public Task Load() => Task.CompletedTask;
    }

    private sealed class LibraryOverride() : Velopack.Sources.GithubSource("https://github.com/riddlemd/KHost", null, false)
    {
        protected override Task<Velopack.Sources.GithubRelease[]> GetReleases(bool includePrereleases) => Task.FromResult<Velopack.Sources.GithubRelease[]>([]);
    }

    private static bool ReturnsTask(MethodInfo method)
    {
        var returnType = method.ReturnType;

        if (returnType == typeof(Task) || returnType == typeof(ValueTask)) return true;
        if (!returnType.IsGenericType) return false;

        var definition = returnType.GetGenericTypeDefinition();

        return definition == typeof(Task<>) || definition == typeof(ValueTask<>);
    }
}
