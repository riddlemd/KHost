using KHost.UserInterface.Services.WhatsNew;

namespace KHost.UnitTests.UserInterface.Services.WhatsNew;

/// <summary>The "What's new" section of a release's notes, as the release page writes them.</summary>
public class ReleaseNotesReaderTests
{
    // The shape of the 2.7.0 notes: a download table, What's new by area, a plugin-author section and
    // GitHub's tail.
    private const string Notes = """
        ## Download

        | | Install | No install (portable) |
        |---|---|---|
        | **Windows** | [KHost.App-win-Setup.exe](https://github.com/riddlemd/KHost/releases/download/v2.7.0/KHost.App-win-Setup.exe) (257 MB) | x |

        KHost 2.6.0 on Windows updates by itself.

        ## What's new

        **Closing KHost**
        - Closing KHost now asks **Close KHost?** with three choices.
        - The venue's "when closing" options are gone.

        **Singer queue**
        - **Skip** now follows steps (**Edit Venue › Queue & singers › What Skip does**).
          It replaces the old Skip setting.

        ## For plugin authors

        - Plugin contracts are now **1.7.0**.

        **VirusTotal scans**: [Windows installer](https://www.virustotal.com/gui/file/abc) (no detections)

        **Full Changelog**: https://github.com/riddlemd/KHost/compare/v2.6.0...v2.7.0
        """;

    private static string Text(IReadOnlyList<NotesInline> runs) => string.Concat(runs.Select(r => r.Text));

    [Fact]
    public void ReadsOnlyWhatsNew_ByArea()
    {
        var blocks = ReleaseNotesReader.WhatsNew(Notes);

        Assert.Collection(blocks,
            b => Assert.Equal("Closing KHost", Text(Assert.IsType<NotesHeading>(b).Text)),
            b => Assert.Equal(2, Assert.IsType<NotesList>(b).Items.Count),
            b => Assert.Equal("Singer queue", Text(Assert.IsType<NotesHeading>(b).Text)),
            b => Assert.Single(Assert.IsType<NotesList>(b).Items));
    }

    [Fact]
    public void LeavesOutWhatIsForTheReleasePage()
    {
        var all = string.Join(" ", Flatten(ReleaseNotesReader.WhatsNew(Notes)));

        Assert.DoesNotContain("Setup.exe", all);
        Assert.DoesNotContain("1.7.0", all);
        Assert.DoesNotContain("VirusTotal", all);
        Assert.DoesNotContain("Full Changelog", all);
    }

    /// <summary>2.6.0's notes have no section after What's new: its tail sits inside it.</summary>
    [Fact]
    public void LeavesOutTheTail_WhenItSitsInsideWhatsNew()
    {
        const string notes = """
            ## What's new

            **Queue**
            - One.

            **For plugin authors**: plugin contracts 1.6.0 adds lyrics-file helpers.

            **VirusTotal scans**: [Windows installer](https://www.virustotal.com/gui/file/abc)

            **Full Changelog**: https://github.com/riddlemd/KHost/compare/v2.5.0...v2.6.0
            """;

        var blocks = ReleaseNotesReader.WhatsNew(notes);

        Assert.Equal(2, blocks.Count);
        Assert.DoesNotContain("1.6.0", string.Join(" ", Flatten(blocks)));
    }

    [Fact]
    public void AContinuationLine_JoinsItsItem()
    {
        var list = ReleaseNotesReader.WhatsNew(Notes).OfType<NotesList>().Last();

        Assert.EndsWith("What Skip does). It replaces the old Skip setting.", Text(list.Items[0].Text));
    }

    [Fact]
    public void BoldInsideAnItem_StaysBold()
    {
        var item = ReleaseNotesReader.WhatsNew(Notes).OfType<NotesList>().First().Items[0];

        Assert.Contains(item.Text, r => r is { Text: "Close KHost?", Bold: true });
        Assert.Contains(item.Text, r => r is { Bold: false } && r.Text.StartsWith("Closing KHost now asks", StringComparison.Ordinal));
    }

    [Fact]
    public void NoWhatsNewSection_ReadsNothing()
    {
        Assert.Empty(ReleaseNotesReader.WhatsNew("## What's Changed\n* Fix by @someone in #12"));
        Assert.Empty(ReleaseNotesReader.WhatsNew(null));
        Assert.Empty(ReleaseNotesReader.WhatsNew(""));
    }

    [Theory]
    [InlineData("## What's new")]
    [InlineData("## What’s new")]
    [InlineData("##   what's New  ")]
    public void FindsTheHeading_HoweverItIsTyped(string heading)
        => Assert.Single(ReleaseNotesReader.WhatsNew(heading + "\n\nHello."));

