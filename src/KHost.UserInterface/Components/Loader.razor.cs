using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

public partial class Loader
{
    public enum LoaderType
    {
        Spinner,
        Vinyl,
    }

    [Parameter] public LoaderType Type { get; set; } = LoaderType.Spinner;
}
