using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

[Trait("Category", "Database")]
public class VenuesRepositoryTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private readonly VenuesRepository _repository;

    public VenuesRepositoryTests()
        => _repository = new VenuesRepository(_database, NullLogger<BaseRepository<Venue>>.Instance);

    // A DbUpdateException out of a Blazor event handler is an unhandled exception: the console shows
    // its error bar. A name already in use is the host's to correct, so it is said plainly.
    [Fact]
    public async Task CreateAsync_RejectsADuplicateName()
    {
        await _repository.CreateAsync(new Venue { Name = "The Alley" });

        var taken = await Assert.ThrowsAsync<KHostException>(
            () => _repository.CreateAsync(new Venue { Name = "The Alley" }));

        Assert.Equal("There is already a venue called “The Alley”.", taken.WhatHappened);
        Assert.Equal("KH-VENUE-NAME-TAKEN", taken.ReferenceCode);
        Assert.Equal("Name", taken.Field);
    }

    [Fact]
    public async Task UpdateAsync_RejectsRenamingOntoAnotherVenuesName()
    {
        await _repository.CreateAsync(new Venue { Name = "The Alley" });
        var annex = await _repository.CreateAsync(new Venue { Name = "The Annex" });

        var renamed = (await _repository.ReadAsync(annex.Id))!;
        renamed.Name = "The Alley";

        var taken = await Assert.ThrowsAsync<KHostException>(() => _repository.UpdateAsync(renamed));

        Assert.Equal("KH-VENUE-NAME-TAKEN", taken.ReferenceCode);
        Assert.Equal("Name", taken.Field);
        Assert.Equal("The Annex", (await _repository.ReadAsync(annex.Id))!.Name);
    }

    /// <summary>What is true of the room rather than the computer is stored with the venue, and a venue
    /// saved before they moved there reads as naming neither.</summary>
    [Fact]
    public async Task UpdateAsync_KeepsTheRoomsOwnSettings_AndAVenueSavedBeforeThemNamesNone()
    {
        var venue = await _repository.CreateAsync(new Venue { Name = "The Alley" });
        Assert.Null((await _repository.ReadAsync(venue.Id))!.Settings.NightEndsAt);
        Assert.Equal(0, (await _repository.ReadAsync(venue.Id))!.Settings.LyricsOffsetMilliseconds);

        var edited = (await _repository.ReadAsync(venue.Id))!;
        edited.Settings.NightEndsAt = new TimeOnly(2, 30);
        edited.Settings.LyricsOffsetMilliseconds = -120;
        await _repository.UpdateAsync(edited);

        Assert.Equal(new TimeOnly(2, 30), (await _repository.ReadAsync(venue.Id))!.Settings.NightEndsAt);
        Assert.Equal(-120, (await _repository.ReadAsync(venue.Id))!.Settings.LyricsOffsetMilliseconds);
    }

    [Fact]
    public async Task CreateAsync_AllowsDistinctNames()
    {
        await _repository.CreateAsync(new Venue { Name = "The Alley" });
        await _repository.CreateAsync(new Venue { Name = "The Alley Annex" });

        Assert.True(await _repository.HasAnyAsync());
    }

    /// <summary>The corner and QR size enums were renamed from ScreenCorner and ScreenQrSize. A venue
    /// saved before that holds them by number, and must open with the same choices.</summary>
    [Fact]
    public async Task ReadAsync_SettingsSavedBeforeTheOverlayEnumsWereRenamed_LoadTheSameChoices()
    {
        var venue = await _repository.CreateAsync(new Venue { Name = "The Alley" });

        // What an older host wrote: TopRight, Large, TopLeft.
        using (var context = _database.CreateDbContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                "UPDATE Venues SET Settings = json_set(Settings, '$.QrCodeCorner', 2, '$.QrCodeSize', 2, '$.BreakMusicCardCorner', 3) WHERE Id = {0}",
                venue.Id);
        }

        var settings = (await _repository.ReadAsync(venue.Id))!.Settings;

        Assert.Equal(OverlayCorner.TopRight, settings.QrCodeCorner);
        Assert.Equal(QrCodeSize.Large, settings.QrCodeSize);
        Assert.Equal(OverlayCorner.TopLeft, settings.BreakMusicCardCorner);
    }

    /// <summary>DefaultVolume and SongBackgrounds were removed from the model but stay in every venue
    /// an older host saved; those keys must be passed over, not refuse the row.</summary>
    [Fact]
    public async Task ReadAsync_SettingsHoldingRemovedKeys_LoadTheRest()
    {
        var venue = await _repository.CreateAsync(new Venue
        {
            Name = "The Alley",
            Settings = new Venue.VenueSettings { MarqueeMessage = "Last call" },
        });

        using (var context = _database.CreateDbContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                "UPDATE Venues SET Settings = json_set(Settings, '$.DefaultVolume', 30, '$.SongBackgrounds', json('[\"a.mp4\",\"b.mp4\"]')) WHERE Id = {0}",
                venue.Id);
        }

        var settings = (await _repository.ReadAsync(venue.Id))!.Settings;

        Assert.Equal("Last call", settings.MarqueeMessage);
    }

    /// <summary>What a CD+G plays over is stored with the venue by number, and a venue saved before the
    /// choice existed (no key at all, so no backfill) keeps the disc's own background.</summary>
    [Fact]
    public async Task CdgBackground_IsStoredByNumber_AndAVenueSavedBeforeItKeepsTheDiscs()
    {
        var venue = await _repository.CreateAsync(new Venue
        {
            Name = "The Alley",
            Settings = new Venue.VenueSettings { CdgBackground = CdgBackground.ShowVenue },
        });
        Assert.Equal(CdgBackground.ShowVenue, (await _repository.ReadAsync(venue.Id))!.Settings.CdgBackground);

        using (var context = _database.CreateDbContext())
        {
            var stored = await context.Database
                .SqlQueryRaw<string>("SELECT json_type(Settings, '$.CdgBackground') || ':' || json_extract(Settings, '$.CdgBackground') AS Value FROM Venues WHERE Id = {0}", venue.Id)
                .SingleAsync();
            Assert.Equal("integer:1", stored);

            // What a host before 2.8.0 wrote.
            await context.Database.ExecuteSqlRawAsync(
                "UPDATE Venues SET Settings = json_remove(Settings, '$.CdgBackground') WHERE Id = {0}", venue.Id);
        }

        Assert.Equal(CdgBackground.KeepDisc, (await _repository.ReadAsync(venue.Id))!.Settings.CdgBackground);
    }

    /// <summary>By number, not by name, which is why the rename needed no migration and why the
    /// values must never be reordered.</summary>
    [Fact]
    public async Task CreateAsync_StoresTheOverlayEnumsByNumber()
    {
        var venue = await _repository.CreateAsync(new Venue
        {
            Name = "The Alley",
            Settings = new Venue.VenueSettings { QrCodeCorner = OverlayCorner.BottomLeft, QrCodeSize = QrCodeSize.Small },
        });

        using var context = _database.CreateDbContext();
        var stored = await context.Database
            .SqlQueryRaw<string>(
                "SELECT json_type(Settings, '$.QrCodeCorner') || ':' || json_extract(Settings, '$.QrCodeCorner') || ',' || json_extract(Settings, '$.QrCodeSize') AS Value FROM Venues WHERE Id = {0}",
                venue.Id)
            .SingleAsync();

        Assert.Equal("integer:1,0", stored);
    }

    /// <summary>ExtraLarge was appended after Large, so it has to persist and read back as 3, not
    /// collide with an earlier step.</summary>
    [Fact]
    public async Task CreateAsync_StoresAndReadsBackExtraLarge()
    {
        var venue = await _repository.CreateAsync(new Venue
        {
            Name = "The Alley",
            Settings = new Venue.VenueSettings { QrCodeSize = QrCodeSize.ExtraLarge },
        });

        using (var context = _database.CreateDbContext())
        {
            var stored = await context.Database
                .SqlQueryRaw<int>(
                    "SELECT json_extract(Settings, '$.QrCodeSize') AS Value FROM Venues WHERE Id = {0}",
                    venue.Id)
                .SingleAsync();

            Assert.Equal(3, stored);
        }

        var settings = (await _repository.ReadAsync(venue.Id))!.Settings;
        Assert.Equal(QrCodeSize.ExtraLarge, settings.QrCodeSize);
    }

    /// <summary>A venue that never saved a word list reads back none (so it follows the built-in one),
    /// an emptied list reads back empty rather than none, and a saved list keeps its rows in order.</summary>
    [Fact]
    public async Task UpdateAsync_TheWordFilter_KeepsNoneEmptyAndAListApart()
    {
        var venue = await _repository.CreateAsync(new Venue { Name = "The Alley" });
        Assert.Null((await _repository.ReadAsync(venue.Id))!.Settings.LyricWordReplacements);

        var edited = (await _repository.ReadAsync(venue.Id))!;
        edited.Settings.LyricWordFilterEnabled = true;
        edited.Settings.LyricWordReplacements = new LyricWordReplacements
        {
            Words = [new() { Word = "damn", Replacement = "darn" }, new() { Word = "heck*" }],
        };
        await _repository.UpdateAsync(edited);

        var settings = (await _repository.ReadAsync(venue.Id))!.Settings;
        Assert.True(settings.LyricWordFilterEnabled);
        Assert.Equal([("damn", "darn"), ("heck*", "")], settings.LyricWordReplacements!.Words.Select(w => (w.Word, w.Replacement)));

        var emptied = (await _repository.ReadAsync(venue.Id))!;
        emptied.Settings.LyricWordReplacements = new LyricWordReplacements();
        await _repository.UpdateAsync(emptied);
        Assert.Empty((await _repository.ReadAsync(venue.Id))!.Settings.LyricWordReplacements!.Words);

        var restored = (await _repository.ReadAsync(venue.Id))!;
        restored.Settings.LyricWordReplacements = null;
        await _repository.UpdateAsync(restored);
        Assert.Null((await _repository.ReadAsync(venue.Id))!.Settings.LyricWordReplacements);
    }

    /// <summary>The console saves a venue it read earlier (not tracked), so the layout's components
    /// arrive as a fresh list; saving must replace the stored one, however many there were.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task UpdateAsync_AVenueReadEarlier_SavesItsNewLayout(int savedBefore)
    {
        var venue = await _repository.CreateAsync(new Venue
        {
            Name = "The Alley",
            Settings = new Venue.VenueSettings
            {
                ScreenLayout = savedBefore == 0 ? null : new ScreenLayout
                {
                    Items = [.. Enumerable.Range(0, savedBefore).Select(i => new ScreenLayoutItem
                        { Item = ScreenItem.Marquee + i, Slot = ScreenSlot.Bottom, Order = i })],
                },
            },
        });

        var edited = (await _repository.ReadAsync(venue.Id))!;
        edited.Settings.MarqueeMessage = "Last call";
        edited.Settings.ScreenLayout = new ScreenLayout
        {
            TopGap = 1,
            MarginBottom = 5.1,
            MarginLeft = 0.5,
            Items =
            [
                new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Top, Order = 0, Moments = ScreenMoments.All },
                new() { Item = ScreenItem.GuestQrCode, Slot = ScreenSlot.Top, Order = 1, Size = ScreenItemSize.Large },
                new() { Item = ScreenItem.LyricProgress, Slot = ScreenSlot.Bottom, Order = 0 },
            ],
        };

        await _repository.UpdateAsync(edited);

        var settings = (await _repository.ReadAsync(venue.Id))!.Settings;
        Assert.Equal("Last call", settings.MarqueeMessage);
        Assert.Equal(1, settings.ScreenLayout!.TopGap);
        Assert.Equal(
            [(ScreenItem.Marquee, ScreenSlot.Top), (ScreenItem.GuestQrCode, ScreenSlot.Top), (ScreenItem.LyricProgress, ScreenSlot.Bottom)],
            settings.ScreenLayout.Items.Select(i => (i.Item, i.Slot)));
        Assert.Equal(ScreenItemSize.Large, settings.ScreenLayout.Items[1].Size);
        Assert.Equal((null, 5.1, 0.5, null), (settings.ScreenLayout.MarginTop, settings.ScreenLayout.MarginBottom,
            settings.ScreenLayout.MarginLeft, settings.ScreenLayout.MarginRight));

        // And saved again, unchanged: the console's second Save of the same dialog.
        await _repository.UpdateAsync((await _repository.ReadAsync(venue.Id))!);
        Assert.Equal(3, (await _repository.ReadAsync(venue.Id))!.Settings.ScreenLayout!.Items.Count);
    }

    public void Dispose() => _database.Dispose();
    /// <summary>Remote sign-ups are the queue's lock, open at every launch: a venue never keeps them,
    /// so a closed room can't carry over into the next night.</summary>
    [Fact]
    public async Task RemoteSignups_AreNeverStoredOnTheVenue()
    {
        var venue = await _repository.CreateAsync(new Venue
        {
            Name = "The Alley",
            Settings = new Venue.VenueSettings { AllowGuestRemote = false },
        });

        using var context = _database.CreateDbContext();
        var stored = await context.Database
            .SqlQueryRaw<int>(
                "SELECT count(*) AS Value FROM Venues WHERE Id = {0} AND json_type(Settings, '$.AllowGuestRemote') IS NOT NULL",
                venue.Id)
            .SingleAsync();

        Assert.Equal(0, stored);
    }
}
