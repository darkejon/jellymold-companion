using JellyMoldCompanion.Api;
using JellyMoldCompanion.AppData;
using JellyMoldCompanion.Elsewhere;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;
using JellyMoldCompanion.Storage;

namespace JellyMoldCompanion.Tests;

/// <summary>
/// Design §7a: a person's reviews and history are theirs, not one server's. Their app sends what they rated and watched
/// on other servers to the one that keeps their record, which keeps it under this library's copy where it has one.
/// </summary>
public class ElsewhereTests
{
    private static readonly DateTimeOffset Evening = Harness.Tuesday;
    private static readonly Guid Fenwick = Guid.Parse("f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0");
    private static readonly Guid FenwicksMatrix = Guid.Parse("12121212121212121212121212121212");

    private sealed class NoFacts : ILibraryFacts
    {
        public int? EpisodesInSeries(Guid seriesId) => null;

        public Guid? LastFileOfBook(Guid albumId) => null;
    }

    /// <summary>A title as another server's ItemRef describes it: its own id, and the same provider ids.</summary>
    private static TitleInput There(MediaSnapshot item, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Type = item.Kind.ToString(),
        Name = item.Name,
        ProductionYear = item.ProductionYear,
        RuntimeSeconds = item.Runtime?.TotalSeconds,
        SeriesName = item.SeriesName,
        SeasonNumber = item.SeasonNumber,
        EpisodeNumber = item.EpisodeNumber,
        ProviderIds = item.ProviderIds,
        SeriesProviderIds = item.SeriesProviderIds,
        AlbumName = item.AlbumName,
        Artists = item.Artists,
    };

    /// <summary>This library, as the person sees it: the items given, found by provider ids.</summary>
    private static Titles.LibraryLookup Library(params MediaSnapshot[] items) => title =>
        items.FirstOrDefault(i => i.Kind == title.Kind && MediaKeys.For(i).Intersect(MediaKeys.For(title)).Any());

    private static TitleReviewOutcome RateTitle(Harness h, TitleInput item, int? rating, DateTimeOffset ratedAt, string? text = null,
        bool deleted = false, Titles.LibraryLookup? library = null)
    {
        TitleReviewOutcome outcome = null!;
        h.Store.InTransaction(() => outcome = Reviews.PutTitle(h.Store, Harness.Jon.Id,
            new TitleReviewInput { Item = item, Rating = rating, Text = text, RatedAt = ratedAt, Deleted = deleted },
            library, ratedAt));
        return outcome;
    }

    private static OtherServerOutcome Watched(Harness h, OtherServerEntry entry, Titles.LibraryLookup? library = null,
        RecordingScope? scope = null, DateTimeOffset? now = null)
    {
        OtherServerOutcome outcome = null!;
        h.Store.InTransaction(() =>
        {
            h.Store.UpsertUser(Harness.Jon, Evening);
            h.Store.NoteOtherServer(Fenwick, "Fenwick", Evening);
            outcome = OtherServerHistory.Save(h.Store, Harness.Jon.Id, Fenwick, "Fenwick", entry, library,
                scope ?? RecordingScope.Everything, now ?? Evening.AddDays(30));
        });
        return outcome;
    }

    private static OtherServerEntry Film(string id = "fen-1", DateTimeOffset? at = null, string status = "Completed",
        string kind = "Played", double seconds = 7200, TitleInput? item = null) => new()
    {
        Id = id,
        Item = item ?? There(Harness.Film(), FenwicksMatrix),
        Kind = kind,
        Status = status,
        StartedAt = (at ?? Evening).AddHours(-2),
        LastActivityAt = at ?? Evening,
        CompletedAt = status == "Completed" ? at ?? Evening : null,
        FurthestSeconds = seconds,
        ActualSeconds = seconds,
        CreditedSeconds = status == "Completed" ? 7200 : seconds,
    };

    private static HistoryQueries Queries(Harness h) => new(h.Database);

    // — Reviews of titles from anywhere —

