namespace KHost.UserInterface.Services.WhatsNew;

/// <summary>One release's "What's new", read from its GitHub release notes.</summary>
/// <param name="Version">The release's version, without the tag's <c>v</c>.</param>
/// <param name="PageUrl">The release's page on GitHub.</param>
/// <param name="Blocks">The "What's new" section; empty when the notes have none.</param>
public sealed record ReleaseNotes(string Version, string PageUrl, IReadOnlyList<NotesBlock> Blocks);

/// <summary>A block of release notes. The console draws each kind itself: the notes never reach the
/// page as markup, so nothing in them can run in the console.</summary>
public abstract record NotesBlock;

/// <summary>A heading inside "What's new" (a <c>###</c> line, or a line that is bold and nothing else,
/// as <c>**Singer queue**</c>).</summary>
public sealed record NotesHeading(IReadOnlyList<NotesInline> Text) : NotesBlock;

public sealed record NotesParagraph(IReadOnlyList<NotesInline> Text) : NotesBlock;

public sealed record NotesList(IReadOnlyList<NotesListItem> Items) : NotesBlock;

/// <param name="Children">A list indented under this item, or null.</param>
public sealed record NotesListItem(IReadOnlyList<NotesInline> Text, NotesList? Children);

/// <summary>A video: a line holding only a video's address, which is how GitHub writes a video
/// dragged into the notes.</summary>
public sealed record NotesVideo(string Url) : NotesBlock;

public sealed record NotesImage(string Url, string Alt) : NotesBlock;

/// <summary>A YouTube video: a line holding only a YouTube link. GitHub shows it as a link; the
/// console plays it (see <c>WhatsNewEndpoints</c> for why through a page of its own).</summary>
/// <param name="VideoId">YouTube's 11-character id, checked: it goes into an address.</param>
public sealed record NotesYouTube(string VideoId) : NotesBlock
{
    public string WatchUrl => $"https://www.youtube.com/watch?v={VideoId}";
}

/// <summary>A run of text in one style; a link when <see cref="Url"/> is set.</summary>
public sealed record NotesInline(string Text, bool Bold = false, bool Italic = false, bool Code = false, string? Url = null);
