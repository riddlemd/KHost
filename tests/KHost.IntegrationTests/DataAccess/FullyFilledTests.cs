using KHost.Abstractions.Models;

namespace KHost.IntegrationTests.DataAccess;

/// <summary>The CRUD tests are only as full as the records <see cref="FullyFilled"/> makes: every
/// mapped column of every entity a repository writes leaves its default, and every owned type and
/// list is built, so a column the helper skipped would show here rather than pass unchecked.</summary>
[Trait("Category", "Database")]
public class FullyFilledTests
{
    [Fact]
    public void Fill_LeavesNoMappedColumnOrOwnedListAtItsDefault()
    {
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new Venue { Name = "" })));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new Media { FilePath = "", Title = "" })));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new MediaPool { Name = "" })));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new MediaPoolEntry())));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new Performance())));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new Tip())));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new KHostUser { Name = "" })));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new KHostUserGroup { Name = "" })));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new KHostUserForeignKey { Source = "", Key = "" })));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new VisualisationPlaylist { Name = "" })));
        Assert.Empty(FullyFilled.Unfilled(FullyFilled.Fill(new VisualisationEntry())));
    }

    [Fact]
    public void Differences_NamesAColumnThatDidNotSurvive()
    {
        var saved = FullyFilled.Fill(new Venue { Name = "" });
        var read = FullyFilled.Fill(new Venue { Name = "" });
        read.Id = saved.Id;
        read.Settings.LyricWordReplacements!.Words[1].Replacement = "lost";

        var difference = Assert.Single(FullyFilled.Differences(saved, read));

        Assert.StartsWith("Venue.Settings.LyricWordReplacements.Words[1].Replacement:", difference);
    }
}
