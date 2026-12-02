using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Setup;

public partial class WizardStep3MediaImport
{
    [Parameter]
    public EventCallback OnComplete { get; set; }

    private bool _isLoading = false;

    private async Task OnCompleteAsync()
    {
        _isLoading = true;
        try
        {
            await OnComplete.InvokeAsync();
        }
        finally
        {
            _isLoading = false;
        }
    }
}