    [Fact]
    public void ATitleThisServerHasNeverHadIsRatedAndKeptWithWhatTheAppSaid()
    {
        using var h = new Harness();
        var outcome = RateTitle(h, There(Harness.Film()), 8, Evening, "Seen at a friend's.");

        Assert.Equal("Saved", outcome.Result);
        var review = Queries(h).Review(Harness.Jon.Id, outcome.ItemId!.Value)!;
        Assert.Equal(8, review.Rating);
        Assert.Equal("The Matrix", review.Item.Name);
        Assert.Equal("OtherServer", review.Item.Origin);
        Assert.False(review.Item.InLibrary);
        Assert.Equal("603", review.Item.ProviderIds["Tmdb"]);
        Assert.Single(Queries(h).Reviews(Harness.Jon.Id, null, 500).Changed);
    }

    [Fact]
    public void ATitleInThisLibraryIsRatedUnderTheLibrarysCopy()
    {
        using var h = new Harness();
        var outcome = RateTitle(h, There(Harness.Film()), 8, Evening, library: Library(Harness.Film()));

        Assert.Equal(Harness.Film().ItemId, outcome.ItemId);
        Assert.True(Queries(h).Review(Harness.Jon.Id, Harness.Film().ItemId)!.Item.InLibrary);
    }

    [Fact]
    public void TheSameTitleDescribedAgainIsTheSameReview()
    {
        using var h = new Harness();
        var first = RateTitle(h, There(Harness.Film()), 6, Evening);
        // Another server knows it by its IMDb id as well.
        var both = There(Harness.Film()) with { ProviderIds = new Dictionary<string, string> { ["Imdb"] = "tt0133093", ["Tmdb"] = "603" } };
        var second = RateTitle(h, both, 9, Evening.Minutes(5));
        // And a third by its IMDb id alone: the key it shares is enough.
        var imdb = There(Harness.Film()) with { ProviderIds = new Dictionary<string, string> { ["Imdb"] = "tt0133093" } };
        var third = RateTitle(h, imdb, 10, Evening.Minutes(10));

        Assert.Equal(first.ItemId, second.ItemId);
        Assert.Equal(first.ItemId, third.ItemId);
        Assert.Equal(1, h.Scalar("SELECT COUNT(*) FROM reviews"));
        Assert.Equal(10, Queries(h).Review(Harness.Jon.Id, first.ItemId!.Value)!.Rating);
    }

    [Fact]
    public void WhenTheLibraryGainsTheTitleTheReviewIsFoundThereAndMovesThereWhenNextRated()
    {
        using var h = new Harness();
        var kept = RateTitle(h, There(Harness.Film()), 7, Evening).ItemId!.Value;

        // The film is downloaded here later, under an item id of its own, and nobody has played it yet: its keys are
        // known only from the library.
        var copy = Harness.Film(id: Guid.NewGuid());
        var found = Queries(h).Review(Harness.Jon.Id, copy.ItemId, MediaKeys.For(copy))!;
        Assert.Equal(7, found.Rating);
        Assert.Equal(kept, found.ItemId);

        // Rated again from the library's copy: one review, now under it.
        h.Store.InTransaction(() => Reviews.Put(h.Store, Harness.Jon.Id, copy.ItemId, copy,
            new ReviewInput { Rating = 9, RatedAt = Evening.Minutes(5) }, Evening.Minutes(5)));

        Assert.Equal(1, h.Scalar("SELECT COUNT(*) FROM reviews"));
        var moved = Queries(h).Review(Harness.Jon.Id, copy.ItemId)!;
        Assert.Equal(copy.ItemId, moved.ItemId);
        Assert.Equal(9, moved.Rating);
        Assert.True(moved.Item.InLibrary);
        // The feed tells the person's devices, under the item it is now kept under.
        Assert.Equal(copy.ItemId, Queries(h).Reviews(Harness.Jon.Id, null, 500).Changed.Single().ItemId);
    }

