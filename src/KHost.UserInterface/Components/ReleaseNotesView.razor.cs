using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

/// <summary>One release's "What's new": headings, paragraphs, lists, pictures and videos.</summary>
public partial class ReleaseNotesView
{
    [Parameter, EditorRequired] public IReadOnlyList<NotesBlock> Blocks { get; set; } = [];

    /// <summary>The release's page, offered under each video for when the console can't play it.</summary>
    [Parameter] public string? PageUrl { get; set; }

    [Inject] private IExternalLinkService ExternalLinks { get; set; } = default!;
    [Inject] private IServiceProvider Services { get; set; } = default!;

    private string YouTubeSource(string videoId) => WhatsNewEndpoints.YouTubeSourceFor(Services, videoId);

    private void Open(string url)
    {
        if (ReleaseNotesReader.IsWebAddress(url)) ExternalLinks.Open(url);
    }
}