    /// <summary>GitHub writes a video dragged into the notes as its address alone on a line.</summary>
    [Theory]
    [InlineData("https://github.com/user-attachments/assets/c0c0f888-78d4-4457-ae32-eb1a2dd5f575")]
    [InlineData("https://example.com/clips/restart-button.mp4")]
    [InlineData("""<video src="https://example.com/a.webm" controls></video>""")]
    public void AVideoLine_IsAVideo(string line)
    {
        var block = Assert.Single(ReleaseNotesReader.WhatsNew($"## What's new\n\n{line}\n"));

        Assert.StartsWith("https://", Assert.IsType<NotesVideo>(block).Url);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=aqz-KE-bpKQ")]
    [InlineData("https://youtube.com/watch?feature=share&v=aqz-KE-bpKQ&t=30s")]
    [InlineData("https://m.youtube.com/watch?v=aqz-KE-bpKQ")]
    [InlineData("https://youtu.be/aqz-KE-bpKQ?si=abc")]
    [InlineData("https://www.youtube.com/embed/aqz-KE-bpKQ")]
    [InlineData("https://www.youtube-nocookie.com/embed/aqz-KE-bpKQ")]
    [InlineData("https://www.youtube.com/shorts/aqz-KE-bpKQ")]
    [InlineData("[The Restart button](https://youtu.be/aqz-KE-bpKQ)")]
    public void AYouTubeLine_IsAYouTubeVideo(string line)
    {
        var block = Assert.Single(ReleaseNotesReader.WhatsNew($"## What's new\n\n{line}\n"));

        var video = Assert.IsType<NotesYouTube>(block);
        Assert.Equal("aqz-KE-bpKQ", video.VideoId);
        Assert.Equal("https://www.youtube.com/watch?v=aqz-KE-bpKQ", video.WatchUrl);
    }

    /// <summary>Only YouTube's own hosts and id shape: anything else stays a link in a paragraph.</summary>
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://www.youtube.com/watch?v=aqz-KE-bpKQ\"><script>")]
    [InlineData("https://notyoutube.com/watch?v=aqz-KE-bpKQ")]
    [InlineData("https://www.youtube.com/channel/UC1234567890")]
    [InlineData("See https://youtu.be/aqz-KE-bpKQ for the new button.")]
    public void AnythingElse_IsNotAYouTubeVideo(string line)
        => Assert.IsNotType<NotesYouTube>(Assert.Single(ReleaseNotesReader.WhatsNew($"## What's new\n\n{line}\n")));

    [Theory]
    [InlineData("![The new dialog](https://github.com/user-attachments/assets/1234-abcd)", "The new dialog")]
    [InlineData("""<img width="800" alt="Close KHost" src="https://github.com/user-attachments/assets/1234-abcd" />""", "Close KHost")]
    public void APictureLine_IsAPicture(string line, string alt)
    {
        var block = Assert.Single(ReleaseNotesReader.WhatsNew($"## What's new\n\n{line}\n"));

        var image = Assert.IsType<NotesImage>(block);
        Assert.Equal("https://github.com/user-attachments/assets/1234-abcd", image.Url);
        Assert.Equal(alt, image.Alt);
    }

    /// <summary>A plain http address in an image or video line is not media: the console only loads https.</summary>
    [Fact]
    public void AnInsecureMediaLine_StaysText()
    {
        var block = Assert.Single(ReleaseNotesReader.WhatsNew("## What's new\n\n![x](http://example.com/a.png)\n"));

        Assert.IsType<NotesParagraph>(block);
    }

    [Fact]
    public void NestedItems_HangUnderTheirParent()
    {
        var list = Assert.IsType<NotesList>(Assert.Single(ReleaseNotesReader.WhatsNew("## What's new\n\n- Parent\n  - Child one\n  - Child two\n- Next\n")));

        Assert.Equal(2, list.Items.Count);
        Assert.Equal(["Child one", "Child two"], list.Items[0].Children!.Items.Select(i => Text(i.Text)));
        Assert.Null(list.Items[1].Children);
    }

    [Fact]
    public void AHashHeading_IsAHeading()
    {
        var blocks = ReleaseNotesReader.WhatsNew("## What's new\n\n### Screen\nText.\n");

        Assert.Equal("Screen", Text(Assert.IsType<NotesHeading>(blocks[0]).Text));
        Assert.IsType<NotesParagraph>(blocks[1]);
    }

    [Fact]
    public void ReadInlines_ReadsCodeItalicAndLinks()
    {
        var runs = ReleaseNotesReader.ReadInlines("Set `Updates:Channel`, *really*, see [the wiki](https://github.com/riddlemd/KHost/wiki) or https://example.com/a.");

        Assert.Contains(runs, r => r is { Text: "Updates:Channel", Code: true });
        Assert.Contains(runs, r => r is { Text: "really", Italic: true });
        Assert.Contains(runs, r => r is { Text: "the wiki", Url: "https://github.com/riddlemd/KHost/wiki" });
        // The sentence's full stop isn't part of the address.
        Assert.Contains(runs, r => r is { Text: "https://example.com/a", Url: "https://example.com/a" });
    }

    /// <summary>A link to anything but a web page keeps its words and loses the link.</summary>
    [Theory]
    [InlineData("[click](javascript:alert(1))")]
    [InlineData("[open](file:///C:/Windows)")]
    public void ALinkThatIsNotAWebPage_IsJustText(string markdown)
    {
        var runs = ReleaseNotesReader.ReadInlines(markdown);

        Assert.All(runs, r => Assert.Null(r.Url));
    }

    /// <summary>HTML in the notes is shown as the text it is, never run.</summary>
    [Fact]
    public void Html_StaysText()
    {
        var block = Assert.Single(ReleaseNotesReader.WhatsNew("## What's new\n\n<script>alert(1)</script> hi\n"));

        Assert.Equal("<script>alert(1)</script> hi", Text(Assert.IsType<NotesParagraph>(block).Text));
    }

    [Theory]
    [InlineData("snake_case_name stays", "snake_case_name stays")]
    [InlineData("2*3*4 stays", "2*3*4 stays")]
    [InlineData(@"an \*escaped\* star", "an *escaped* star")]
    public void MarksInsideWords_StayText(string markdown, string text)
    {
        var runs = ReleaseNotesReader.ReadInlines(markdown);

        Assert.Equal(text, Text(runs));
        Assert.All(runs, r => Assert.False(r.Italic));
    }

    private static IEnumerable<string> Flatten(IEnumerable<NotesBlock> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case NotesHeading h: yield return Text(h.Text); break;
                case NotesParagraph p: yield return Text(p.Text); break;
                case NotesList l:
                    foreach (var i in l.Items) yield return Text(i.Text);
                    break;
            }
        }
    }
}