    [Fact]
    public void ALibraryCopyIsRatedOnceWhateverCopyItWasRatedOnBefore()
    {
        using var h = new Harness();
        var old = Harness.Film();
        h.Store.InTransaction(() => Reviews.Put(h.Store, Harness.Jon.Id, old.ItemId, old,
            new ReviewInput { Rating = 6, RatedAt = Evening }, Evening));
        // A better rip replaces it in the library.
        var rerip = Harness.Film(id: Guid.NewGuid());
        h.Store.InTransaction(() => Reviews.Put(h.Store, Harness.Jon.Id, rerip.ItemId, rerip,
            new ReviewInput { Rating = 8, RatedAt = Evening.Minutes(1) }, Evening.Minutes(1)));

        Assert.Equal(1, h.Scalar("SELECT COUNT(*) FROM reviews"));
        Assert.Equal(8, Queries(h).Review(Harness.Jon.Id, old.ItemId)!.Rating);
    }

    [Fact]
    public void TheSameRatingSentAgainIsNoChange()
    {
        using var h = new Harness();
        var at = Evening.AddTicks(1234567);
        RateTitle(h, There(Harness.Film()), 9, at);

        Assert.Equal("Unchanged", RateTitle(h, There(Harness.Film()), 9, at).Result);
    }

    [Fact]
    public void AnOlderRatingFromElsewhereLeavesTheNewer()
    {
        using var h = new Harness();
        RateTitle(h, There(Harness.Film()), 9, Evening);
        var older = RateTitle(h, There(Harness.Film()), 3, Evening.Minutes(-30));

        Assert.Equal("Older", older.Result);
        Assert.Equal(9, Queries(h).Review(Harness.Jon.Id, older.ItemId!.Value)!.Rating);
    }

    [Fact]
    public void ARatingDeletedElsewhereIsDeletedHere()
    {
        using var h = new Harness();
        var kept = RateTitle(h, There(Harness.Film()), 9, Evening).ItemId!.Value;
        var deleted = RateTitle(h, There(Harness.Film()), null, Evening.Minutes(5), deleted: true);

        Assert.Equal("Deleted", deleted.Result);
        Assert.True(Queries(h).Review(Harness.Jon.Id, kept)!.Deleted);
        Assert.Equal("Unchanged", RateTitle(h, There(Harness.Film(tmdb: "999")), null, Evening, deleted: true).Result);
    }

    [Fact]
    public void ADeletionClearsTheTitleUnderEveryCopy()
    {
        using var h = new Harness();
        // Two copies rated before reviews were kept by title (0.10): both are the one title now.
        var a = Harness.Film();
        var b = Harness.Film(id: Guid.NewGuid());
        h.Store.InTransaction(() =>
        {
            h.Store.UpsertMedia(a, Evening);
            h.Store.UpsertMedia(b, Evening);
            foreach (var (item, rating) in new[] { (a, 6), (b, 8) })
            {
                h.Store.Execute(
                    "INSERT INTO reviews (user_id, item_id, rating, rated_at, updated_at, updated_seq) VALUES ($u, $i, $r, $at, $at, 1);",
                    ("$u", Harness.Jon.Id.ToString("N")), ("$i", item.ItemId.ToString("N")), ("$r", rating), ("$at", Evening.ToUnixTimeMilliseconds()));
            }
        });

        h.Store.InTransaction(() => Reviews.Delete(h.Store, Harness.Jon.Id, b.ItemId, Evening.Minutes(5), Evening.Minutes(5)));

        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM reviews WHERE deleted = 0"));
    }

    [Theory]
    [InlineData("Audio", 8, null, "notRateable")]
    [InlineData("Movie", 11, null, "badRating")]
    [InlineData("Movie", null, null, "badRating")]
    [InlineData("Movie", 8, Reviews.MaxTextCharacters + 1, "tooLong")]
    [InlineData("Jellyfish", 8, null, "badItem")]
    public void WhatCannotBeRatedIsRefusedWithAReason(string type, int? rating, int? words, string reason)
    {
        using var h = new Harness();
        var item = There(Harness.Film()) with { Type = type };
        var outcome = RateTitle(h, item, rating, Evening, words is { } n ? new string('a', n) : null);

        Assert.Equal("Rejected", outcome.Result);
        Assert.Equal(reason, outcome.Reason);
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM reviews"));
    }

