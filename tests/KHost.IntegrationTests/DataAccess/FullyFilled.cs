using System.Collections;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace KHost.IntegrationTests.DataAccess;

/// <summary>Fills every column the database maps for an entity, and compares two of them column by
/// column, read off the EF model rather than listed by hand.</summary>
/// <remarks>
/// <para>Driven by the model, so a column or a list added later is filled and checked with no edit
/// here: a venue's delete broke for a month because the tests' venues never held the list that broke
/// it. Every mapped property gets a value other than the one a new object has (a nullable is set,
/// a flag is flipped, an enum moves to another member), the same one for the same seed; every
/// owned type is built, and every owned list (including one inside JSON settings) gets two items.</para>
/// <para>Left alone: keys, shadow properties, and <c>…Folded</c> columns (the context computes those
/// on save). Navigations to other tables (a pool's lines, a singer's groups) are the test's to
/// build, since their rows must exist; so is any foreign key, which the test points at a real row.</para>
/// </remarks>
internal static class FullyFilled
{
    private const string FoldedSuffix = "Folded";

    private static readonly DateTime Night = new(2026, 11, 14, 21, 0, 0, DateTimeKind.Utc);

    private static readonly Lazy<IModel> LazyModel = new(() =>
    {
        using var context = new DefaultContext(new DbContextOptionsBuilder<DefaultContext>().UseSqlite("Data Source=:memory:").Options);
        return context.GetService<IDesignTimeModel>().Model;
    });

    private static IModel Model => LazyModel.Value;

    /// <summary>Sets every mapped column and owned type of <paramref name="entity"/>; a different
    /// <paramref name="seed"/> gives different values, for an edit.</summary>
    public static T Fill<T>(T entity, int seed = 1) where T : class
    {
        Fill(entity, EntityType(typeof(T)), seed);
        return entity;
    }

    /// <summary>Every mapped column of <paramref name="actual"/> that differs from
    /// <paramref name="expected"/>, as "Path: expected → actual"; empty when they match.</summary>
    public static List<string> Differences<T>(T expected, T actual, params string[] ignore) where T : class
    {
        var differences = new List<string>();
        Compare(expected, actual, EntityType(typeof(T)), typeof(T).Name, ignore.ToHashSet(), differences);
        return differences;
    }

    /// <summary>Asserts <paramref name="actual"/> holds every mapped column of
    /// <paramref name="expected"/>, naming each one that doesn't.</summary>
    public static void AssertSame<T>(T expected, T actual, params string[] ignore) where T : class
    {
        Assert.NotNull(actual);
        Assert.Empty(Differences(expected, actual, ignore));
    }

    /// <summary>The mapped columns this helper fills for <typeparamref name="T"/>, owned types
    /// included, so a test can prove it reached the list it is about.</summary>
    public static IReadOnlyList<string> Columns<T>() where T : class
    {
        var columns = new List<string>();
        Walk(EntityType(typeof(T)), typeof(T).Name, columns);
        return columns;

        static void Walk(IEntityType type, string path, List<string> columns)
        {
            columns.AddRange(Filled(type).Select(p => $"{path}.{p.Name}"));
            foreach (var navigation in OwnedNavigations(type))
                Walk(navigation.TargetEntityType, $"{path}.{navigation.Name}{(navigation.IsCollection ? "[]" : "")}", columns);
        }
    }

    /// <summary>The mapped columns and owned types of <paramref name="entity"/> still holding what a
    /// new object holds: empty for a record <see cref="Fill{T}"/> made.</summary>
    public static List<string> Unfilled<T>(T entity) where T : class
    {
        var unfilled = new List<string>();
        Walk(entity, EntityType(typeof(T)), typeof(T).Name, unfilled);
        return unfilled;

        static void Walk(object entity, IEntityType type, string path, List<string> unfilled)
        {
            var fresh = Activator.CreateInstance(type.ClrType)!;
            unfilled.AddRange(Filled(type).Where(p => SameValue(Get(fresh, p), Get(entity, p))).Select(p => $"{path}.{p.Name}"));

            foreach (var navigation in OwnedNavigations(type))
            {
                var at = $"{path}.{navigation.Name}";
                switch (Get(entity, navigation))
                {
                    case null:
                        unfilled.Add(at);
                        break;
                    case IEnumerable items when navigation.IsCollection:
                        var list = items.Cast<object>().ToList();
                        if (list.Count == 0) unfilled.Add(at);
                        for (var i = 0; i < list.Count; i++) Walk(list[i], navigation.TargetEntityType, $"{at}[{i}]", unfilled);
                        break;
                    case var owned:
                        Walk(owned, navigation.TargetEntityType, at, unfilled);
                        break;
                }
            }
        }
    }

