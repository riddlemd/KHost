using System.Text.Json;
using KHost.Abstractions.Models;
using KHost.DataAccess.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KHost.DataAccess.Contexts;

internal class DefaultContext : DbContext
{
    public DbSet<Media> Media { get; set; }
    public DbSet<Venue> Venues { get; set; }
    public DbSet<KHostUser> Users { get; set; }
    public DbSet<KHostUserGroup> UserGroups { get; set; }
    public DbSet<Performance> Performances { get; set; }
    public DbSet<Tip> Tips { get; set; }
    public DbSet<KHostUserForeignKey> UserForeignKeys { get; set; }
    public DbSet<MediaPool> MediaPools { get; set; }
    public DbSet<MediaPoolEntry> MediaPoolEntries { get; set; }
    public DbSet<VisualisationPlaylist> VisualisationPlaylists { get; set; }
    public DbSet<VisualisationEntry> VisualisationEntries { get; set; }
    public DbSet<HostSettings> HostSettings { get; set; }
    public DbSet<MediaSongVolume> MediaSongVolumes { get; set; }
    public DbSet<NightEvent> NightEvents { get; set; }

    public DefaultContext(DbContextOptions<DefaultContext> options) : base(options)
    {

    }

    // Both overloads, because callers use each: EF does not route one through the other.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EntityFolding.Apply(ChangeTracker);
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EntityFolding.Apply(ChangeTracker);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        SqliteSortKeys.Register(modelBuilder);