    [Fact]
    public void AnEpisodeNeedsItsSeriesAndNumbers()
    {
        using var h = new Harness();
        var bare = There(Harness.Episode()) with { SeriesName = null, SeriesProviderIds = null, ProviderIds = null };
        Assert.Equal("badItem", RateTitle(h, bare, 8, Evening).Reason);

        var named = There(Harness.Episode()) with { SeriesProviderIds = null };
        Assert.Equal("Saved", RateTitle(h, named, 8, Evening).Result);
    }

    [Fact]
    public void ALibraryItemThePersonHasNoHistoryOfIsNeverTakenForTheirs()
    {
        using var h = new Harness();
        // In the library (someone else played it), but the lookup — as this person sees the library — does not find it:
        // it may be in a library they cannot see.
        h.Store.InTransaction(() => h.Store.UpsertMedia(Harness.Film(), Evening));
        var outcome = RateTitle(h, There(Harness.Film()), 8, Evening, library: Library());

        Assert.NotEqual(Harness.Film().ItemId, outcome.ItemId);
        Assert.Equal("OtherServer", Queries(h).Review(Harness.Jon.Id, outcome.ItemId!.Value)!.Item.Origin);
    }

    // — History from other servers —

    [Fact]
    public void AViewingOnAnotherServerIsKeptWithWhereItWasWatched()
    {
        using var h = new Harness();
        var outcome = Watched(h, Film());

        Assert.Equal("Added", outcome.Result);
        var entry = Queries(h).Changes(Harness.Jon.Id, null, 500).Changed.Single();
        Assert.Equal("other-server", entry.Source);
        Assert.Equal(new OtherServerRef(Fenwick, "Fenwick", "fen-1"), entry.Server);
        Assert.Equal("Completed", entry.Status);
        Assert.Equal("Position", entry.CompletedBy);
        Assert.Equal(7200, entry.CreditedSeconds);
        Assert.Equal("OtherServer", entry.Item.Origin);
        Assert.False(entry.Undated);
    }

    [Fact]
    public void ItCountsInThePersonsStatsHere()
    {
        using var h = new Harness();
        Watched(h, Film());
        Watched(h, Film(id: "fen-2", at: Evening.AddDays(1), item: There(Harness.Episode())));

        var summary = Queries(h).Summary(Harness.Jon.Id, TimeZoneInfo.Utc, 5, new NoFacts(), Evening.AddDays(1).AddHours(1));
        Assert.Equal(1, summary.Films.Watched);
        Assert.Equal(1, summary.Episodes.Watched);
        // Its time played there is a session here, so the days count towards a streak.
        Assert.Equal(2, summary.Streaks.CurrentDays);
        Assert.Equal(14400, summary.ByYear.Single().ActualSeconds);
    }

    [Fact]
    public void SendingItAgainChangesNothingAndAChangeUpdatesIt()
    {
        using var h = new Harness();
        // To the microsecond, as an app's clock gives it: kept to the millisecond.
        var at = Evening.AddTicks(1234567);
        var first = Watched(h, Film(status: "InProgress", seconds: 1800, at: at));
        var again = Watched(h, Film(status: "InProgress", seconds: 1800, at: at));
        var finished = Watched(h, Film(at: Evening.AddHours(1)));

        Assert.Equal("Unchanged", again.Result);
        Assert.Equal("Updated", finished.Result);
        Assert.Equal(first.EntryId, finished.EntryId);
        Assert.Single(h.Viewings());
        Assert.Equal("completed", h.Viewings().Single().Status);
    }

