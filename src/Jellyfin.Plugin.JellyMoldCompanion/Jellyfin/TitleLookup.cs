using JellyMoldCompanion.Lookup;
using JellyMoldCompanion.Notifications;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyMoldCompanion.Jellyfin;

/// <summary>
/// Titles outside the library, from the server's own TMDb metadata provider — the one Jellyfin's "Identify" searches
/// with — for <c>/Titles/Search</c> and <c>/Titles/Series/{tmdbId}/Seasons</c> (decided 2026-12-08, design §19). So an
/// app finds a film or show it watched elsewhere with no Seerr and no TMDB key of its own: the server's key is used
/// (Jellyfin's, or the admin's in the TMDb plugin's settings), and Jellyfin's hour-long cache answers a repeat.
///
/// <b>Search</b> asks Jellyfin's own TMDb search providers for films and shows directly, rather than through
/// <see cref="IProviderManager.GetRemoteSearchResults{TItemType,TLookupType}"/>: that call logs a provider's failure and
/// answers an empty list, so "TMDB could not be reached" would read as "nothing found". The providers are Jellyfin's
/// own instances, found as Jellyfin finds them for a film or show not in any library, disabled ones included on
/// Jellyfin 12 (a library may have TMDb turned off). On 10.10, which cannot be asked for disabled providers, TMDb is
/// found unless it is turned off server-wide (Dashboard › Metadata), which Jellyfin 10.10 rarely offers.
///
/// <b>Seasons</b> ask Jellyfin's TMDb client for the show (<see cref="TmdbSeries"/>, as the new-episodes notice does):
/// one request gives every season's number, name, first air date and episode count.
/// </summary>
public sealed class TitleLookup : ITitleSource
{
    /// <summary>The name Jellyfin's bundled TMDb providers go by (<c>TmdbUtils.ProviderName</c>), 10.10.7 to 12.1.</summary>
    public const string ProviderName = "TheMovieDb";

    /// <summary>TMDB is given this long for each search or show.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(15);

    private readonly IProviderManager _providers;
    private readonly IServerConfigurationManager _configuration;
    private readonly IServerApplicationPaths _paths;
    private readonly IServiceProvider _services;
    private readonly ILogger<TitleLookup> _logger;

    private IRemoteSearchProvider<MovieInfo>? _films;
    private IRemoteSearchProvider<SeriesInfo>? _shows;
    private object? _client;
    private bool _warned;

    public TitleLookup(IProviderManager providers, IServerConfigurationManager configuration, IServerApplicationPaths paths,
        IServiceProvider services, ILogger<TitleLookup> logger)
    {
        _providers = providers;
        _configuration = configuration;
        _paths = paths;
        _services = services;
        _logger = logger;
    }

    /// <summary>Whether both endpoints can be answered here: TMDb's film and show providers and its client were found.</summary>
    public bool Offering => Films() is not null && Shows() is not null && Client() is not null;

