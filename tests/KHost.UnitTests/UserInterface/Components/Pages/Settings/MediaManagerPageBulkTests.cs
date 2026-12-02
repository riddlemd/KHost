using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>Each row a bulk edit or delete changes announces the library; the page reads the
/// table once for the whole batch, not once per row.</summary>
public class MediaManagerPageBulkTests : BunitContext
{
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly List<Media> _rows = [Song("Today"), Song("Disarm"), Song("Zero"), Song("Rocket")];

    public MediaManagerPageBulkTests()
    {
        this.AddKHostTestDefaults(broker: _broker, dialogs: _dialogs, media: _media);

        var settings = Substitute.For<IAppSettingsService>();
        settings.Current.Returns(new AppSettings());

        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(settings);

        // The page renders its dialogs eagerly, so their dependencies have to be present too.
        Services.AddSingleton(Substitute.For<IMediaFileParsingService>());
        Services.AddSingleton(Substitute.For<IMediaImportService>());
        Services.AddSingleton(Substitute.For<IMediaPoolService>());
        Services.AddSingleton(Substitute.For<KHost.DataAccess.Repositories.IMediaRepository>());

        _media.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<SortDescriptor?>(), Arg.Any<MediaSearchOptions>())
            .Returns(_ => new PaginatedResult<Media> { Items = [.. _rows], TotalCount = _rows.Count, PageNumber = 1, PageSize = 25 });

        // As the real service does: every change announces the library.
        _media.DeleteAsync(Arg.Any<Guid>()).Returns(call =>
        {
            _rows.RemoveAll(m => m.Id == call.Arg<Guid>());
            _broker.Announce(new MediaLibraryChanged());
            return Task.FromResult(true);
        });
        _media.UpdateAsync(Arg.Any<Media>()).Returns(call =>
        {
            _broker.Announce(new MediaLibraryChanged());
            return Task.CompletedTask;
        });

        _dialogs.ShowConfirmationAsync(Arg.Any<string>(), Arg.Any<Func<Task>>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>())
            .Returns(call => ConfirmAsync(call.ArgAt<Func<Task>>(1)));
        _dialogs.RequestBulkEditAsync(Arg.Any<IReadOnlyList<Media>>(), Arg.Any<Func<BulkEditMediaModel, Task>>(), Arg.Any<Action?>(), Arg.Any<Action?>())
            .Returns(call => call.ArgAt<Func<BulkEditMediaModel, Task>>(1)(new BulkEditMediaModel { UpdateArtist = true, Artist = "Pumpkins" }));
    }

    [Fact]
    public async Task DeletingSeveralRows_ReadsTheTableOnce()
    {
        var cut = RenderWithAllTicked();

        await cut.Find(".kh-media-manager__bulk-edit-menu .kh-button--danger").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("tbody tr")));
        Assert.Equal(1, SearchCount());
    }

    [Fact]
    public async Task EditingSeveralRows_ReadsTheTableOnce()
    {
        var cut = RenderWithAllTicked();

        await cut.Find(".kh-media-manager__bulk-edit-menu .kh-split-btn__primary").ClickAsync(new MouseEventArgs());

        await _media.Received(_rows.Count).UpdateAsync(Arg.Any<Media>());
        Assert.Equal(1, SearchCount());
    }

    private IRenderedComponent<MediaManagerPage> RenderWithAllTicked()
    {
        var cut = Render<MediaManagerPage>();
        cut.Find("thead .kh-media-manager__select-icon").Click();
        Assert.Contains($"Edit {_rows.Count} Selected", cut.Find(".kh-media-manager__bulk-edit-menu").TextContent);
        _media.ClearReceivedCalls();
        return cut;
    }

    private static async Task<bool> ConfirmAsync(Func<Task> onConfirm)
    {
        await onConfirm();
        return true;
    }

    private int SearchCount() => _media.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IMediaService.SearchAsync));

    private static Media Song(string title) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        Artist = "The Smashing Pumpkins",
        Type = MediaType.Karaoke,
        Status = MediaStatus.Ready,
        FilePath = $"/tmp/{title}.mp4",
        DateAdded = new DateTime(2026, 8, 26, 12, 0, 0, DateTimeKind.Utc),
    };
}