    [Fact]
    public void ATitleInThisLibraryIsWatchedUnderTheLibrarysCopy()
    {
        using var h = new Harness();
        var film = Harness.Film(minutes: 120);
        h.Start(film, Evening.AddDays(-7), 0);
        h.Stop(film, h.Play(film, Evening.AddDays(-7), 0, 7200, step: 60), 7200);

        Watched(h, Film(), Library(film));

        var (entries, _) = Queries(h).ItemHistory(Harness.Jon.Id, film.ItemId);
        Assert.Equal(2, entries.Count);
        Assert.Equal(2, entries.Single(e => e.Source == "other-server").Ordinal);
        Assert.True(entries.Single(e => e.Source == "other-server").Item.InLibrary);
    }

    [Fact]
    public void AViewingThisServerAlreadyHasCountsOnce()
    {
        using var h = new Harness();
        var film = Harness.Film(minutes: 120);
        h.Start(film, Evening.AddHours(-2), 0);
        h.Stop(film, h.Play(film, Evening.AddHours(-2), 0, 7200, step: 60), 7200);

        // The same evening, under another server's id for this one (it was reinstalled, say).
        var outcome = Watched(h, Film(at: Evening.AddHours(1)), Library(film));

        Assert.Equal("Duplicate", outcome.Result);
        var summary = Queries(h).Summary(Harness.Jon.Id, TimeZoneInfo.Utc, 5, new NoFacts(), Evening.AddHours(2));
        Assert.Equal(1, summary.Films.Viewings);
        Assert.DoesNotContain(Queries(h).Changes(Harness.Jon.Id, null, 500).Changed, e => e.Source == "other-server");
    }

    [Fact]
    public void ATickWithNoDateCountsAsWatchedInNoYear()
    {
        using var h = new Harness();
        var outcome = Watched(h, Film(kind: "Marked", seconds: 0) with
        {
            StartedAt = DateTimeOffset.MinValue, LastActivityAt = DateTimeOffset.MinValue, CompletedAt = DateTimeOffset.MinValue,
            Estimated = true,
        });

        Assert.Equal("Added", outcome.Result);
        var entry = Queries(h).Changes(Harness.Jon.Id, null, 500).Changed.Single();
        Assert.True(entry.Undated);
        Assert.Equal(DateTime.MinValue, entry.StartedAt);
        Assert.Equal(DateTime.MinValue, entry.CompletedAt);
        Assert.Equal("Marked", entry.Kind);
        Assert.Equal("Mark", entry.CompletedBy);

        var summary = Queries(h).Summary(Harness.Jon.Id, TimeZoneInfo.Utc, 5, new NoFacts(), Evening);
        Assert.Equal(1, summary.Films.Watched);
        Assert.Empty(summary.ByYear);
        Assert.Equal(DateTime.MinValue, summary.Films.Recent.Single().LastWatched);
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM sessions"));
    }

    [Fact]
    public void ATickWithNoDateOfSomethingWatchedHereIsThatViewing()
    {
        using var h = new Harness();
        var film = Harness.Film(minutes: 120);
        h.Start(film, Evening.AddDays(-400), 0);
        h.Stop(film, h.Play(film, Evening.AddDays(-400), 0, 7200, step: 60), 7200);

        var outcome = Watched(h, Film(kind: "Marked", seconds: 0) with { StartedAt = null, LastActivityAt = null, CompletedAt = null }, Library(film));

        Assert.Equal("Duplicate", outcome.Result);
    }

    [Fact]
    public void AnEntryItsServerTakesBackStopsCountingAndIsKept()
    {
        using var h = new Harness();
        var token = Queries(h).CurrentToken();
        var added = Watched(h, Film());
        var removed = false;
        h.Store.InTransaction(() => removed = OtherServerHistory.Remove(h.Store, Harness.Jon.Id, Fenwick, "fen-1"));

        Assert.True(removed);
        var feed = Queries(h).Changes(Harness.Jon.Id, token, 500);
        Assert.Equal([added.EntryId!.Value], feed.Removed);
        Assert.Single(h.Viewings());
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM sessions WHERE counted = 1"));

        // Sent again later (its import redone there, say): it counts again.
        Assert.Equal("Updated", Watched(h, Film()).Result);
        Assert.Equal(1, h.Scalar("SELECT COUNT(*) FROM sessions WHERE counted = 1"));
    }