        modelBuilder.Entity<Media>(entity =>
        {
            entity.Property(e => e.FilePath)
                .IsRequired()
                .HasMaxLength(500);

            entity.Property(e => e.Title)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property(e => e.Artist)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property(e => e.Format)
                .IsRequired()
                .HasMaxLength(10);

            // Longer than any provider needs, because the name is the provider's to choose and a
            // truncated one names nobody.
            entity.Property(e => e.Source)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(e => e.Notes)
                .HasMaxLength(1000);

            entity.Property(e => e.SourceKey)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property<string>(EntityFolding.SearchFolded)
                .IsRequired()
                .HasMaxLength(600);

            entity.Property<string>(EntityFolding.TitleFolded)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property<string>(EntityFolding.ArtistFolded)
                .IsRequired()
                .HasMaxLength(255);

            // Folding keeps a path's length, so it fits wherever FilePath does.
            entity.Property<string>(EntityFolding.FilePathFolded)
                .IsRequired()
                .HasMaxLength(500);

            entity.Property(e => e.SampledHash)
                .HasMaxLength(64);

            entity.Property(e => e.ContentHash)
                .HasMaxLength(64);

            // No index on Title or Artist: every sort and search reads the folded columns. Nor one
            // on Type alone: the two indexes below lead with it, so they serve a filter on type too.
            entity.HasIndex(e => e.FilePath).IsUnique();
            // Not unique: a library built on Linux may hold Song.mp4 and song.mp4 as two files.
            entity.HasIndex(EntityFolding.FilePathFolded);
            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.DateAdded);

            // Type leads because every listing filters on it before sorting by title or artist.
            entity.HasIndex(nameof(KHost.Abstractions.Models.Media.Type), EntityFolding.TitleFolded);
            entity.HasIndex(nameof(KHost.Abstractions.Models.Media.Type), EntityFolding.ArtistFolded);

            // Import dedup looks rows up by size first; neither hash is unique, because the same
            // file legitimately exists under two paths until one of them is skipped.
            entity.HasIndex(e => e.FileSize);
            entity.HasIndex(e => e.ContentHash);
        });

        modelBuilder.Entity<MediaPool>(entity =>
        {
            entity.Property(e => e.Name)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property<string>(EntityFolding.NameFolded)
                .IsRequired()
                .HasMaxLength(255);

            entity.HasIndex(e => e.Purpose);
            entity.HasIndex(e => e.VenueId);

            entity.HasMany(e => e.Entries)
                .WithOne()
                .HasForeignKey(e => e.MediaPoolId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaPoolEntry>(entity =>
        {
            entity.Ignore(e => e.IsPool);

            entity.HasIndex(e => e.MediaPoolId);
            entity.HasIndex(e => e.ChildPoolId);

            // Restrict, not Cascade: deleting a nested pool must fail loudly rather than quietly
            // empty out every parent that referenced it mid-show.
            entity.HasOne<MediaPool>()
                .WithMany()
                .HasForeignKey(e => e.ChildPoolId)
                .OnDelete(DeleteBehavior.Restrict);

            // A media row deleted from the library takes its pool lines with it. The alternative
            // is an entry pointing at nothing, which the selector would have to skip forever.
            entity.HasOne<Media>()
                .WithMany()
                .HasForeignKey(e => e.MediaId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VisualisationPlaylist>(entity =>
        {
            entity.Property(e => e.Name)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property(e => e.NameFolded)
                .IsRequired()
                .HasMaxLength(255);

            entity.HasMany(e => e.Entries)
                .WithOne()
                .HasForeignKey(e => e.VisualisationPlaylistId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VisualisationEntry>(entity =>
        {
            // No foreign key to a preset or a video: deleting either leaves the entry naming
            // nothing, which draws black rather than vanishing from the host's list.
            entity.Property(e => e.PresetName)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property(e => e.Color)
                .IsRequired()
                .HasMaxLength(7);

            entity.HasIndex(e => e.VisualisationPlaylistId);
        });

        modelBuilder.Entity<Venue>(entity =>
        {
            ConfigureNameFoldedAndNotes(entity, nameMaxLength: 255);

            entity.Property(e => e.Address)
                .HasMaxLength(500);

            entity.Property(e => e.Phone)
                .HasMaxLength(20);

            entity.OwnsOne(e => e.Settings, settings =>
            {
                settings.ToJson();
                // The queue's lock, open at every launch: reported on the venue, never kept there.
                settings.Ignore(s => s.AllowGuestRemote);
                settings.OwnsOne(s => s.QueueRotation);
                settings.OwnsOne(s => s.ScreenLayout, layout => layout.OwnsMany(l => l.Items));
                settings.OwnsOne(s => s.LyricWordReplacements, list => list.OwnsMany(l => l.Words));
                settings.OwnsOne(s => s.SkipSteps, list => list.OwnsMany(l => l.Steps));
            });

            entity.HasIndex(e => e.Name)
                .IsUnique();
        });

        modelBuilder.Entity<KHostUser>(entity =>
        {
            ConfigureNameFoldedAndNotes(entity, nameMaxLength: 255);

            // Uniqueness is on the folded name, not on Name COLLATE NOCASE: NOCASE folds ASCII
            // only, so it let "ZOË" and "zoë" both exist as separate singers.
            entity.HasIndex(EntityFolding.NameFolded).IsUnique();
            entity.HasIndex(e => e.CreatedDate);
        });

        modelBuilder.Entity<KHostUser>()
            .HasMany(u => u.Groups)
            .WithMany(g => g.Users)
            // No string name: that makes a shared-type entity, and context.Set<UserGroupMembership>()
            // then throws at runtime while this still compiles.
            .UsingEntity<UserGroupMembership>(
                l => l.HasOne<KHostUserGroup>().WithMany().HasForeignKey(m => m.GroupId),
                r => r.HasOne<KHostUser>().WithMany().HasForeignKey(m => m.UserId),
                j =>
                {
                    j.HasKey(m => new { m.GroupId, m.UserId });
                    j.ToTable("UserGroupMemberships");
                });

        modelBuilder.Entity<KHostUser>()
            .HasMany(u => u.Tips)
            .WithOne()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<KHostUser>()
            .HasMany(u => u.ForeignKeys)
            .WithOne()
            .HasForeignKey(k => k.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<KHostUserForeignKey>(entity =>
        {
            entity.Property(e => e.Source)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(e => e.Key)
                .IsRequired()
                .HasMaxLength(255);

            // The pair, not the key alone: two providers may well hand out the same string, and
            // the point of the constraint is that one provider's id reaches one singer.
            entity.HasIndex(e => new { e.Source, e.Key }).IsUnique();

            // A source dropping its own ephemeral keys in bulk reads this.
            entity.HasIndex(e => e.IsEphemeral);
        });

        modelBuilder.Entity<KHostUserGroup>(entity =>
        {
            entity.Property(e => e.Name)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property<string>(EntityFolding.NameFolded)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(e => e.Description)
                .HasMaxLength(500);

            entity.HasIndex(e => e.Name).IsUnique();

            entity.Property(e => e.ExcludeFromSingerQueue)
                .HasDefaultValue(false);

            entity.HasData(
                new
                {
                    Id = new Guid("00000000-0000-0000-0000-000000000001"),
                    Name = "Admins",
                    NameFolded = "admins",
                    Description = "Full access to all management features",
                    // Staff, not somebody waiting to sing.
                    ExcludeFromSingerQueue = true
                },
                new
                {
                    Id = new Guid("00000000-0000-0000-0000-000000000002"),
                    Name = "Regulars",
                    NameFolded = "regulars",
                    Description = "Frequent singer",
                    ExcludeFromSingerQueue = false
                },
                new
                {
                    Id = new Guid("00000000-0000-0000-0000-000000000003"),
                    Name = "Hosts",
                    NameFolded = "hosts",
                    Description = "Hosts the show; their own settings win over the venue's",
                    // A host may still sing.
                    ExcludeFromSingerQueue = false
                }
            );
        });

        modelBuilder.Entity<HostSettings>(entity =>
        {
            entity.HasKey(e => e.UserId);

            entity.Property(e => e.Overrides)
                .IsRequired();

            // A host deleted as a user takes their settings with them.
            entity.HasOne<KHostUser>()
                .WithOne()
                .HasForeignKey<HostSettings>(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaSongVolume>(entity =>
        {
            entity.HasKey(e => e.MediaId);

            // A file removed from the library takes its level with it.
            entity.HasOne<Media>()
                .WithOne()
                .HasForeignKey<MediaSongVolume>(e => e.MediaId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NightEvent>(entity =>
        {
            entity.Property(e => e.SingerName).HasMaxLength(255);
            entity.Property(e => e.SongTitle).HasMaxLength(500);
            entity.Property(e => e.SongArtist).HasMaxLength(500);
            entity.Property(e => e.Note).HasMaxLength(1000);

            // Read a night at a time. No foreign keys, as for a performance: deleting a singer, a
            // song or a venue leaves the record of the night standing.
            entity.HasIndex(e => e.OccurredAt);
        });

        modelBuilder.Entity<Performance>(entity =>
        {
            entity.Property(e => e.SungAs)
                .HasMaxLength(255);

            entity.Property(e => e.SingerNotes)
                .HasMaxLength(255);

            // A comparer by content: by reference, a level changed in place on a tracked row is
            // never seen as a change and never saved.
            entity.Property(e => e.VoiceVolumes)
                .HasConversion(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => v == null ? null : JsonSerializer.Deserialize<Dictionary<string, int>>(v, (JsonSerializerOptions?)null),
                    new ValueComparer<Dictionary<string, int>?>(
                        (a, b) => a == null ? b == null : b != null && a.Count == b.Count && !a.Except(b).Any(),
                        v => v == null ? 0 : v.Aggregate(0, (hash, pair) => hash ^ HashCode.Combine(pair.Key, pair.Value)),
                        v => v == null ? null : new Dictionary<string, int>(v)));

            // Compared by its JSON for the same reason: a tracked row edited in place must be saved.
            entity.Property(e => e.Background)
                .HasConversion(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => v == null ? null : JsonSerializer.Deserialize<PerformanceBackground>(v, (JsonSerializerOptions?)null),
                    new ValueComparer<PerformanceBackground?>(
                        (a, b) => JsonSerializer.Serialize(a, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(b, (JsonSerializerOptions?)null),
                        v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null).GetHashCode(),
                        v => v == null ? null : JsonSerializer.Deserialize<PerformanceBackground>(JsonSerializer.Serialize(v, (JsonSerializerOptions?)null), (JsonSerializerOptions?)null)));

            // Indexed, deliberately without foreign keys: deleting a song, a singer or a venue
            // must leave the record of who sang what standing rather than cascade it away.
            entity.HasIndex(e => e.SingerId);
            entity.HasIndex(e => e.MediaId);
            entity.HasIndex(e => e.VenueId);
            entity.HasIndex(e => e.CreatedDate);
            // ReadQueuedAsync runs on every console-panel redraw; without this it scans all performance history.
            entity.HasIndex(e => e.QueuePosition).HasFilter("\"QueuePosition\" IS NOT NULL");
        });

        modelBuilder.Entity<Tip>(entity =>
        {
            entity.Property<string>(EntityFolding.NotesFolded)
                .IsRequired()
                .HasMaxLength(1000);

            entity.Property(e => e.Notes)
                .HasMaxLength(1000);

            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.VenueId);
            entity.HasIndex(e => e.CreatedDate);
        });
    }

    /// <summary>Venue and KHostUser configure this identical trio; by name rather than lambda, since
    /// NameFolded is a model property on Venue and a shadow property on KHostUser.</summary>
    private static void ConfigureNameFoldedAndNotes(EntityTypeBuilder entity, int nameMaxLength)
    {
        entity.Property("Name").IsRequired().HasMaxLength(nameMaxLength);
        entity.Property<string>(EntityFolding.NameFolded).IsRequired().HasMaxLength(nameMaxLength);
        entity.Property("Notes").HasMaxLength(1000);
    }
}
