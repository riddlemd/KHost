using KHost.LocalScreen;

namespace KHost.UserInterface.Endpoints;

/// <summary>Serves the screen's own page in preview mode, for the venue dialog's Screen layout
/// preview: the same page the screen draws, so the preview can never drift from it.</summary>
public static class ScreenPreviewEndpoints
{
    /// <summary>Where the preview page is served.</summary>
    public const string Path = "/screen-preview";

    // Built once per run: the page is the screen app's embedded files, which never change while it runs.
    private static readonly Lazy<string> Page = new(() => ScreenPage.Build(ScreenPageOptions.Preview));

    public static IEndpointConventionBuilder MapScreenPreview(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet(Path, () => Results.Content(Page.Value, "text/html; charset=utf-8"));
}
