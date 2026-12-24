using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using KHost.DataAccess.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess
{
    public static class ProjectExtensions
    {
        public static IServiceCollection AddDataAccess(this IServiceCollection serviceCollection)
        {
            serviceCollection.AddDbContextFactory<DefaultContext>((services, options) =>
                RefusedSaveLogging.Configure(
                    options.UseSqlite($"Data Source={DatabaseLocation.FilePath}")
                           .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking),
                    services.GetRequiredService<ILoggerFactory>()));

            serviceCollection.AddSingleton<IMediaRepository, MediaRepository>();
            serviceCollection.AddSingleton<IMediaPoolRepository, MediaPoolRepository>();
            serviceCollection.AddSingleton<IVisualisationPlaylistRepository, VisualisationPlaylistRepository>();
            serviceCollection.AddSingleton<IUsersRepository, UsersRepository>();
            serviceCollection.AddSingleton<IUserGroupsRepository, UserGroupsRepository>();
            serviceCollection.AddSingleton<IVenuesRepository, VenuesRepository>();
            serviceCollection.AddSingleton<IPerformancesRepository, PerformancesRepository>();
            serviceCollection.AddSingleton<ITipsRepository, TipsRepository>();
            serviceCollection.AddSingleton<IHostSettingsRepository, HostSettingsRepository>();
            serviceCollection.AddSingleton<IMediaSongVolumeRepository, MediaSongVolumeRepository>();
            serviceCollection.AddSingleton<INightEventsRepository, NightEventsRepository>();
            serviceCollection.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
            serviceCollection.AddSingleton<IRetiredVenueSettingsReader, RetiredVenueSettingsReader>();

            return serviceCollection;
        }
    }
}
