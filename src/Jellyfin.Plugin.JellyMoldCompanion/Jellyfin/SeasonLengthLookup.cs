using JellyMoldCompanion.Notifications;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyMoldCompanion.Jellyfin;

/// <summary>
/// Each season's full length for a batch of new episodes (design §16 idea 16, decided 2026-12-01): TMDB's, asked of
/// Jellyfin's own TMDb client (<see cref="TmdbSeries"/>), and the library's missing-episode placeholders where it has any
/// (<see cref="SeasonLengths"/>). Asked only for a show somebody wants to hear about, once a batch is about to go.
///
/// Best-effort and bounded: a lookup that fails, or takes longer than <see cref="Longest"/>, leaves the lengths out,
/// and the batch goes without them.
/// </summary>
public sealed class SeasonLengthLookup(IServiceProvider services, ILogger logger)
{
    /// <summary>TMDB is given this long. Usually it is not asked at all: Jellyfin keeps a series it fetched for an hour.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(10);

    private object? _client;
    private bool _warned;

    public async Task<IReadOnlyList<SeasonLength>> LookUpAsync(
        Series series, SeriesFacts facts, IReadOnlyList<Episode> items, IReadOnlyList<EpisodeFacts> episodes, CancellationToken stopping)
    {
        var seasons = SeasonLengths.Seasons(episodes);
        if (seasons.Count == 0)
        {
            return [];
        }

        var library = Library(items, seasons);
        var tmdb = await TmdbAsync(series, facts, stopping).ConfigureAwait(false);
        return SeasonLengths.Choose(episodes, tmdb, library);
    }

    /// <summary>Every episode the library holds in the batch's seasons, missing-episode placeholders too.</summary>
    private List<LibraryEpisode> Library(IReadOnlyList<Episode> items, IReadOnlyList<int> seasons)
    {
        var held = new List<LibraryEpisode>();
        foreach (var number in seasons)
        {
            try
            {
                var season = items.Where(e => e.ParentIndexNumber == number).Select(e => e.Season).FirstOrDefault(s => s is not null);
                if (season is null)
                {
                    continue;
                }

                held.AddRange(season.GetEpisodes().OfType<Episode>().Select(e => new LibraryEpisode(
                    e.ParentIndexNumber ?? number, e.IndexNumber, e.IndexNumberEnd, e.IsVirtualItem || e.IsMissingEpisode)));
            }
            catch (Exception e)
            {
                logger.LogDebug("JellyMold Companion could not read season {Season} from the library ({Reason})", number, e.GetType().Name);
            }
        }

        return held;
    }

    /// <summary>TMDB's season lengths, or null when it was not asked or did not answer.</summary>
    private async Task<IReadOnlyDictionary<int, int>?> TmdbAsync(Series series, SeriesFacts facts, CancellationToken stopping)
    {
        // TMDB's seasons are its aired order. A series shown in another order (DVD, absolute, a TMDB episode group)
        // numbers its seasons differently, so TMDB's lengths would not be its seasons'.
        if (EpisodeNotice.Id(facts.Tmdb) is not { } text || !int.TryParse(text, out var tmdbId)
            || series.DisplayOrder is { Length: > 0 } order && !order.Equals("aired", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var client = Client();
        if (client is null)
        {
            return null;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(Longest);
        try
        {
            var (lengths, unknown) = await TmdbSeries
                .LengthsAsync(client, tmdbId, series.GetPreferredMetadataLanguage(), series.GetPreferredMetadataCountryCode(), limit.Token)
                .WaitAsync(Longest, stopping)
                .ConfigureAwait(false);
            if (unknown is not null)
            {
                Warn(unknown);
                return null;
            }

            return lengths;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            // The kind of failure only: TMDB unreachable, too slow, or the client changed.
            var reason = e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e;
            logger.LogInformation("JellyMold Companion could not look up the season lengths of {Series} ({Reason}); its notice goes without them",
                facts.Name, reason is OperationCanceledException or TimeoutException ? "TMDB took too long" : reason.GetType().Name);
            return null;
        }
    }

    /// <summary>Jellyfin's TMDb client, as Jellyfin registered it.</summary>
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
            _client = type is null ? null : services.GetService(type);
            if (_client is null)
            {
                Warn(type is null ? "it is not loaded" : "it is not registered");
            }
        }
        catch (Exception e)
        {
            Warn(e.GetType().Name);
        }

        return _client;
    }

    private void Warn(string reason)
    {
        if (!_warned)
        {
            _warned = true;
            logger.LogWarning("JellyMold Companion cannot ask Jellyfin's TMDb client how long seasons are ({Reason}); new-episode notices go without season lengths",
                reason);
        }
    }
}
