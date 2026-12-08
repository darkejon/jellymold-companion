using System.Text.Json;
using JellyMoldCompanion.Lookup;
using JellyMoldCompanion.Notifications;

namespace JellyMoldCompanion.Tests;

/// <summary>
/// Titles outside the library, through the server's own TMDb provider (decided 2026-12-08, design §19): what a search
/// may ask, and how what TMDB answers is checked and put in order before an app sees it.
/// </summary>
public class TitleSearchTests
{
    private static TitleCandidate Film(string name, string? tmdb, int? year = null, string? imdb = null) =>
        new(TitleKind.Movie, name, year, null, Ids(tmdb, imdb), null, null);

    private static TitleCandidate Show(string name, string? tmdb, int? year = null) =>
        new(TitleKind.Series, name, year, null, Ids(tmdb), null, null);

    private static Dictionary<string, string?> Ids(string? tmdb, string? imdb = null)
    {
        var ids = new Dictionary<string, string?>();
        if (tmdb is not null)
        {
            ids["Tmdb"] = tmdb;
        }

        if (imdb is not null)
        {
            ids["Imdb"] = imdb;
        }

        return ids;
    }

    // — What a search may ask —

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" x ")]
    [InlineData("👩🏽")] // one character as a person counts them, however many UTF-16 units
    public void ATermUnderTwoCharactersIsRefused(string? term)
    {
        Assert.Null(TitleSearch.Parse(term, null, null, out var problem));
        Assert.Contains("Term", problem);
    }

    [Fact]
    public void ATermIsTrimmedAndBounded()
    {
        var query = TitleSearch.Parse("  the matrix \n", null, null, out var problem);
        Assert.Null(problem);
        Assert.Equal("the matrix", query!.Term);
        Assert.NotNull(TitleSearch.Parse("Up", null, null, out _));

        Assert.NotNull(TitleSearch.Parse(new string('a', 200), null, null, out _));
        Assert.Null(TitleSearch.Parse(new string('a', 201), null, null, out problem));
        Assert.Contains("200", problem);
    }

    [Theory]
    [InlineData(null, new[] { TitleKind.Movie, TitleKind.Series })]
    [InlineData("", new[] { TitleKind.Movie, TitleKind.Series })]
    [InlineData("Movie", new[] { TitleKind.Movie })]
    [InlineData("series", new[] { TitleKind.Series })]
    [InlineData("Series, Movie", new[] { TitleKind.Movie, TitleKind.Series })]
    [InlineData("Movie,Movie", new[] { TitleKind.Movie })]
    public void TypesAreFilmsShowsOrBoth(string? types, TitleKind[] expected)
    {
        Assert.Equal(expected, TitleSearch.Parse("farscape", types, null, out _)!.Kinds);
    }

    [Theory]
    [InlineData("Episode")]
    [InlineData("Movie,Person")]
    [InlineData("0")]
    [InlineData("1")]
    public void OtherTypesAreRefused(string types)
    {
        Assert.Null(TitleSearch.Parse("farscape", types, null, out var problem));
        Assert.Contains("Types", problem);
    }

    [Theory]
    [InlineData(null, 20)]
    [InlineData(5, 5)]
    [InlineData(50, 50)]
    [InlineData(51, 50)]
    [InlineData(1000, 50)]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    public void TheLimitIsTwentyAndHeldToOneToFifty(int? limit, int expected)
    {
        Assert.Equal(expected, TitleSearch.Parse("farscape", null, limit, out _)!.Limit);
    }

    [Theory]
    [InlineData("1399", 1399)]
    [InlineData(" 603 ", 603)]
    [InlineData("0", null)]
    [InlineData("-1", null)]
    [InlineData("tt0133093", null)]
    [InlineData("1e3", null)]
    [InlineData("99999999999", null)]
    [InlineData(null, null)]
    public void AShowsIdIsAWholeNumber(string? text, int? expected)
    {
        Assert.Equal(expected, TitleSearch.TmdbId(text));
    }

    // — What comes back —

    [Fact]
    public void OnlyTitlesWithANameAndATmdbIdAreGiven()
    {
        var found = TitleSearch.Arrange("farscape", 20,
            [Film("Farscape: The Peacekeeper Wars", "15377"), Film("No id", null), Film("   ", "1"), Film("Blank id", " ")]);

        Assert.Equal(["Farscape: The Peacekeeper Wars"], found.Select(r => r.Name));
    }

    [Fact]
    public void FilmsAndShowsAreInterleavedRankByRankFilmsFirst()
    {
        var films = new[] { Film("Alien", "348"), Film("Aliens", "679"), Film("Alien 3", "8077") };
        var shows = new[] { Show("Alien Nation", "4441"), Show("Resident Alien", "96580") };

        var found = TitleSearch.Arrange("alien x", 20, films, shows);

        Assert.Equal(["Alien", "Alien Nation", "Aliens", "Resident Alien", "Alien 3"], found.Select(r => r.Name));
        Assert.Equal(["Movie", "Series", "Movie", "Series", "Movie"], found.Select(r => r.Type));
    }

    [Fact]
    public void ATitleNamedExactlyAsSearchedComesFirst()
    {
        // TMDB's film search for "farscape" finds the film; its show search finds the show. The show is what was meant.
        var films = new[] { Film("Farscape: The Peacekeeper Wars", "15377") };
        var shows = new[] { Show("Farscape", "1435") };

        var found = TitleSearch.Arrange("farscape", 20, films, shows);
        Assert.Equal(["Farscape", "Farscape: The Peacekeeper Wars"], found.Select(r => r.Name));

        // Case, accents and punctuation do not matter; more than one exact match keeps the interleaved order.
        found = TitleSearch.Arrange("amelie", 20, [Film("Amélie", "194"), Film("Amelie Rocks", "1")], [Show("AMELIE!", "2")]);
        Assert.Equal(["Amélie", "AMELIE!", "Amelie Rocks"], found.Select(r => r.Name));
    }

    [Fact]
    public void EachTitleOnceAndTheLimitHolds()
    {
        // A film and a show may share a TMDb number: they are different titles.
        var films = new[] { Film("The Matrix", "603"), Film("The Matrix again", "603"), Film("The Matrix Reloaded", "604") };
        var shows = new[] { Show("Matrix", "603") };

        var found = TitleSearch.Arrange("the matrix", 20, films, shows);
        Assert.Equal(["The Matrix", "Matrix", "The Matrix Reloaded"], found.Select(r => r.Name));

        Assert.Equal(["The Matrix", "Matrix"], TitleSearch.Arrange("the matrix", 2, films, shows).Select(r => r.Name));
    }

    [Fact]
    public void AResultIsShapedForTheApp()
    {
        var candidate = new TitleCandidate(TitleKind.Movie, " The Matrix ", 1999, new DateTime(1999, 3, 30, 0, 0, 0, DateTimeKind.Utc),
            new Dictionary<string, string?> { ["tmdb"] = "603", ["Imdb"] = "tt0133093", ["Tvdb"] = null },
            "https://image.tmdb.org/t/p/original/f89U3ADr1oiB1s9GkdPOEpXUk5H.jpg", "  ");

        var result = TitleSearch.Shape(candidate)!;
        Assert.Equal("The Matrix", result.Name);
        Assert.Equal(new Dictionary<string, string> { ["Tmdb"] = "603", ["Imdb"] = "tt0133093" }, result.ProviderIds);
        Assert.Equal("Tmdb", result.ProviderIds.Keys.First());
        Assert.Null(result.Overview);

        // As Jellyfin writes it: PascalCase, nulls left out.
        var json = JsonSerializer.Serialize(result);
        Assert.Contains("\"Type\":\"Movie\"", json);
        Assert.Contains("\"PremiereDate\":\"1999-03-30T00:00:00Z\"", json);
        Assert.DoesNotContain("Overview", json);
    }

    [Fact]
    public void ADateIsTheDayTmdbGaveWhereverTheServerIs()
    {
        // Jellyfin's provider reads TMDB's bare day as the server's midnight and converts it to UTC.
        var tokyo = TimeZoneInfo.CreateCustomTimeZone("Plus9", TimeSpan.FromHours(9), "Plus9", "Plus9");
        var toronto = TimeZoneInfo.CreateCustomTimeZone("Minus5", TimeSpan.FromHours(-5), "Minus5", "Minus5");

        // 1 January 2000 in Tokyo is 31 December 1999 in UTC: the year would be wrong.
        var fromTokyo = new DateTime(1999, 12, 31, 15, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), TitleSearch.Day(fromTokyo, tokyo));

        var fromToronto = new DateTime(1999, 3, 30, 5, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(1999, 3, 30, 0, 0, 0, DateTimeKind.Utc), TitleSearch.Day(fromToronto, toronto));

        // Already midnight UTC, or never converted: that day.
        Assert.Equal(new DateTime(1999, 3, 30), TitleSearch.Day(new DateTime(1999, 3, 30, 0, 0, 0, DateTimeKind.Utc), toronto));
        Assert.Equal(new DateTime(1999, 3, 30), TitleSearch.Day(new DateTime(1999, 3, 30, 0, 0, 0, DateTimeKind.Unspecified), tokyo));
        Assert.Equal(DateTimeKind.Utc, TitleSearch.Day(new DateTime(1999, 3, 30), tokyo).Kind);
    }

    [Fact]
    public void TheYearFollowsTheDayAndOtherwiseTheProvider()
    {
        var undated = new TitleCandidate(TitleKind.Series, "Farscape", 1999, null, Ids("1435"), null, null);
        Assert.Equal(1999, TitleSearch.Shape(undated)!.ProductionYear);

        var nonsense = undated with { ProductionYear = 0 };
        Assert.Null(TitleSearch.Shape(nonsense)!.ProductionYear);
    }

    // — Asking the source —

    private sealed class Source : ITitleSource
    {
        public Func<TitleKind, Task<IReadOnlyList<TitleCandidate>>> Search { get; init; } = _ => Task.FromResult<IReadOnlyList<TitleCandidate>>([]);

        public Func<int, Task<IReadOnlyList<TitleSeason>?>> Show { get; init; } = _ => Task.FromResult<IReadOnlyList<TitleSeason>?>(null);

        public List<TitleKind> Asked { get; } = [];

        public Task<IReadOnlyList<TitleCandidate>> SearchAsync(TitleKind kind, string term, CancellationToken token)
        {
            lock (Asked)
            {
                Asked.Add(kind);
            }

            return Search(kind);
        }

        public Task<IReadOnlyList<TitleSeason>?> SeasonsAsync(int tmdbId, CancellationToken token) => Show(tmdbId);
    }

    [Fact]
    public async Task FilmsAndShowsAreSearchedAtTheSameTime()
    {
        // Neither answers until both have been asked.
        var both = new TaskCompletionSource();
        var asked = 0;
        var source = new Source
        {
            Search = async kind =>
            {
                if (Interlocked.Increment(ref asked) == 2)
                {
                    both.SetResult();
                }

                await both.Task.WaitAsync(TimeSpan.FromSeconds(5));
                return kind == TitleKind.Movie ? [Film("Farscape: The Peacekeeper Wars", "15377")] : [Show("Farscape", "1435")];
            },
        };

        var found = await TitleSearch.SearchAsync(source, TitleSearch.Parse("farscape", null, null, out _)!, CancellationToken.None);
        Assert.Equal(["Farscape", "Farscape: The Peacekeeper Wars"], found.Select(r => r.Name));
    }

    [Fact]
    public async Task OnlyTheKindAskedForIsSearched()
    {
        var source = new Source();
        await TitleSearch.SearchAsync(source, TitleSearch.Parse("the matrix", "Movie", null, out _)!, CancellationToken.None);
        Assert.Equal([TitleKind.Movie], source.Asked);
    }

    [Fact]
    public async Task AFailureIsNeverHalfAnAnswer()
    {
        // TMDB unreachable for shows: the search says it could not be made, not that there are only films.
        var source = new Source
        {
            Search = async kind =>
            {
                await Task.Yield();
                return kind == TitleKind.Movie ? [Film("Farscape: The Peacekeeper Wars", "15377")] : throw new HttpRequestException("unreachable");
            },
        };

        var failure = await Assert.ThrowsAsync<TitleSourceUnavailableException>(() =>
            TitleSearch.SearchAsync(source, TitleSearch.Parse("farscape", null, null, out _)!, CancellationToken.None));
        Assert.IsType<HttpRequestException>(failure.InnerException);

        // Too slow is a failure too: a cancellation the caller did not ask for.
        source = new Source { Search = _ => throw new TaskCanceledException() };
        await Assert.ThrowsAsync<TitleSourceUnavailableException>(() =>
            TitleSearch.SearchAsync(source, TitleSearch.Parse("farscape", null, null, out _)!, CancellationToken.None));
    }

    [Fact]
    public async Task TheCallerGoingAwayIsNotAFailureOfTmdb()
    {
        using var gone = new CancellationTokenSource();
        gone.Cancel();
        var source = new Source { Search = _ => throw new OperationCanceledException(gone.Token) };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TitleSearch.SearchAsync(source, TitleSearch.Parse("farscape", null, null, out _)!, gone.Token));
    }

    // — Seasons —

    private static TitleSeason Season(int number, int? episodes = null, string? name = null, DateTime? aired = null) =>
        new() { SeasonNumber = number, EpisodeCount = episodes, Name = name, PremiereDate = aired };

    [Fact]
    public void SeasonsAreNumberedFromOneInOrder()
    {
        var seasons = TitleSearch.Seasons([
            Season(2, 10, "Season 2"), Season(0, 30, "Specials"), Season(1, 10, " Season 1 ", new DateTime(2011, 4, 17, 0, 0, 0, DateTimeKind.Unspecified)),
            Season(1, 99, "Season 1 again"), Season(3, 0, ""), Season(-1, 1), Season(201, 1),
        ]);

        Assert.Equal([1, 2, 3], seasons.Select(s => s.SeasonNumber));
        Assert.Equal("Season 1", seasons[0].Name);
        Assert.Equal(10, seasons[0].EpisodeCount);
        Assert.Equal(new DateTime(2011, 4, 17, 0, 0, 0, DateTimeKind.Utc), seasons[0].PremiereDate);
        Assert.Equal(DateTimeKind.Utc, seasons[0].PremiereDate!.Value.Kind);

        // A season TMDB lists with no episodes yet, and no name: both left out.
        Assert.Null(seasons[2].EpisodeCount);
        Assert.Null(seasons[2].Name);
        Assert.Equal("{\"SeasonNumber\":3}", JsonSerializer.Serialize(seasons[2]));
    }

    [Fact]
    public async Task AShowTmdbDoesNotHaveIsNoneAndAFailureSaysSo()
    {
        Assert.Null(await TitleSearch.SeasonsAsync(new Source(), 1, CancellationToken.None));

        var failing = new Source { Show = _ => throw new HttpRequestException("unreachable") };
        await Assert.ThrowsAsync<TitleSourceUnavailableException>(() => TitleSearch.SeasonsAsync(failing, 1399, CancellationToken.None));

        var found = new Source { Show = _ => Task.FromResult<IReadOnlyList<TitleSeason>?>([Season(0, 1), Season(1, 10)]) };
        Assert.Equal([1], (await TitleSearch.SeasonsAsync(found, 1399, CancellationToken.None))!.Select(s => s.SeasonNumber));
    }

    // — TMDbLib's show, read through Jellyfin's client (as the new-episodes notice reads it) —

    /// <summary>TMDbLib's <c>SearchTvSeason</c>: the same names in 2.2.0 (Jellyfin 10.10) and 3.0.0 (12.1).</summary>
    private sealed class SearchTvSeason
    {
        public int SeasonNumber { get; set; }
        public int EpisodeCount { get; set; }
        public string? Name { get; set; }
        public DateTime? AirDate { get; set; }
    }

    private sealed class TvShow
    {
        public List<SearchTvSeason>? Seasons { get; set; }
    }

    private sealed class Client(TvShow? show)
    {
        public async Task<TvShow?> GetSeriesAsync(int tmdbId, string? language, string? imageLanguages, string? countryCode, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return show;
        }
    }

    [Fact]
    public async Task TheShowsSeasonsAreReadFromTmdbLib()
    {
        var show = new TvShow
        {
            Seasons =
            [
                new() { SeasonNumber = 0, EpisodeCount = 300, Name = "Specials" },
                new() { SeasonNumber = 1, EpisodeCount = 10, Name = "Season 1", AirDate = new DateTime(2011, 4, 17) },
            ],
        };

        var (found, unknown) = await TmdbSeries.ShowAsync(new Client(show), 1399, "en", "US", CancellationToken.None);
        Assert.Null(unknown);
        var (seasons, shape) = TmdbSeries.Seasons(found!);
        Assert.Null(shape);
        Assert.Equal([0, 1], seasons.Select(s => s.SeasonNumber));
        Assert.Equal(new DateTime(2011, 4, 17), seasons[1].PremiereDate);
        Assert.Equal("Season 1", seasons[1].Name);

        // TMDB has no such show: no show, and nothing unknown.
        (found, unknown) = await TmdbSeries.ShowAsync(new Client(null), 1, "en", "US", CancellationToken.None);
        Assert.Null(found);
        Assert.Null(unknown);

        // An answer of another shape says why.
        Assert.NotNull(TmdbSeries.Seasons(new { Name = "Game of Thrones" }).Unknown);
        Assert.NotNull(TmdbSeries.Seasons(new { Seasons = new[] { new { Number = 1 } } }).Unknown);
        Assert.Empty(TmdbSeries.Seasons(new TvShow()).Seasons);
    }
}
