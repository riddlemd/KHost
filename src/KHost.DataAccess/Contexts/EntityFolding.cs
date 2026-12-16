using System.Text;
using KHost.Abstractions.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using KHost.Common.Orthography;
using Unidecode.NET;

namespace KHost.DataAccess.Contexts;

/// <summary>Keeps every folded column in step with the text it mirrors.</summary>
/// <remarks>Applied on save rather than in the model, so nothing writing through EF forgets.</remarks>
internal static class EntityFolding
{
    // Named rather than relying on Unidecoder.Algorithm, which is process-wide mutable state
    // anything in the process could flip, changing what every stored folded value means.
    private const UnidecodeAlgorithm Algorithm = UnidecodeAlgorithm.Complete;

    // Named, not nameof: most are shadow properties, kept off the models a plugin sees.
    internal const string SearchFolded = "SearchFolded";
    internal const string NameFolded = "NameFolded";

    /// <summary>What a folded column adds to the name of the column it folds.</summary>
    internal const string FoldedSuffix = "Folded";
    internal const string NotesFolded = "NotesFolded";
    internal const string TitleFolded = "TitleFolded";
    internal const string ArtistFolded = "ArtistFolded";
    internal const string FilePathFolded = "FilePathFolded";

    /// <summary>Transliterates to ASCII and lowercases: "Björk" to "bjork".</summary>
    /// <remarks>Accents and non-Latin scripts both reduce to something a host can type.</remarks>
    internal static string Fold(string? value)
        => string.IsNullOrEmpty(value) ? string.Empty : value.Unidecode(Algorithm).ToLowerInvariant().Trim();

    /// <summary><see cref="Fold"/> with stylised spellings resolved first; media only.</summary>
    /// <remarks>A roster singer called "P!nk" is a different person from "Pink".</remarks>
    internal static string FoldMedia(string? value) => Fold(StylisedSpelling.ResolveToPlainSpelling(value));

    /// <summary>A file path in the one case <see cref="StringComparison.OrdinalIgnoreCase"/> compares
    /// in: two paths fold alike exactly when that comparison calls them equal.</summary>
    /// <remarks>Stored on every platform, so the column means the same wherever the database goes;
    /// only macOS and Windows look paths up by it, since Linux paths are case-sensitive.</remarks>
    internal static string FoldPath(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var upper = value.ToUpperInvariant();
        if (string.Equals(value, upper, StringComparison.OrdinalIgnoreCase)) return upper;

        // A few characters uppercase to one the comparison keeps apart (ſ to S), so those stay as they are.
        var folded = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            var up = Rune.ToUpperInvariant(rune);
            folded.Append(string.Equals(rune.ToString(), up.ToString(), StringComparison.OrdinalIgnoreCase) ? up : rune);
        }

        return folded.ToString();
    }

    internal static void Apply(ChangeTracker changeTracker)
    {
        foreach (var entry in changeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
                continue;

            switch (entry.Entity)
            {
                case Media media:
                    Refold(entry, SearchFolded, () => FoldMedia($"{media.Title} {media.Artist}"), nameof(Media.Title), nameof(Media.Artist));
                    Refold(entry, TitleFolded, () => FoldMedia(media.Title), nameof(Media.Title));
                    Refold(entry, ArtistFolded, () => FoldMedia(media.Artist), nameof(Media.Artist));
                    Refold(entry, FilePathFolded, () => FoldPath(media.FilePath), nameof(Media.FilePath));
                    break;

                case KHostUser user:
                    Refold(entry, NameFolded, () => Fold(user.Name), nameof(KHostUser.Name));
                    break;

                case Venue venue:
                    Refold(entry, NameFolded, () => Fold(venue.Name), nameof(Venue.Name));
                    break;

                case KHostUserGroup group:
                    Refold(entry, NameFolded, () => Fold(group.Name), nameof(KHostUserGroup.Name));
                    break;

                case Tip tip:
                    Refold(entry, NotesFolded, () => Fold(tip.Notes), nameof(Tip.Notes));
                    break;

                case MediaPool pool:
                    Refold(entry, NameFolded, () => Fold(pool.Name), nameof(MediaPool.Name));
                    break;

                case VisualisationPlaylist playlist:
                    Refold(entry, NameFolded, () => Fold(playlist.Name), nameof(VisualisationPlaylist.Name));
                    break;
            }
        }
    }

    // A modified entry is refolded only when the text it mirrors is itself being written. A partial
    // update (fingerprints on a row loaded minutes ago) would otherwise rewrite the folded columns
    // from its stale copy of that text, undoing a rename made in between.
    private static void Refold(EntityEntry entry, string property, Func<string> fold, params string[] sources)
    {
        if (entry.State == EntityState.Modified && !sources.Any(source => entry.Property(source).IsModified))
            return;

        Set(entry, property, fold());
    }

    // Marked modified explicitly: a partial update writes only the properties it was told to. Null is
    // not the empty fold: a shadow column attached from a detached entity starts null and must be written.
    private static void Set(EntityEntry entry, string property, string folded)
    {
        var column = entry.Property(property);

        if (column.CurrentValue is string current && current == folded)
            return;

        column.CurrentValue = folded;
        column.IsModified = true;
    }
}
