using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

namespace KHost.UserInterface.Components.Pages.Settings;

/// <summary>The save a manager page's edit dialog ends in, the same on every page.</summary>
public static class ManagerSaves
{
    /// <summary>Creates <paramref name="entity"/> when the store has no row with its id, and
    /// updates it otherwise; null (a cancelled dialog) saves nothing.</summary>
    /// <remarks>A refusal (a name already in use) is let through on purpose: the edit dialog
    /// catches it, says why and stays open on what was typed. Caught here, the dialog would close
    /// as if the save had worked and every other edit in it would be lost.</remarks>
    public static async Task CreateOrUpdateAsync<T>(this IRepositoryService<T> service, T? entity)
        where T : RepositoryModel
    {
        if (entity is null) return;

        if (await service.ReadAsync(entity.Id) is null)
            await service.CreateAsync(entity);
        else
            await service.UpdateAsync(entity);
    }
}
