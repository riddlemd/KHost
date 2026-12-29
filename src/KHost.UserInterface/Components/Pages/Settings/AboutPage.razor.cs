using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Pages.Settings;

public partial class AboutPage
{
    [Inject] private IAppInfoService AppInfo { get; set; } = default!;
    [Inject] private IAppSettingsService Settings { get; set; } = default!;
    [Inject] private IExternalLinkService ExternalLinks { get; set; } = default!;
    [Inject] private ILiveLogService LiveLog { get; set; } = default!;
    [Inject] private IWhatsNew WhatsNew { get; set; } = default!;
    [Inject] private IDialogService Dialogs { get; set; } = default!;

    private bool _licenseExpanded;
    private bool _noticesExpanded;

    /// <summary>What an update left waiting, else this version's notes.</summary>
    private Task ShowWhatsNewAsync() => WhatsNewDialogs.ShowAsync(Dialogs, WhatsNew, WhatsNew.ForThisVersion());

    private void OpenLink(string url)
    {
        if (string.IsNullOrEmpty(url)) return;

        ExternalLinks.Open(url);
    }
}
