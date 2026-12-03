using System.Text.Json;
using JellyMoldCompanion.Api;
using JellyMoldCompanion.AppData;
using JellyMoldCompanion.Elsewhere;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;

namespace JellyMoldCompanion.Tests;

/// <summary>
/// A season rated as well as a film, an episode or a show (0.13.0). Known by its series and its number, Specials (0)
/// included; its own provider ids are a season's, never taken for the series'. Never a viewing.
/// </summary>
public class SeasonReviewTests
{
    private static readonly DateTimeOffset Evening = Harness.Tuesday;

    private sealed class NoFacts : ILibraryFacts
    {
        public int? EpisodesInSeries(Guid seriesId) => null;

        public Guid? LastFileOfBook(Guid albumId) => null;
    }

    /// <summary>Deep Space Nine's third season, as this library has it.</summary>
    private static MediaSnapshot Season(int number = 3, Guid? id = null, string? tvdbSeason = "5768") => new()
    {
        ItemId = id ?? Guid.Parse("cccccccccccccccccccccccccccccccc"),
        Kind = MediaKind.Season,
        Name = number == 0 ? "Specials" : $"Season {number}",
        ProductionYear = 1994,
        SeriesId = Guid.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
        SeriesName = "Deep Space Nine",
        SeasonNumber = number,
        ProviderIds = tvdbSeason is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["Tvdb"] = tvdbSeason },
        SeriesProviderIds = new Dictionary<string, string> { ["Tvdb"] = "73244", ["Tmdb"] = "580" },
    };

    /// <summary>The season as another server's ItemRef gives it: that server's ids, the same provider ids.</summary>
    private static TitleInput There(MediaSnapshot season, IReadOnlyDictionary<string, string>? ownIds = null) => new()
    {
        Id = Guid.NewGuid(),
        Type = "Season",
        Name = season.Name,
        SeriesName = season.SeriesName,
        SeasonNumber = season.SeasonNumber,
        ProductionYear = season.ProductionYear,
        ProviderIds = ownIds ?? season.ProviderIds,
        SeriesProviderIds = season.SeriesProviderIds,
    };

    /// <summary>
    /// This library, as the person sees it, matched the way the plugin matches a season: by its own ids, else by its
    /// series' ids and its number. Never by name.
    /// </summary>
    private static Titles.LibraryLookup Library(params MediaSnapshot[] seasons) => title =>
        seasons.FirstOrDefault(s => s.Kind == title.Kind && MediaKeys.For(s).Intersect(MediaKeys.For(title)).Any());

    private static void Rate(Harness h, MediaSnapshot season, int rating, DateTimeOffset at, string? text = null) =>
        h.Store.InTransaction(() => Reviews.Put(h.Store, Harness.Jon.Id, season.ItemId, season,
            new ReviewInput { Rating = rating, Text = text, RatedAt = at }, at));

    private static TitleReviewOutcome RateTitle(Harness h, TitleInput item, int? rating, DateTimeOffset at, bool deleted = false,
        Titles.LibraryLookup? library = null)
    {
        TitleReviewOutcome outcome = null!;
        h.Store.InTransaction(() => outcome = Reviews.PutTitle(h.Store, Harness.Jon.Id,
            new TitleReviewInput { Item = item, Rating = rating, RatedAt = at, Deleted = deleted }, library, at));
        return outcome;
    }

    private static HistoryQueries Queries(Harness h) => new(h.Database);

    [Fact]
    public void ASeasonIsRatedByItsIdAndCarriesItsShow()
    {
        using var h = new Harness();
        Rate(h, Season(), 8, Evening, "The Dominion arrives.");

        var review = Queries(h).Review(Harness.Jon.Id, Season().ItemId)!;
        Assert.Equal(8, review.Rating);
        Assert.Equal("Season", review.Item.Type);
        Assert.Equal("Season 3", review.Item.Name);
        Assert.Equal(3, review.Item.SeasonNumber);
        Assert.Null(review.Item.EpisodeNumber);
        Assert.Equal(Guid.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"), review.Item.SeriesId);
        Assert.Equal("Deep Space Nine", review.Item.SeriesName);
        Assert.Equal("5768", review.Item.ProviderIds["Tvdb"]);
        Assert.Equal("73244", review.Item.SeriesProviderIds["Tvdb"]);
        Assert.True(review.Item.InLibrary);
    }

    [Fact]
    public void TheSameRulesHold()
    {
        using var h = new Harness();
        Rate(h, Season(), 8, Evening);
        Rate(h, Season(), 4, Evening.AddMinutes(-5)); // older: stays as it was
        Assert.Equal(8, Queries(h).Review(Harness.Jon.Id, Season().ItemId)!.Rating);

        Assert.Throws<AppDataException>(() => Rate(h, Season(), 8, Evening.AddMinutes(1), new string('a', Reviews.MaxTextCharacters + 1)));

        h.Store.InTransaction(() => Reviews.Delete(h.Store, Harness.Jon.Id, Season().ItemId, Evening.AddMinutes(2), Evening.AddMinutes(2)));
        Assert.True(Queries(h).Review(Harness.Jon.Id, Season().ItemId)!.Deleted);
    }

    [Fact]
    public void ByTitleItIsFoundInTheLibraryByItsSeriesAndNumber()
    {
        using var h = new Harness();
        // The other server's season has no id of its own: its series' ids and its number find this library's.
        var outcome = RateTitle(h, There(Season(), ownIds: new Dictionary<string, string>()), 9, Evening, library: Library(Season()));

        Assert.Equal("Saved", outcome.Result);
        Assert.Equal(Season().ItemId, outcome.ItemId);
        Assert.Equal("Library", Queries(h).Review(Harness.Jon.Id, Season().ItemId)!.Item.Origin);
    }

    [Fact]
    public void ByTitleItIsNeverFoundByTheShowsNameAlone()
    {
        using var h = new Harness();
        var nameOnly = There(Season()) with { ProviderIds = null, SeriesProviderIds = null };
        var outcome = RateTitle(h, nameOnly, 9, Evening, library: Library(Season()));

        Assert.Equal("Saved", outcome.Result);
        Assert.NotEqual(Season().ItemId, outcome.ItemId);
        Assert.Equal("OtherServer", Queries(h).Review(Harness.Jon.Id, outcome.ItemId!.Value)!.Item.Origin);
    }

    [Fact]
    public void ItsOwnIdsAreNeverTakenForTheSeries()
    {
        // TVDB numbers seasons and series from different counters, so the same number can be both.
        var season = Season(tvdbSeason: "73244");
        Assert.DoesNotContain(MediaKeys.For(season), k => MediaKeys.For(Harness.Show()).Contains(k));
        Assert.Contains("tvdb-season:73244", MediaKeys.For(season));
        Assert.Contains("tvdb-series:73244|s03", MediaKeys.For(season));
    }

    [Fact]
    public void WithNoCopyHereItIsKeptAsATitleFromElsewhere()
    {
        using var h = new Harness();
        var outcome = RateTitle(h, There(Season(0)), 7, Evening);

        Assert.Equal("Saved", outcome.Result);
        var review = Queries(h).Review(Harness.Jon.Id, outcome.ItemId!.Value)!;
        Assert.Equal("Season", review.Item.Type);
        Assert.Equal("Specials", review.Item.Name);
        Assert.Equal(0, review.Item.SeasonNumber);
        Assert.Equal("Deep Space Nine", review.Item.SeriesName);
        Assert.Equal("580", review.Item.SeriesProviderIds["Tmdb"]);
        Assert.False(review.Item.InLibrary);
        Assert.Equal("OtherServer", review.Item.Origin);

        // Sent again, it is the same title.
        Assert.Equal(outcome.ItemId, RateTitle(h, There(Season(0)), 7, Evening).ItemId);
    }

    [Fact]
    public void ASeasonRatedElsewhereMovesToThisLibrarysCopyWhenRatedAgain()
    {
        using var h = new Harness();
        var kept = RateTitle(h, There(Season()), 6, Evening).ItemId!.Value;
        Assert.NotEqual(Season().ItemId, kept);

        // GET finds it from this library's copy straight away, by the copy's keys.
        Assert.Equal(6, Queries(h).Review(Harness.Jon.Id, Season().ItemId, MediaKeys.For(Season()))!.Rating);

        Rate(h, Season(), 8, Evening.AddDays(1));
        Assert.Equal(1, h.Scalar("SELECT COUNT(*) FROM reviews"));
        var review = Queries(h).Review(Harness.Jon.Id, Season().ItemId)!;
        Assert.Equal(Season().ItemId, review.ItemId);
        Assert.Equal(8, review.Rating);
    }

    [Fact]
    public void ASeasonIsNotItsNeighbour()
    {
        using var h = new Harness();
        Rate(h, Season(3), 8, Evening);
        Rate(h, Season(4, Guid.Parse("c4c4c4c4c4c4c4c4c4c4c4c4c4c4c4c4"), tvdbSeason: "5769"), 5, Evening);
        Assert.Equal(8, Queries(h).Review(Harness.Jon.Id, Season(3).ItemId)!.Rating);
        Assert.Equal(2, h.Scalar("SELECT COUNT(*) FROM reviews WHERE deleted = 0"));
    }

    [Fact]
    public void ADeletionByTitleClearsIt()
    {
        using var h = new Harness();
        Rate(h, Season(), 8, Evening);
        Assert.Equal("Deleted", RateTitle(h, There(Season(), ownIds: new Dictionary<string, string>()), null, Evening.AddMinutes(1), deleted: true).Result);
        Assert.True(Queries(h).Review(Harness.Jon.Id, Season().ItemId)!.Deleted);
    }

    [Fact]
    public void ASeasonNeedsItsSeriesAndNumber()
    {
        using var h = new Harness();
        Assert.Equal("badItem", RateTitle(h, There(Season()) with { SeasonNumber = null, ProviderIds = null }, 8, Evening).Reason);
        Assert.Equal("badItem", RateTitle(h, There(Season()) with { SeriesName = null, SeriesProviderIds = null, ProviderIds = null }, 8, Evening).Reason);
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM reviews"));
    }

    [Fact]
    public void ItIsInTheFeedAsASeason()
    {
        using var h = new Harness();
        Rate(h, Season(), 8, Evening);
        var changed = Assert.Single(Queries(h).Reviews(Harness.Jon.Id, null, 500).Changed);
        Assert.Equal("Season", changed.Item.Type);
        Assert.Equal(3, changed.Item.SeasonNumber);
        Assert.Equal("Deep Space Nine", changed.Item.SeriesName);
    }

    [Fact]
    public void ASeasonReviewIsNeverAViewing()
    {
        using var h = new Harness();
        Rate(h, Season(), 8, Evening);
        RateTitle(h, There(Season(5, Guid.NewGuid(), tvdbSeason: "5770")), 7, Evening);

        var summary = Queries(h).Summary(Harness.Jon.Id, TimeZoneInfo.Utc, 5, new NoFacts(), Evening.AddHours(1));
        Assert.Equal(0, summary.Films.Watched + summary.Episodes.Watched + summary.Series.Started);
        Assert.Empty(summary.Recent);
        Assert.Empty(summary.ByYear);
        Assert.Equal(0, Queries(h).Series(Harness.Jon.Id, "recent", 0, 50, new NoFacts()).TotalRecordCount);
        Assert.Equal(0, Queries(h).Films(Harness.Jon.Id, "recent", 0, 50).TotalRecordCount);
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM viewings"));

        // In the export as a review, not a viewing.
        using var csv = new StringWriter();
        Queries(h).ExportCsv(csv, [Harness.Jon.Id]);
        var rows = csv.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Contains(",Review,,Season,", r, StringComparison.Ordinal));

        using var json = new MemoryStream();
        Queries(h).ExportJson(json, [Harness.Jon.Id]);
        using var document = JsonDocument.Parse(json.ToArray());
        var person = document.RootElement.GetProperty("People")[0];
        Assert.Equal(0, person.GetProperty("History").GetArrayLength());
        Assert.Equal(2, person.GetProperty("Reviews").GetArrayLength());
    }

    /// <summary>
    /// The first sync after a server reaches 0.13.0 (2026-12-02): JellyMold has rated seasons on the device since before,
    /// and holds them back until <c>/Info</c> lists <c>seasonReviews</c>. Then they all arrive at once, each with its
    /// own old <c>RatedAt</c>: this server's seasons by id, other servers' by title in one batch, in whatever order.
    /// </summary>
    [Fact]
    public void TheFirstSyncsBurstOfOldSeasonRatingsLands()
    {
        using var h = new Harness();
        var now = Evening.AddDays(10);
        var here = Enumerable.Range(1, 7).Select(n => Season(n, Guid.Parse($"c0c0c0c0c0c0c0c0c0c0c0c0c0c0c0{n:x2}"), tvdbSeason: $"57{n:00}")).ToList();

        // A rating of season 3 made here yesterday, on the person's iPad, after the phone's offline one below.
        h.Store.InTransaction(() => Reviews.Put(h.Store, Harness.Jon.Id, here[2].ItemId, here[2],
            new ReviewInput { Rating = 9, RatedAt = now.AddDays(-1) }, now.AddDays(-1)));

        // This server's own seasons, by id, rated days ago.
        foreach (var (season, i) in here.Select((s, i) => (s, i)))
        {
            h.Store.InTransaction(() => Reviews.Put(h.Store, Harness.Jon.Id, season.ItemId, season,
                new ReviewInput { Rating = 2 + i, RatedAt = now.AddDays(-9).AddHours(i) }, now));
        }

        // Other servers' seasons, by title, in one batch: forty shows' Specials and first seasons, one of them twice
        // (rated, then rated again later, sent newest first), and one of this library's seasons by its show and number.
        var batch = new List<TitleReviewInput>();
        for (var show = 0; show < 40; show++)
        {
            foreach (var number in new[] { 0, 1 })
            {
                batch.Add(new TitleReviewInput
                {
                    Item = new TitleInput
                    {
                        Type = "Season", Name = number == 0 ? "Specials" : "Season 1", SeriesName = $"Show {show}", SeasonNumber = number,
                        SeriesProviderIds = new Dictionary<string, string> { ["Tvdb"] = (990100 + show).ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    },
                    Rating = 1 + (show + number) % 10,
                    RatedAt = now.AddDays(-30).AddMinutes(show * 2 + number),
                });
            }
        }

        var twice = batch[0].Item!;
        batch.Insert(0, new TitleReviewInput { Item = twice, Rating = 10, RatedAt = now.AddDays(-2) });
        batch.Add(new TitleReviewInput { Item = There(here[4], ownIds: new Dictionary<string, string>()), Rating = 3, RatedAt = now.AddDays(-20) });

        IReadOnlyList<TitleReviewOutcome> outcomes = null!;
        h.Store.InTransaction(() => outcomes = batch.Select(b => Reviews.PutTitle(h.Store, Harness.Jon.Id, b, Library([.. here]), now)).ToList());

        Assert.All(outcomes, o => Assert.NotEqual("Rejected", o.Result));
        Assert.Equal("Saved", outcomes[0].Result);
        Assert.Equal("Older", outcomes[1].Result); // the same Specials, rated before the one just sent
        Assert.Equal("Older", outcomes[^1].Result); // season 5 was rated by id more recently than this
        Assert.Equal(here[4].ItemId, outcomes[^1].ItemId);

        var queries = Queries(h);
        Assert.Equal(9, queries.Review(Harness.Jon.Id, here[2].ItemId)!.Rating); // the iPad's, newer than the phone's
        Assert.Equal(6, queries.Review(Harness.Jon.Id, here[4].ItemId)!.Rating);
        Assert.Equal(10, queries.Review(Harness.Jon.Id, outcomes[0].ItemId!.Value)!.Rating);

        // One review a season: 7 here, 80 from elsewhere.
        Assert.Equal(87, h.Scalar("SELECT COUNT(*) FROM reviews WHERE deleted = 0"));
        var feed = queries.Reviews(Harness.Jon.Id, null, 500).Changed;
        Assert.Equal(87, feed.Count);
        Assert.All(feed, r => Assert.Equal("Season", r.Item.Type));

        // And none of it is watching.
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM viewings"));
    }

    [Fact]
    public void AnotherServersHistoryCannotBeASeason()
    {
        using var h = new Harness();
        OtherServerOutcome outcome = null!;
        h.Store.InTransaction(() =>
        {
            h.Store.UpsertUser(Harness.Jon, Evening);
            outcome = OtherServerHistory.Save(h.Store, Harness.Jon.Id, Guid.NewGuid(), "Fenwick", new OtherServerEntry
            {
                Id = "fen-s3", Item = There(Season()), Kind = "Played", Status = "Completed",
                LastActivityAt = Evening, CompletedAt = Evening, CreditedSeconds = 3600, ActualSeconds = 3600, FurthestSeconds = 3600,
            }, null, RecordingScope.Everything, Evening.AddDays(1));
        });
        Assert.Equal("Rejected", outcome.Result);
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM viewings"));
    }
}
