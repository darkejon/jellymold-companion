using System.Text.Json.Nodes;
using JellyMoldCompanion.Notifications;

namespace JellyMoldCompanion.Tests;

/// <summary>
/// Design §16 idea 16, decided 2026-12-01: each season's full length in the new-episodes notice, so the relay can say
/// "Season 1 is ready to watch, all 10 episodes" rather than "Episodes 1 to 10 of season 1", which read as though the
/// season might go on. The relay counts a season whole when the batch holds every number from 1 to its length.
/// </summary>
public class SeasonLengthTests
{
    private static readonly SeriesFacts Yellowjackets = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Yellowjackets", "117488", "399731");

    private static EpisodeFacts Episode(int? season, int? number, int? end = null) =>
        new(Guid.NewGuid(), season, number, $"Episode {number}", end);

    private static List<EpisodeFacts> Run(int season, int from, int to) =>
        Enumerable.Range(from, to - from + 1).Select(n => Episode(season, n)).ToList();

    /// <summary>What TMDB says, season by season.</summary>
    private static Dictionary<int, int> Tmdb(params (int Season, int Episodes)[] seasons) =>
        seasons.ToDictionary(s => s.Season, s => s.Episodes);

    /// <summary>The body as the relay reads it: the seasons, or null when there is no <c>seasons</c> at all.</summary>
    private static (List<(int Season, int Episodes)>? Seasons, JsonArray Episodes) Sent(IReadOnlyList<EpisodeFacts> batch,
        IReadOnlyDictionary<int, int>? tmdb, IEnumerable<LibraryEpisode>? library = null)
    {
        var body = JsonNode.Parse(EpisodeNotice.Body(Yellowjackets, batch, SeasonLengths.Choose(batch, tmdb, library)))!.AsObject();
        var seasons = body.ContainsKey("seasons")
            ? body["seasons"]!.AsArray().Select(s => ((int)s!["season"]!, (int)s["episodes"]!)).ToList()
            : null;
        return (seasons, body["episodes"]!.AsArray());
    }

    // — The six the relay was written for —

    [Fact]
    public void AWholeSeasonSaysHowLongTheSeasonIs()
    {
        // The batch that started this: all of season 1, which TMDB says is ten episodes.
        var (seasons, episodes) = Sent(Run(1, 1, 10), Tmdb((1, 10), (2, 9), (3, 10)));

        Assert.Equal([(1, 10)], seasons);
        Assert.Equal(Enumerable.Range(1, 10), episodes.Select(e => (int)e!["episode"]!));
    }

    [Fact]
    public void APartSeasonSaysTheSeasonsLengthNotTheBatchs()
    {
        // Episodes 1 to 5 of season 2 arrive: the length is the season's, so the relay can say "of 9".
        var (seasons, _) = Sent(Run(2, 1, 5), Tmdb((1, 10), (2, 9)));
        Assert.Equal([(2, 9)], seasons);
    }

    [Fact]
    public void SpecialsHaveNoLength()
    {
        // A special beside a season: only the season has a length.
        var (seasons, episodes) = Sent([Episode(0, 1), .. Run(1, 1, 10)], Tmdb((0, 4), (1, 10)));
        Assert.Equal([(1, 10)], seasons);
        Assert.Equal(11, episodes.Count);

        // Specials alone send no seasons at all, not an empty list.
        Assert.Null(Sent([Episode(0, 1), Episode(0, 2)], Tmdb((0, 4), (1, 10))).Seasons);
    }

    [Fact]
    public void ADoubleEpisodeIsSentAsBothItsNumbers()
    {
        // Nine files, ten episodes: the pilot is one file holding episodes 1 and 2.
        var pilot = Episode(1, 1, end: 2);
        var (seasons, episodes) = Sent([pilot, .. Run(1, 3, 10)], Tmdb((1, 10)));

        Assert.Equal([(1, 10)], seasons);
        Assert.Equal(Enumerable.Range(1, 10), episodes.Select(e => (int)e!["episode"]!));

        // Both entries are the one file: the same title and id.
        var hex = pilot.JellyfinId.ToString("N");
        Assert.Equal([hex, hex], episodes.Take(2).Select(e => (string?)e!["jellyfinId"]));
        Assert.Equal(["Episode 1", "Episode 1"], episodes.Take(2).Select(e => (string?)e!["name"]));
    }

    [Fact]
    public void AnUnknownLengthIsLeftOut()
    {
        // TMDB could not be asked, and there are no placeholders: no seasons at all, so the relay words it as before.
        Assert.Null(Sent(Run(1, 1, 10), tmdb: null).Seasons);
        Assert.Null(Sent(Run(1, 1, 10), Tmdb()).Seasons);

        // TMDB knows season 1 and not season 2: season 2 is left out, season 1 still goes.
        var (seasons, _) = Sent([.. Run(1, 9, 10), .. Run(2, 1, 3)], Tmdb((1, 10)));
        Assert.Equal([(1, 10)], seasons);
    }

