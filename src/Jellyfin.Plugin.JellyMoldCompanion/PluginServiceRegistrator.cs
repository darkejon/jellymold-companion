using Jellyfin.Data.Events.Users;
using Jellyfin.Plugin.JellyMoldCompanion.Jellyfin;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Events.Session;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.JellyMoldCompanion;

/// <summary>Tells Jellyfin's container about the plugin's parts. Found by Jellyfin, created with no arguments.</summary>
public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<JellyfinHost>();
        serviceCollection.AddSingleton<CompanionService>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<CompanionService>());
        serviceCollection.AddSingleton<IdleGuessCorrector>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<IdleGuessCorrector>());
        serviceCollection.AddHostedService<LibraryListener>();
        serviceCollection.AddSingleton<Segments.SegmentRefresher>();
        serviceCollection.AddSingleton<ChapterLookup>();
        // Once, on upgrading to 0.13.0: the learned intros and credits that cannot be right.
        serviceCollection.AddHostedService<Segments.BadSegmentCleanupService>();
#if JELLYFIN_12
        serviceCollection.AddSingleton<MediaBrowser.Controller.MediaSegments.IMediaSegmentProvider, Segments.LearnedSegmentProvider>();
#else
        serviceCollection.AddSingleton<MediaBrowser.Controller.IMediaSegmentProvider, Segments.LearnedSegmentProvider>();
#endif
        serviceCollection.AddSingleton<PictureCropMeasurer>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<PictureCropMeasurer>());
        serviceCollection.AddSingleton<RatingsFetcher>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<RatingsFetcher>());
        // The admin's Plex sign-in, held in memory, for bringing a household's history over from Plex (§8.7).
        serviceCollection.AddSingleton<PlexSignIn>();
        serviceCollection.AddSingleton<Imports.ImportService>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<Imports.ImportService>());

        // Telling JellyMold apps about new episodes of the shows somebody asked to hear about.
        serviceCollection.AddSingleton<EpisodeNotifier>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<EpisodeNotifier>());

        // Whether Jellyfin's Trakt plugin is here, and who is linked to it, for /Info (reviews sent on to Trakt).
        serviceCollection.AddSingleton<TraktLink>();

        // Films and shows outside the library, through the server's own TMDb provider, for rating them (/Titles).
        serviceCollection.AddSingleton<TitleLookup>();

        // How this server is reached from outside, for JellyMold's Remote access page (/RemoteAccess).
        serviceCollection.AddSingleton<RemoteAccessReader>();

        // Restarting Jellyfin, in quiet hours, to finish the plugin's own update.
        serviceCollection.AddSingleton<UpdateRestarter>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<UpdateRestarter>());

        // JellyMold Stats in everyone's Jellyfin menu, while the setting is on: in front of Jellyfin's own request handling.
        serviceCollection.AddTransient<Microsoft.AspNetCore.Hosting.IStartupFilter, Web.StatsMenuLink>();

        // The HLS master with subtitles that keep time (§16 idea 14): Jellyfin's own master, asked for at the plugin's
        // address, handed to Jellyfin inside the same request and given back with the subtitle playlists swapped.
        serviceCollection.AddTransient<Microsoft.AspNetCore.Hosting.IStartupFilter, Api.HlsMasterPlaylist>();
        serviceCollection.AddSingleton<VideoJobClock>();

        // One registration per event type: Jellyfin's container does not match a consumer of a base type to its
        // derived events, so a start is not a progress as far as it is concerned.
        serviceCollection.AddScoped<IEventConsumer<PlaybackStartEventArgs>, PlaybackListener>();
        serviceCollection.AddScoped<IEventConsumer<PlaybackProgressEventArgs>, PlaybackListener>();
        serviceCollection.AddScoped<IEventConsumer<PlaybackStopEventArgs>, PlaybackListener>();
        serviceCollection.AddScoped<IEventConsumer<SessionEndedEventArgs>, PlaybackListener>();
        serviceCollection.AddScoped<IEventConsumer<UserDeletedEventArgs>, PlaybackListener>();
    }
}
