using System.Text;
using System.Text.RegularExpressions;

namespace KHost.UserInterface.Services.WhatsNew;

/// <summary>Reads the "What's new" section out of a release's notes, as the release workflow and
/// whoever edits the notes write them in Markdown.</summary>
/// <remarks>Only the plain Markdown the notes use is read: headings, paragraphs, bullet lists (two
/// levels), bold, italic, code, links, and lines that are a picture or a video. Anything else, HTML
/// included, comes through as the text it is. The Download table, the plugin-author notes and
/// GitHub's VirusTotal and changelog lines are left out: they're for the release page.</remarks>
public static partial class ReleaseNotesReader
{
    [GeneratedRegex(@"^##\s+What(?:'|’)s\s+new\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex WhatsNewHeading();

    [GeneratedRegex(@"^#{1,2}\s")]
    private static partial Regex SectionHeading();

    [GeneratedRegex(@"^#{3,6}\s+(.+?)\s*#*\s*$")]
    private static partial Regex SubHeading();

    [GeneratedRegex(@"^\*\*([^*]+?)\*\*:?$")]
    private static partial Regex BoldLine();

    [GeneratedRegex(@"^(\s*)[-*+]\s+(.*)$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^\*\*(?:VirusTotal|Full Changelog|For plugin authors)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ReleasePageOnly();

    [GeneratedRegex(@"^https?://(?:www\.|m\.)?youtube\.com/watch\?(?:[^\s#]*&)?v=([A-Za-z0-9_-]{11})(?:[&#]\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex YouTubeWatch();

    [GeneratedRegex(@"^https?://youtu\.be/([A-Za-z0-9_-]{11})(?:[?#]\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex YouTubeShort();

    [GeneratedRegex(@"^https?://(?:www\.)?youtube(?:-nocookie)?\.com/(?:embed|shorts|live)/([A-Za-z0-9_-]{11})(?:[?#]\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex YouTubePath();

    [GeneratedRegex(@"^\[[^\]]*\]\((\S+)\)$")]
    private static partial Regex LinkAlone();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}$")]
    private static partial Regex YouTubeIdShape();

    [GeneratedRegex(@"^https://github\.com/user-attachments/assets/[0-9A-Za-z-]+$")]
    private static partial Regex AttachedFile();

    [GeneratedRegex(@"^https://\S+\.(?:mp4|webm|mov|m4v)(?:\?\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex VideoAddress();

    [GeneratedRegex(@"^<video\b[^>]*\bsrc=""(https://[^""]+)""[^>]*>(?:\s*</video>)?$", RegexOptions.IgnoreCase)]
    private static partial Regex VideoTag();

    [GeneratedRegex(@"^!\[([^\]]*)\]\((https://[^)\s]+)\)$")]
    private static partial Regex ImageMarkdown();

    [GeneratedRegex(@"^<img\b[^>]*>$", RegexOptions.IgnoreCase)]
    private static partial Regex ImageTag();

    [GeneratedRegex(@"\bsrc=""(https://[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex SrcAttribute();

    [GeneratedRegex(@"\balt=""([^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex AltAttribute();

    /// <summary>The "What's new" section as blocks; empty when the notes have no such section.</summary>
    public static IReadOnlyList<NotesBlock> WhatsNew(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return [];

        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var start = Array.FindIndex(lines, l => WhatsNewHeading().IsMatch(l.Trim()));
        if (start < 0) return [];

        var end = Array.FindIndex(lines, start + 1, l => SectionHeading().IsMatch(l));
        var section = lines[(start + 1)..(end < 0 ? lines.Length : end)];

        return ReadBlocks(section);
    }

    private static List<NotesBlock> ReadBlocks(string[] lines)
    {
        var blocks = new List<NotesBlock>();
        var paragraph = new StringBuilder();
        List<(string Text, List<string> Children)>? list = null;
        var skipping = false;

        void EndParagraph()
        {
            if (paragraph.Length > 0) blocks.Add(new NotesParagraph(ReadInlines(paragraph.ToString())));
            paragraph.Clear();
        }

        void EndList()
        {
            if (list is null) return;
            blocks.Add(new NotesList([.. list.Select(i => new NotesListItem(
                ReadInlines(i.Text),
                i.Children.Count == 0 ? null : new NotesList([.. i.Children.Select(c => new NotesListItem(ReadInlines(c), null))])))]));
            list = null;
        }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var trimmed = line.Trim();

            if (trimmed.Length == 0)
            {
                EndParagraph();
                EndList();
                skipping = false;
                continue;
            }

            // A paragraph for the release page only: left out up to the next blank line.
            if (skipping) continue;
            if (paragraph.Length == 0 && list is null && ReleasePageOnly().IsMatch(trimmed))
            {
                skipping = true;
                continue;
            }

            if (Media(trimmed) is { } media)
            {
                EndParagraph();
                EndList();
                blocks.Add(media);
                continue;
            }

            if (SubHeading().Match(trimmed) is { Success: true } heading)
            {
                EndParagraph();
                EndList();
                blocks.Add(new NotesHeading(ReadInlines(heading.Groups[1].Value)));
                continue;
            }

            if (paragraph.Length == 0 && BoldLine().Match(trimmed) is { Success: true } bold)
            {
                EndList();
                blocks.Add(new NotesHeading(ReadInlines(bold.Groups[1].Value.Trim())));
                continue;
            }

            if (ListItem().Match(line) is { Success: true } item)
            {
                EndParagraph();
                var nested = item.Groups[1].Value.Replace("\t", "    ").Length >= 2;
                if (nested && list is { Count: > 0 })
                    list[^1].Children.Add(item.Groups[2].Value.Trim());
                else
                    (list ??= []).Add((item.Groups[2].Value.Trim(), []));
                continue;
            }

            // A line carrying on the item above it.
            if (list is { Count: > 0 })
            {
                var last = list[^1];
                if (last.Children.Count > 0)
                    last.Children[^1] += " " + trimmed;
                else
                    list[^1] = (last.Text + " " + trimmed, last.Children);
                continue;
            }

            if (paragraph.Length > 0) paragraph.Append(' ');
            paragraph.Append(trimmed);
        }

        EndParagraph();
        EndList();
        return blocks;
    }

    private static NotesBlock? Media(string line)
    {
        // A YouTube link alone on its line, bare or as a Markdown link.
        var address = LinkAlone().Match(line) is { Success: true } alone ? alone.Groups[1].Value : line;
        if (YouTubeId(address) is { } videoId)
            return new NotesYouTube(videoId);

        if (AttachedFile().IsMatch(line) || VideoAddress().IsMatch(line))
            return new NotesVideo(line);

        if (VideoTag().Match(line) is { Success: true } video)
            return new NotesVideo(Decode(video.Groups[1].Value));

        if (ImageMarkdown().Match(line) is { Success: true } image)
            return new NotesImage(image.Groups[2].Value, image.Groups[1].Value);

        if (ImageTag().IsMatch(line) && SrcAttribute().Match(line) is { Success: true } src)
        {
            var alt = AltAttribute().Match(line);
            return new NotesImage(Decode(src.Groups[1].Value), alt.Success ? Decode(alt.Groups[1].Value) : "");
        }

        return null;
    }

    /// <summary>The video id of a YouTube link (watch, youtu.be, embed, shorts or live), or null.</summary>
    internal static string? YouTubeId(string address)
    {
        foreach (var shape in new[] { YouTubeWatch(), YouTubeShort(), YouTubePath() })
        {
            if (shape.Match(address) is { Success: true } match)
                return match.Groups[1].Value;
        }

        return null;
    }

    /// <summary>Whether a value has the shape of a YouTube video id, and so is safe in an address.</summary>
    internal static bool IsYouTubeId(string? value) => value is not null && YouTubeIdShape().IsMatch(value);

    private static string Decode(string attribute) => System.Net.WebUtility.HtmlDecode(attribute);

    /// <summary>Bold, italic, code and links within a line; anything else is text.</summary>
    internal static IReadOnlyList<NotesInline> ReadInlines(string text)
    {
        var runs = new List<NotesInline>();
        Read(text, bold: false, italic: false, runs);
        return Merge(runs);
    }

    private static void Read(string text, bool bold, bool italic, List<NotesInline> runs)
    {
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length > 0) runs.Add(new NotesInline(plain.ToString(), bold, italic));
            plain.Clear();
        }

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];

            if (c == '\\' && i + 1 < text.Length && "\\`*_[]()#+-.!<>".Contains(text[i + 1]))
            {
                plain.Append(text[i + 1]);
                i += 2;
                continue;
            }

            if (c == '`' && text.IndexOf('`', i + 1) is var close and > 0)
            {
                Flush();
                runs.Add(new NotesInline(text[(i + 1)..close], bold, italic, Code: true));
                i = close + 1;
                continue;
            }

            if (c == '*' && i + 1 < text.Length && text[i + 1] == '*'
                && text.IndexOf("**", i + 2, StringComparison.Ordinal) is var boldEnd and > 0)
            {
                Flush();
                Read(text[(i + 2)..boldEnd], true, italic, runs);
                i = boldEnd + 2;
                continue;
            }

            if ((c == '*' || c == '_') && OpensEmphasis(text, i)
                && ClosingEmphasis(text, i) is var italicEnd and > 0)
            {
                Flush();
                Read(text[(i + 1)..italicEnd], bold, true, runs);
                i = italicEnd + 1;
                continue;
            }

            if (c == '[' && Link(text, i) is { } link)
            {
                Flush();
                runs.Add(new NotesInline(link.Text, bold, italic, Url: link.Url));
                i = link.End;
                continue;
            }

            if (c == 'h' && BareAddress(text, i) is { } address)
            {
                Flush();
                runs.Add(new NotesInline(address, bold, italic, Url: address));
                i += address.Length;
                continue;
            }

            plain.Append(c);
            i++;
        }

        Flush();
    }

    // "*word*" and "_word_" open only at a word's start, so "2*3" and snake_case stay text.
    private static bool OpensEmphasis(string text, int i)
        => i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && (i == 0 || !char.IsLetterOrDigit(text[i - 1]));

    private static int ClosingEmphasis(string text, int open)
    {
        var mark = text[open];
        for (var j = open + 2; j < text.Length; j++)
        {
            if (text[j] != mark || char.IsWhiteSpace(text[j - 1])) continue;
            if (j + 1 < text.Length && (char.IsLetterOrDigit(text[j + 1]) || text[j + 1] == mark)) continue;
            return j;
        }
        return -1;
    }

    private sealed record LinkMatch(string Text, string? Url, int End);

    private static LinkMatch? Link(string text, int open)
    {
        var closeText = text.IndexOf("](", open + 1, StringComparison.Ordinal);
        if (closeText < 0) return null;
        var closeUrl = text.IndexOf(')', closeText + 2);
        if (closeUrl < 0) return null;

        var label = text[(open + 1)..closeText];
        var url = text[(closeText + 2)..closeUrl].Trim();
        if (label.Contains('[') || url.Contains(' ')) return null;

        // Only web addresses are links; anything else (javascript:, file:) keeps its words, unlinked.
        return new LinkMatch(label, IsWebAddress(url) ? url : null, closeUrl + 1);
    }

    private static string? BareAddress(string text, int i)
    {
        if (i > 0 && !char.IsWhiteSpace(text[i - 1]) && text[i - 1] != '(') return null;
        if (!text.AsSpan(i).StartsWith("https://") && !text.AsSpan(i).StartsWith("http://")) return null;

        var end = i;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        // A sentence's full stop or a closing bracket isn't part of the address.
        while (end > i && ".,;:!?)'\"".Contains(text[end - 1])) end--;

        var address = text[i..end];
        return IsWebAddress(address) ? address : null;
    }

    internal static bool IsWebAddress(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    // Neighbouring runs in the same style read as one: fewer elements, same words.
    private static List<NotesInline> Merge(List<NotesInline> runs)
    {
        var merged = new List<NotesInline>();
        foreach (var run in runs)
        {
            if (merged.Count > 0 && merged[^1] is var last
                && last.Url is null && run.Url is null && !last.Code && !run.Code
                && last.Bold == run.Bold && last.Italic == run.Italic)
                merged[^1] = last with { Text = last.Text + run.Text };
            else
                merged.Add(run);
        }
        return merged;
    }
}