    [Fact]
    public void TwoSeasonsInOneBatchEachHaveTheirOwnLength()
    {
        // A first scan of the show: both seasons at once.
        var (seasons, episodes) = Sent([.. Run(2, 1, 9), .. Run(1, 1, 10)], Tmdb((1, 10), (2, 9), (3, 10)));

        Assert.Equal([(1, 10), (2, 9)], seasons);
        Assert.Equal(19, episodes.Count);
        Assert.Equal(1, (int)episodes[0]!["season"]!);
    }

    // — Doubtful lengths, and where else a length comes from —

    [Fact]
    public void ALengthShorterThanAnEpisodeAlreadyHereIsLeftOut()
    {
        // TMDB numbers the season differently from the files (a split season, say): the library already holds episode
        // 12, so "all 10 episodes" would be wrong.
        LibraryEpisode[] library = [.. Enumerable.Range(1, 12).Select(n => new LibraryEpisode(1, n, null, Placeholder: false))];
        Assert.Null(Sent(Run(1, 1, 10), Tmdb((1, 10)), library).Seasons);

        // The same when the batch itself holds the higher number.
        Assert.Null(Sent(Run(1, 1, 11), Tmdb((1, 10))).Seasons);
    }

    [Fact]
    public void PlaceholdersGiveTheLengthWhenTmdbCannot()
    {
        // The TVDb plugin lists the whole of season 2 as missing episodes; three files of it arrive.
        LibraryEpisode[] library =
        [
            .. Enumerable.Range(1, 3).Select(n => new LibraryEpisode(2, n, null, Placeholder: false)),
            .. Enumerable.Range(4, 7).Select(n => new LibraryEpisode(2, n, null, Placeholder: true)),
        ];
        Assert.Equal([(2, 10)], Sent(Run(2, 1, 3), tmdb: null, library).Seasons);

        // TMDB, where it answers, is taken first.
        Assert.Equal([(2, 8)], Sent(Run(2, 1, 3), Tmdb((2, 8)), library).Seasons);

        // A season with no placeholders says nothing: it may be complete, or nothing listed it.
        LibraryEpisode[] files = [.. Enumerable.Range(1, 3).Select(n => new LibraryEpisode(2, n, null, Placeholder: false))];
        Assert.Null(Sent(Run(2, 1, 3), tmdb: null, files).Seasons);
    }

    [Fact]
    public void AFileSaidToHoldDozensOfEpisodesIsTakenAsItsFirst()
    {
        Assert.Equal([1, 2, 3], SeasonLengths.Numbers(1, 3));
        Assert.Equal([5], SeasonLengths.Numbers(5, 5));
        Assert.Equal([5], SeasonLengths.Numbers(5, 2));
        Assert.Equal([1], SeasonLengths.Numbers(1, 40));
        Assert.Equal([null], SeasonLengths.Numbers(null, 3));
    }

    [Fact]
    public void LengthsTheRelayWouldNotReadAreNeverSent()
    {
        var batch = Run(1, 1, 2);
        var body = JsonNode.Parse(EpisodeNotice.Body(Yellowjackets, batch,
            [new SeasonLength(1, 0), new SeasonLength(0, 5), new SeasonLength(2, 1001), new SeasonLength(-1, 3)]))!.AsObject();
        Assert.False(body.ContainsKey("seasons"));
    }

    // — Jellyfin's TMDb client, as each version has it —

    /// <summary>TMDbLib's <c>SearchTvSeason</c>, the same names in 2.2.0 (Jellyfin 10.10) and 3.0.0 (12.1).</summary>
    private sealed class SearchTvSeason
    {
        public int SeasonNumber { get; set; }
        public int EpisodeCount { get; set; }
        public string? Name { get; set; }
    }

    private sealed class TvShow
    {
        public List<SearchTvSeason>? Seasons { get; set; }
        public int NumberOfEpisodes { get; set; }
    }

    private static TvShow Show(params (int Season, int Episodes)[] seasons) => new()
    {
        Seasons = seasons.Select(s => new SearchTvSeason { SeasonNumber = s.Season, EpisodeCount = s.Episodes }).ToList(),
    };

    /// <summary><c>TmdbClientManager</c> on Jellyfin 10.10.7.</summary>
    private sealed class ClientTen(TvShow? show)
    {
        public List<(int Id, string? Language, string? Images)> Asked { get; } = [];

        public Task<object?> GetMovieAsync(int tmdbId, string? language, string? imageLanguages, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not this one");

        public Task<TvShow?> GetSeriesAsync(int tmdbId, string? language, string? imageLanguages, CancellationToken cancellationToken)
        {
            Asked.Add((tmdbId, language, imageLanguages));
            return Task.FromResult(show);
        }
    }