    private static IEntityType EntityType(Type clrType)
        => Model.FindEntityType(clrType) ?? throw new InvalidOperationException($"{clrType.Name} is not mapped.");

    private static IEnumerable<IProperty> Filled(IEntityType type)
        => type.GetProperties().Where(p => !p.IsShadowProperty() && !p.IsPrimaryKey() && !p.Name.EndsWith(FoldedSuffix, StringComparison.Ordinal));

    private static IEnumerable<INavigation> OwnedNavigations(IEntityType type)
        => type.GetNavigations().Where(n => n.TargetEntityType.IsOwned() && n.ForeignKey.PrincipalEntityType == type);

    private static void Fill(object entity, IEntityType type, int seed)
    {
        foreach (var property in Filled(type))
        {
            var current = Get(entity, property);
            Set(entity, property, Make(property.ClrType, property.Name, seed, current, property.GetMaxLength()));
        }

        foreach (var navigation in OwnedNavigations(type))
        {
            var target = navigation.TargetEntityType;
            if (navigation.IsCollection)
            {
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(target.ClrType))!;
                for (var i = 0; i < 2; i++)
                {
                    var item = Activator.CreateInstance(target.ClrType)!;
                    Fill(item, target, seed * 10 + i);
                    list.Add(item);
                }

                SetNavigation(entity, navigation, list);
            }
            else
            {
                var owned = Activator.CreateInstance(target.ClrType)!;
                Fill(owned, target, seed);
                SetNavigation(entity, navigation, owned);
            }
        }
    }

    private static object? Get(object entity, IPropertyBase property)
        => property.PropertyInfo is { GetMethod: not null } info ? info.GetValue(entity) : property.FieldInfo?.GetValue(entity);

    private static void Set(object entity, IPropertyBase property, object? value)
    {
        if (property.PropertyInfo is { SetMethod: not null } info)
            info.SetValue(entity, value);
        else if (property.FieldInfo is { } field)
            field.SetValue(entity, value);
        else
            throw new InvalidOperationException($"{entity.GetType().Name}.{property.Name} can't be set.");
    }

    private static void SetNavigation(object entity, INavigation navigation, object value)
    {
        if (navigation.PropertyInfo is { SetMethod: not null } info && info.PropertyType.IsInstanceOfType(value))
        {
            info.SetValue(entity, value);
            return;
        }

        // A list property typed as an array or with no setter: fill the one the object holds.
        if (Get(entity, navigation) is IList held && !held.IsReadOnly)
        {
            held.Clear();
            foreach (var item in (IList)value) held.Add(item);
            return;
        }

        Set(entity, navigation, value);
    }

    /// <summary>A value of <paramref name="type"/> that is not <paramref name="current"/>.</summary>
    private static object? Make(Type type, string name, int seed, object? current, int? maxLength = null)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null)
            return Make(underlying, name, seed, current, maxLength);

        var salt = name.Aggregate(0, (sum, c) => sum + c) % 50;

        object value = type switch
        {
            _ when type == typeof(string) => Fit($"{name} {seed}", maxLength),
            _ when type == typeof(bool) => current is bool flag ? !flag : true,
            _ when type.IsEnum => OtherMember(type, seed + salt, current),
            _ when type == typeof(int) => 7 + seed * 13 + salt,
            _ when type == typeof(long) => 7_000L + seed * 13 + salt,
            _ when type == typeof(short) => (short)(7 + seed * 13 + salt),
            _ when type == typeof(byte) => (byte)(7 + seed * 13 + salt),
            _ when type == typeof(double) => 0.25 + seed + salt / 100.0,
            _ when type == typeof(float) => 0.25f + seed + salt / 100f,
            _ when type == typeof(decimal) => 0.25m + seed + salt / 100m,
            _ when type == typeof(Guid) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{name} {seed}")).AsSpan(0, 16)),
            _ when type == typeof(DateTime) => Night.AddDays(seed).AddMinutes(salt),
            _ when type == typeof(DateTimeOffset) => new DateTimeOffset(Night.AddDays(seed).AddMinutes(salt)),
            _ when type == typeof(TimeSpan) => TimeSpan.FromSeconds(30 + seed * 11 + salt),
            _ when type == typeof(DateOnly) => DateOnly.FromDateTime(Night.AddDays(seed + salt)),
            _ when type == typeof(TimeOnly) => TimeOnly.FromDateTime(Night.AddMinutes(seed + salt)),
            _ when type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>) => MakeDictionary(type, name, seed),
            _ when type.IsArray => MakeList(type.GetElementType()!, name, seed, asArray: true),
            _ when type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type) => MakeList(type.GetGenericArguments()[0], name, seed, asArray: false),
            _ when type.IsClass => MakeObject(type, seed),
            _ => throw new NotSupportedException($"No value made for {name} ({type.Name})."),
        };

        // Numbers may land on a default by chance; move them off it.
        if (Equals(value, current) && value is int number)
            value = number + 1;

        return value;
    }

    private static string Fit(string text, int? maxLength)
        => maxLength is { } max && text.Length > max ? text[^max..] : text;

    private static object OtherMember(Type type, int seed, object? current)
    {
        var members = Enum.GetValues(type).Cast<object>().Where(m => !Equals(m, current)).ToList();
        return members.Count == 0 ? current! : members[seed % members.Count];
    }

    private static object MakeDictionary(Type type, string name, int seed)
    {
        var arguments = type.GetGenericArguments();
        var dictionary = (IDictionary)Activator.CreateInstance(type)!;
        for (var i = 0; i < 2; i++)
            dictionary[Make(arguments[0], $"{name}Key{i}", seed + i, null)!] = Make(arguments[1], $"{name}Value{i}", seed + i, null);
        return dictionary;
    }

    private static object MakeList(Type element, string name, int seed, bool asArray)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
        for (var i = 0; i < 2; i++)
            list.Add(Make(element, $"{name}{i}", seed + i, null));

        if (!asArray)
            return list;

        var array = Array.CreateInstance(element, list.Count);
        list.CopyTo(array, 0);
        return array;
    }

    /// <summary>A value stored through a converter (a performance's background, as JSON): every
    /// settable property filled the same way.</summary>
    private static object MakeObject(Type type, int seed)
    {
        var instance = Activator.CreateInstance(type)!;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p is { CanWrite: true, CanRead: true }))
            property.SetValue(instance, Make(property.PropertyType, property.Name, seed, property.GetValue(instance)));
        return instance;
    }

    private static void Compare(object expected, object? actual, IEntityType type, string path, HashSet<string> ignore, List<string> differences)
    {
        if (actual is null)
        {
            differences.Add($"{path}: missing");
            return;
        }

        foreach (var property in Filled(type))
        {
            var at = $"{path}.{property.Name}";
            if (ignore.Contains(at))
                continue;

            var want = Get(expected, property);
            var got = Get(actual, property);
            if (!SameValue(want, got))
                differences.Add($"{at}: {Show(want)} → {Show(got)}");
        }

        foreach (var navigation in OwnedNavigations(type))
        {
            var at = $"{path}.{navigation.Name}";
            if (ignore.Contains(at))
                continue;

            var want = Get(expected, navigation);
            var got = Get(actual, navigation);
            if (want is null || got is null)
            {
                if (want is not null || got is not null)
                    differences.Add($"{at}: {Show(want)} → {Show(got)}");
                continue;
            }

            if (!navigation.IsCollection)
            {
                Compare(want, got, navigation.TargetEntityType, at, ignore, differences);
                continue;
            }

            var wantItems = ((IEnumerable)want).Cast<object>().ToList();
            var gotItems = ((IEnumerable)got).Cast<object>().ToList();
            if (wantItems.Count != gotItems.Count)
            {
                differences.Add($"{at}: {wantItems.Count} items → {gotItems.Count}");
                continue;
            }

            for (var i = 0; i < wantItems.Count; i++)
                Compare(wantItems[i], gotItems[i], navigation.TargetEntityType, $"{at}[{i}]", ignore, differences);
        }
    }

    /// <summary>SQLite hands a DateTime back unspecified, so the instant is compared; anything stored
    /// as JSON (a dictionary, a converted object) by its JSON.</summary>
    private static bool SameValue(object? want, object? got) => (want, got) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        (DateTime a, DateTime b) => a.Ticks == b.Ticks,
        _ when want.GetType().IsPrimitive || want is string or decimal or Guid or TimeSpan or DateTimeOffset or Enum => Equals(want, got),
        _ => JsonSerializer.Serialize(want) == JsonSerializer.Serialize(got),
    };

    private static string Show(object? value) => value switch
    {
        null => "null",
        string text => $"\"{text}\"",
        IEnumerable and not string => JsonSerializer.Serialize(value),
        _ when value.GetType().IsClass => JsonSerializer.Serialize(value),
        _ => value.ToString() ?? "",
    };
}
