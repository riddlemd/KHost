using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>The bulk-edit button counts only rows the host can see ticked: a sort or a search that
/// replaces the rows starts the selection again, as a page move does.</summary>
public class MediaManagerPageSelectionTests : BunitContext
{
    private const string BulkEdit = ".kh-media-manager__bulk-edit-menu";
    private const string SearchBox = "form.kh-panel__form-row input";

    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();

    public MediaManagerPageSelectionTests()
    {
        this.AddKHostTestDefaults(media: _media);

        _settings.Current.Returns(new AppSettings());

        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(_settings);

        // The page renders its dialogs eagerly, so their dependencies have to be present too.
        Services.AddSingleton(Substitute.For<IMediaFileParsingService>());
        Services.AddSingleton(Substitute.For<IMediaImportService>());
        Services.AddSingleton(Substitute.For<IMediaPoolService>());
        Services.AddSingleton(Substitute.For<KHost.DataAccess.Repositories.IMediaRepository>());

        _media.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<SortDescriptor?>(), Arg.Any<MediaSearchOptions>())
            .Returns(_ => new PaginatedResult<Media> { Items = [Song("Today"), Song("Disarm")], TotalCount = 2, PageNumber = 1, PageSize = 25 });
    }

    [Fact]
    public async Task SortingTheTable_ClearsTheSelection()
    {
        var cut = RenderWithTwoTicked();

        await cut.Find("th.kh-table__col--sortable").ClickAsync(new MouseEventArgs());

        Assert.Empty(cut.FindAll(BulkEdit));
    }

    [Fact]
    public async Task SearchingAgain_ClearsTheSelection()
    {
        var cut = RenderWithTwoTicked();

        cut.Find(SearchBox).Input("pumpkins");
        await cut.Find(SearchBox).KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        Assert.Empty(cut.FindAll(BulkEdit));
    }

    private IRenderedComponent<MediaManagerPage> RenderWithTwoTicked()
    {
        var cut = Render<MediaManagerPage>();
        cut.FindAll("tbody .kh-media-manager__select-icon")[0].Click();
        cut.FindAll("tbody .kh-media-manager__select-icon")[1].Click();
        Assert.Contains("Edit 2 Selected", cut.Find(BulkEdit).TextContent);
        return cut;
    }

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