    public async Task<IReadOnlyList<TitleCandidate>> SearchAsync(TitleKind kind, string term, CancellationToken token)
    {
        var language = _configuration.Configuration.PreferredMetadataLanguage;
        var country = _configuration.Configuration.MetadataCountryCode;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(Longest);
        try
        {
            IEnumerable<RemoteSearchResult> results = kind switch
            {
                TitleKind.Movie => await (Films() ?? throw Missing("films")).GetSearchResults(
                    new MovieInfo { Name = term, MetadataLanguage = language, MetadataCountryCode = country }, limit.Token).ConfigureAwait(false),
                _ => await (Shows() ?? throw Missing("shows")).GetSearchResults(
                    new SeriesInfo { Name = term, MetadataLanguage = language, MetadataCountryCode = country }, limit.Token).ConfigureAwait(false),
            };
            return (results ?? []).Where(r => r is not null).Select(r => new TitleCandidate(kind, r.Name, r.ProductionYear, r.PremiereDate,
                r.ProviderIds?.ToDictionary(p => p.Key, p => (string?)p.Value), r.ImageUrl, r.Overview)).ToList();
        }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            throw Failed(e, kind == TitleKind.Movie ? "search for movies" : "search for shows");
        }
    }

    public async Task<IReadOnlyList<TitleSeason>?> SeasonsAsync(int tmdbId, CancellationToken token)
    {
        var client = Client() ?? throw Missing("seasons");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(Longest);
        try
        {
            var config = _configuration.Configuration;
            var (show, unknown) = await TmdbSeries
                .ShowAsync(client, tmdbId, config.PreferredMetadataLanguage, config.MetadataCountryCode, limit.Token)
                .WaitAsync(Longest, token)
                .ConfigureAwait(false);
            if (unknown is not null)
            {
                Warn(unknown);
                throw new TitleSourceUnavailableException($"Jellyfin's TMDb client: {unknown}");
            }

            if (show is null)
            {
                return null;
            }

            var (seasons, shape) = TmdbSeries.Seasons(show);
            if (shape is not null)
            {
                Warn(shape);
                throw new TitleSourceUnavailableException($"Jellyfin's TMDb client: {shape}");
            }

            return seasons;
        }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            throw Failed(e, "look up a show's seasons");
        }
    }

    private IRemoteSearchProvider<MovieInfo>? Films() => _films ??= Find<Movie, MovieInfo>();

    private IRemoteSearchProvider<SeriesInfo>? Shows() => _shows ??= Find<Series, SeriesInfo>();

    /// <summary>
    /// Jellyfin's own TMDb search provider for one kind of title, found as Jellyfin's own remote search finds it for a
    /// title not in any library: against a stand-in item with a path and a parent and default library options.
    /// </summary>
    private IRemoteSearchProvider<TLookup>? Find<TItem, TLookup>()
        where TItem : BaseItem, new()
        where TLookup : ItemLookupInfo
    {
        try
        {
            var standIn = new TItem { Path = Path.Combine(_paths.InternalMetadataPath, "dummy"), ParentId = Guid.NewGuid() };
            standIn.SetParent(new Folder());
#if JELLYFIN_12
            var providers = _providers.GetMetadataProviders<TItem>(standIn, new LibraryOptions(), includeDisabled: true);
#else
            var providers = _providers.GetMetadataProviders<TItem>(standIn, new LibraryOptions());
#endif
            var found = providers.OfType<IRemoteSearchProvider<TLookup>>()
                .FirstOrDefault(p => string.Equals(p.Name, ProviderName, StringComparison.OrdinalIgnoreCase));
            if (found is null)
            {
                Warn($"no {ProviderName} search provider for {typeof(TItem).Name}");
            }

            return found;
        }
        catch (Exception e)
        {
            Warn(e.GetType().Name);
            return null;
        }
    }

    /// <summary>Jellyfin's TMDb client, as Jellyfin registered it (as <see cref="SeasonLengthLookup"/> finds it).</summary>
    private object? Client()
    {
        if (_client is not null)
        {
            return _client;
        }

        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType(TmdbSeries.ClientType, throwOnError: false))
                .FirstOrDefault(t => t is not null);
            _client = type is null ? null : _services.GetService(type);
            if (_client is null)
            {
                Warn(type is null ? "its client is not loaded" : "its client is not registered");
            }
        }
        catch (Exception e)
        {
            Warn(e.GetType().Name);
        }

        return _client;
    }

    private static TitleSourceUnavailableException Missing(string what) =>
        new($"This server's TMDb provider for {what} could not be found.");

    private TitleSourceUnavailableException Failed(Exception e, string what)
    {
        if (e is TitleSourceUnavailableException known)
        {
            return known;
        }

        // The kind of failure only: TMDB unreachable, too slow, its key refused, or the provider changed.
        var reason = e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e;
        var said = reason is OperationCanceledException or TimeoutException ? "TMDB took too long" : reason.GetType().Name;
        _logger.LogInformation("JellyMold Companion could not {What} through this server's TMDb provider ({Reason})", what, said);
        return new TitleSourceUnavailableException(said, reason);
    }

    private void Warn(string reason)
    {
        if (!_warned)
        {
            _warned = true;
            _logger.LogWarning("JellyMold Companion cannot search titles through this server's TMDb provider ({Reason}); apps are not offered it", reason);
        }
    }
}