    /// <summary><c>TmdbClientManager</c> on Jellyfin 12.1, which added the country.</summary>
    private sealed class ClientTwelve(TvShow? show)
    {
        public List<(int Id, string? Language, string? Images, string? Country)> Asked { get; } = [];

        public async Task<TvShow?> GetSeriesAsync(int tmdbId, string? language, string? imageLanguages, string? countryCode, CancellationToken cancellationToken)
        {
            await Task.Yield();
            Asked.Add((tmdbId, language, imageLanguages, countryCode));
            return show;
        }
    }

    private sealed class ClientOfAnotherDay
    {
        public Task<TvShow?> GetSeriesAsync(string imdbId, CancellationToken cancellationToken) => Task.FromResult<TvShow?>(null);
    }

    private sealed class ClientWithANewArgument
    {
        public Task<TvShow?> GetSeriesAsync(int tmdbId, string? language, string? episodeOrder, CancellationToken cancellationToken) =>
            Task.FromResult<TvShow?>(null);
    }

    [Fact]
    public async Task TheClientOnJellyfin1010IsAskedForTheSeries()
    {
        var client = new ClientTen(Show((0, 4), (1, 10), (2, 9)));
        var (lengths, unknown) = await TmdbSeries.LengthsAsync(client, 117488, "en", "GB", CancellationToken.None);

        Assert.Null(unknown);
        Assert.Equal(Tmdb((1, 10), (2, 9)), lengths);

        // Asked as Jellyfin's own series provider asks, image languages and all, so its hour-long cache holds the same.
        Assert.Equal([(117488, "en", "en,null")], client.Asked);
    }

    [Fact]
    public async Task TheClientOnJellyfin12IsAskedWithTheCountryToo()
    {
        var client = new ClientTwelve(Show((1, 10), (2, 9), (3, 10)));
        var (lengths, unknown) = await TmdbSeries.LengthsAsync(client, 117488, "en", "GB", CancellationToken.None);

        Assert.Null(unknown);
        Assert.Equal(Tmdb((1, 10), (2, 9), (3, 10)), lengths);
        Assert.Equal([(117488, "en", "en,null", "GB")], client.Asked);
    }

    [Fact]
    public async Task ASeriesTmdbDoesNotKnowHasNoLengths()
    {
        // Jellyfin's client answers null for a series TMDB does not have, and a show may list no seasons.
        foreach (var show in new[] { null, new TvShow() })
        {
            var (lengths, unknown) = await TmdbSeries.LengthsAsync(new ClientTwelve(show), 1, "en", null, CancellationToken.None);
            Assert.Empty(lengths);
            Assert.Null(unknown);
        }
    }

    [Fact]
    public async Task AClientOfAnotherShapeGivesNoLengthsAndSaysWhy()
    {
        var (lengths, unknown) = await TmdbSeries.LengthsAsync(new ClientOfAnotherDay(), 1, "en", null, CancellationToken.None);
        Assert.Empty(lengths);
        Assert.NotNull(unknown);

        (lengths, unknown) = await TmdbSeries.LengthsAsync(new ClientWithANewArgument(), 1, "en", null, CancellationToken.None);
        Assert.Empty(lengths);
        Assert.NotNull(unknown);

        (lengths, unknown) = TmdbSeries.Read(new { Seasons = new[] { new { SeasonNumber = 1, Episodes = 10 } } });
        Assert.Empty(lengths);
        Assert.NotNull(unknown);

        (lengths, unknown) = TmdbSeries.Read(new { Name = "Yellowjackets" });
        Assert.Empty(lengths);
        Assert.NotNull(unknown);
    }

    [Fact]
    public async Task AFailedLookupIsTheCallersToCatch()
    {
        // TMDB unreachable: the client throws, and the notifier sends the batch without lengths.
        var client = new ThrowingClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => TmdbSeries.LengthsAsync(client, 1, "en", null, CancellationToken.None));
    }

    private sealed class ThrowingClient
    {
        public async Task<TvShow?> GetSeriesAsync(int tmdbId, string? language, string? imageLanguages, string? countryCode, CancellationToken cancellationToken)
        {
            await Task.Yield();
            throw new HttpRequestException("TMDB could not be reached");
        }
    }
}

/// <summary>
/// Beside the stand-in clients, as <c>TmdbUtils</c> is beside <c>TmdbClientManager</c> in Jellyfin: its 10.10 shape
/// (the language alone) and its 12.1 shape (and the country) both answer as Jellyfin's do for English.
/// </summary>
internal static class TmdbUtils
{
    public static string GetImageLanguagesParam(string preferredLanguage, string? countryCode = null) =>
        preferredLanguage == "en" ? "en,null" : $"{preferredLanguage},null,en";
}