    [Fact]
    public void TakingBackOneLetsTheOneItStoodInForCountAgain()
    {
        using var h = new Harness();
        Watched(h, Film(id: "fen-1"));
        // The same viewing again under another server id the app once knew this one by.
        var twin = Watched(h, Film(id: "fen-1b", at: Evening.AddMinutes(10)));
        Assert.Equal("Duplicate", twin.Result);

        h.Store.InTransaction(() => OtherServerHistory.Remove(h.Store, Harness.Jon.Id, Fenwick, "fen-1"));

        var standing = Queries(h).History(Harness.Jon.Id, null, null, null, 0, 100).Items.Single();
        Assert.Equal(twin.EntryId, standing.Id);
    }

    [Fact]
    public void TheExportSaysWhereItWasWatched()
    {
        using var h = new Harness();
        Watched(h, Film());
        Watched(h, Film(id: "fen-2", kind: "Marked", seconds: 0, item: There(Harness.Film(tmdb: "604"))) with
        {
            StartedAt = null, LastActivityAt = null, CompletedAt = null,
        });

        using var csv = new StringWriter();
        Queries(h).ExportCsv(csv, [Harness.Jon.Id]);
        var lines = csv.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.EndsWith(",server", lines[0], StringComparison.Ordinal);
        Assert.All(lines.Skip(1), l => Assert.EndsWith(",Fenwick", l, StringComparison.Ordinal));
        // The tick with no date has no dates.
        Assert.Single(lines, l => l.StartsWith("jon,,,Completed,Marked,other-server,", StringComparison.Ordinal));

        using var json = new MemoryStream();
        Queries(h).ExportJson(json, [Harness.Jon.Id]);
        using var document = System.Text.Json.JsonDocument.Parse(json.ToArray());
        var servers = document.RootElement.GetProperty("People")[0].GetProperty("History").EnumerateArray()
            .Select(e => e.GetProperty("Server").GetProperty("EntryId").GetString()).ToList();
        Assert.Equal(["fen-1", "fen-2"], servers.Order().ToList());
    }

    [Theory]
    [InlineData("", "Played", "Completed", "badId")]
    [InlineData("fen-1", "Watched", "Completed", "badKind")]
    [InlineData("fen-1", "Played", "Superseded", "badStatus")]
    public void WhatCannotBeKeptIsRefusedWithAReason(string id, string kind, string status, string reason)
    {
        using var h = new Harness();
        var outcome = Watched(h, Film(id: id, kind: kind, status: status));

        Assert.Equal("Rejected", outcome.Result);
        Assert.Equal(reason, outcome.Reason);
        Assert.Empty(h.Viewings());
    }

    [Fact]
    public void ImpossibleEntriesAreRefused()
    {
        using var h = new Harness();
        Assert.Equal("inTheFuture", Watched(h, Film(at: Evening.AddDays(2)), now: Evening).Reason);
        Assert.Equal("badTimes", Watched(h, Film() with { StartedAt = Evening.AddHours(1) }).Reason);
        Assert.Equal("implausibleSeconds", Watched(h, Film() with { ActualSeconds = -5 }).Reason);
        Assert.Equal("badItem", Watched(h, Film(item: new TitleInput { Type = "Movie" })).Reason);
        Assert.Equal("notRecorded", Watched(h, Film(), scope: new RecordingScope { ExcludedUsers = new HashSet<Guid> { Harness.Jon.Id } }).Reason);
        Assert.Empty(h.Viewings());
    }

    [Fact]
    public void AHomeVideoWithNoIdsIsKnownByTheOtherServersIdForIt()
    {
        using var h = new Harness();
        var video = new TitleInput { Id = Guid.NewGuid(), Type = "Video", Name = "Holiday 2019" };
        var first = Watched(h, Film(id: "v1", item: video));
        var second = Watched(h, Film(id: "v2", at: Evening.AddDays(3), item: video));

        Assert.Equal("Added", second.Result);
        Assert.Single(h.Viewings().Select(v => v.ItemId).Distinct());
        Assert.NotNull(first.EntryId);
    }
}
