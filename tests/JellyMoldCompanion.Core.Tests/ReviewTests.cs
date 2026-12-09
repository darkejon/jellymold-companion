using System.Text;
using System.Text.Json;
using JellyMoldCompanion.Api;
using JellyMoldCompanion.AppData;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;

namespace JellyMoldCompanion.Tests;

/// <summary>Design §16 idea 17: each person's own ratings and short reviews, kept on their server.</summary>
public class ReviewTests
{
    private static readonly DateTimeOffset Evening = Harness.Tuesday;

    /// <summary>A person rates something from one of their devices, which says when they did.</summary>
    private static void Rate(Harness h, MediaSnapshot? item, int rating, DateTimeOffset ratedAt, string? text = null,
        RecordedUser? user = null, Guid? itemId = null, DateTimeOffset? arrives = null) =>
        h.Store.InTransaction(() => Reviews.Put(h.Store, (user ?? Harness.Jon).Id, itemId ?? item!.ItemId, item,
            new ReviewInput { Rating = rating, Text = text, RatedAt = ratedAt }, arrives ?? ratedAt));

    private static bool Delete(Harness h, MediaSnapshot item, DateTimeOffset deletedAt, RecordedUser? user = null)
    {
        var existed = false;
        h.Store.InTransaction(() => existed = Reviews.Delete(h.Store, (user ?? Harness.Jon).Id, item.ItemId, deletedAt, deletedAt));
        return existed;
    }

    private static Review? ReviewOf(Harness h, MediaSnapshot item, RecordedUser? user = null) =>
        new HistoryQueries(h.Database).Review((user ?? Harness.Jon).Id, item.ItemId);

    private static ReviewFeed Feed(Harness h, string? since = null, int limit = 500, RecordedUser? user = null) =>
        new HistoryQueries(h.Database).Reviews((user ?? Harness.Jon).Id, since, limit);

    [Fact]
    public void ARatingIsKeptWithWhatTheItemWas()
    {
        using var h = new Harness();
        Rate(h, Harness.Film(), 7, Evening, "  Still holds up.  ");

        var review = ReviewOf(h, Harness.Film())!;
        Assert.Equal(7, review.Rating);
        Assert.Equal("Still holds up.", review.Text);
        Assert.Equal(Evening.UtcDateTime, review.RatedAt);
        Assert.False(review.Deleted);
        Assert.Equal("Movie", review.Item.Type);
        Assert.Equal("The Matrix", review.Item.Name);
        Assert.Equal(1999, review.Item.ProductionYear);
        Assert.True(review.Item.InLibrary);
    }

    [Fact]
    public void AnEpisodeCarriesItsShowSeasonAndNumber()
    {
        using var h = new Harness();
        Rate(h, Harness.Episode(season: 3, episode: 7), 9, Evening);

        var item = ReviewOf(h, Harness.Episode())!.Item;
        Assert.Equal("Episode", item.Type);
        Assert.Equal("Deep Space Nine", item.SeriesName);
        Assert.Equal(3, item.SeasonNumber);
        Assert.Equal(7, item.EpisodeNumber);
    }

    [Fact]
    public void ASeriesIsRatedAsAWholeAndKeptApartFromAFilmWithTheSameNumber()
    {
        using var h = new Harness();
        Rate(h, Harness.Show(tmdb: "603"), 10, Evening);

        Assert.Equal("Series", ReviewOf(h, Harness.Show())!.Item.Type);
        // TMDb numbers films and series separately: a series 603 is not The Matrix.
        Assert.Empty(MediaKeys.For(Harness.Show(tmdb: "603")).Intersect(MediaKeys.For(Harness.Film(tmdb: "603"))));
    }

    [Fact]
    public void RatingAgainReplacesTheRatingAndTheWords()
    {
        using var h = new Harness();
        Rate(h, Harness.Film(), 7, Evening, "Good.");
        Rate(h, Harness.Film(), 8, Evening.Minutes(5));

        var review = ReviewOf(h, Harness.Film())!;
        Assert.Equal(8, review.Rating);
        Assert.Null(review.Text);
    }

    [Fact]
    public void TheLatestRatingWinsWhicheverDeviceReachesTheServerFirst()
    {
        using var h = new Harness();
        // On the plane at 20:00 the phone gave it three stars; at 20:05 on the iPad, at home, four. The iPad reaches the
        // server first; the phone only when it lands.
        Rate(h, Harness.Film(), 8, Evening.Minutes(5), "On the iPad");
        Rate(h, Harness.Film(), 6, Evening, "On the phone", arrives: Evening.Minutes(90));

        var review = ReviewOf(h, Harness.Film())!;
        Assert.Equal(8, review.Rating);
        Assert.Equal("On the iPad", review.Text);
    }

    [Fact]
    public void ADeletionLeavesAMarkerTheOtherDevicesHear()
    {
        using var h = new Harness();
        Rate(h, Harness.Film(), 7, Evening, "Some words");
        var token = Feed(h).Next;

        Assert.True(Delete(h, Harness.Film(), Evening.Minutes(10)));

        var marker = Assert.Single(Feed(h, token).Changed);
        Assert.True(marker.Deleted);
        Assert.Null(marker.Rating);
        Assert.Null(marker.Text); // the words are gone, not kept out of sight
        Assert.Equal(Evening.Minutes(10).UtcDateTime, marker.RatedAt);
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM reviews WHERE text IS NOT NULL OR rating IS NOT NULL"));
    }

    [Fact]
    public void DeletingWhatWasNeverRatedFindsNothing()
    {
        using var h = new Harness();
        Assert.False(Delete(h, Harness.Film(), Evening));
        Assert.Empty(Feed(h).Changed);
    }

    [Fact]
    public void AnOlderDeletionLeavesANewerRatingAndANewerRatingUndoesADeletion()
    {
        using var h = new Harness();
        Rate(h, Harness.Film(), 7, Evening.Minutes(30));
        Delete(h, Harness.Film(), Evening.Minutes(10)); // deleted on the phone before the iPad rated it again
        Assert.Equal(7, ReviewOf(h, Harness.Film())!.Rating);

        Delete(h, Harness.Film(), Evening.Minutes(40));
        Rate(h, Harness.Film(), 5, Evening.Minutes(35), arrives: Evening.Minutes(50)); // older than the deletion: stays deleted
        Assert.True(ReviewOf(h, Harness.Film())!.Deleted);

        Rate(h, Harness.Film(), 4, Evening.Minutes(60));
        var review = ReviewOf(h, Harness.Film())!;
        Assert.False(review.Deleted);
        Assert.Equal(4, review.Rating);
    }

    [Fact]
    public void TheSameReviewSentTwiceIsNothingNew()
    {
        using var h = new Harness();
        Rate(h, Harness.Film(), 7, Evening, "Twice");
        var token = Feed(h).Next;

        Rate(h, Harness.Film(), 7, Evening, "Twice", arrives: Evening.Minutes(1));

        Assert.Empty(Feed(h, token).Changed);
    }

    [Fact]
    public void AReviewOutlivesTheItemAndCanStillBeChanged()
    {
        using var h = new Harness();
        Rate(h, Harness.Episode(), 6, Evening);
        h.Recorder.Apply(new LibraryItemRemoved(Evening.AddDays(2), Harness.Show().ItemId)); // the whole series goes

        var kept = ReviewOf(h, Harness.Episode())!;
        Assert.False(kept.Item.InLibrary);
        Assert.NotNull(kept.Item.RemovedAt);
        Assert.Equal("Deep Space Nine", kept.Item.SeriesName);

        // Rated again from the stats page, with nothing left in the library to look it up by.
        Rate(h, null, 8, Evening.AddDays(3), itemId: Harness.Episode().ItemId);
        Assert.Equal(8, ReviewOf(h, Harness.Episode())!.Rating);
    }

    [Fact]
    public void SomethingGoneCanBeRatedOnlyByWhoeverWatchedOrRatedIt()
    {
        using var h = new Harness();
        var film = Harness.Film(minutes: 120);
        h.Start(film, Evening, 0);
        var end = h.Play(film, Evening, 0, 7200);
        h.Stop(film, end, 7200);
        h.Recorder.Apply(new LibraryItemRemoved(Evening.AddDays(1), film.ItemId));

        Rate(h, null, 9, Evening.AddDays(2), itemId: film.ItemId); // Jon watched it
        Assert.Equal(9, ReviewOf(h, film)!.Rating);

        var refused = Assert.Throws<AppDataException>(() => Rate(h, null, 3, Evening.AddDays(2), user: Harness.Sam, itemId: film.ItemId));
        Assert.True(refused.NotFound); // Sam never did, and is not told what it was
        Assert.True(Assert.Throws<AppDataException>(() => Rate(h, null, 3, Evening, itemId: Guid.NewGuid())).NotFound);
    }

    [Fact]
    public void OnlyFilmsEpisodesAndSeriesCanBeRated()
    {
        using var h = new Harness();
        var song = Assert.Throws<AppDataException>(() => Rate(h, Harness.Song(), 8, Evening));
        Assert.False(song.NotFound);
        Assert.Throws<AppDataException>(() => Rate(h, Harness.Book(), 8, Evening));
        Assert.Throws<AppDataException>(() => Rate(h, Harness.Film() with { Kind = MediaKind.Video }, 8, Evening));
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM reviews"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(-2)]
    public void ARatingIsHalfStarsFromOneToTen(int rating)
    {
        using var h = new Harness();
        Assert.Throws<AppDataException>(() => Rate(h, Harness.Film(), rating, Evening));
    }

    [Fact]
    public void ARatingIsRequired()
    {
        using var h = new Harness();
        Assert.Throws<AppDataException>(() => h.Store.InTransaction(() =>
            Reviews.Put(h.Store, Harness.Jon.Id, Harness.Film().ItemId, Harness.Film(), new ReviewInput { Text = "Words alone" }, Evening)));
    }

    [Fact]
    public void TheWordsAreKeptWholeUpToTheLimitAsAPersonCountsThem()
    {
        Assert.Null(Reviews.Text("   "));
        Assert.Null(Reviews.Text(null));

        // JellyMold lets a person type 700; longer words — a review from Letterboxd — are kept whole (2026-12-09).
        Assert.Equal(701, Reviews.Text(new string('a', 701))!.Length);
        Assert.Equal(Reviews.MaxTextCharacters, Reviews.Text(new string('a', Reviews.MaxTextCharacters))!.Length);
        Assert.Throws<AppDataException>(() => Reviews.Text(new string('a', Reviews.MaxTextCharacters + 1)));

        // An emoji with a skin tone is four UTF-16 units and one character: the limit counts it once.
        var thumbs = string.Concat(Enumerable.Repeat("👍🏽", Reviews.MaxTextCharacters));
        Assert.Equal(thumbs, Reviews.Text(thumbs));
        Assert.Throws<AppDataException>(() => Reviews.Text(thumbs + "!"));
    }

    [Theory]
    [InlineData("Line one\nline two", "Line one line two")]
    [InlineData("Pasted\r\nfrom Notes", "Pasted from Notes")]
    [InlineData("Two\n\nparagraphs", "Two paragraphs")]
    [InlineData("Ends with a space \nthen more", "Ends with a space then more")]
    [InlineData("\nStarts and ends with breaks\n", "Starts and ends with breaks")]
    [InlineData("A line separator\u2028and a paragraph one\u2029too", "A line separator and a paragraph one too")]
    [InlineData("No breaks at all", "No breaks at all")]
    public void TheWordsAreOneParagraphAsJellyMoldKeepsThem(string sent, string kept) =>
        Assert.Equal(kept, Reviews.Text(sent));

    [Fact]
    public void ABreakDoesNotCountAgainstTheLimitTwice()
    {
        // Half the limit, a blank line, half again: one paragraph one over the limit with its space, so one too many.
        var half = new string('a', Reviews.MaxTextCharacters / 2);
        Assert.Throws<AppDataException>(() => Reviews.Text(half + "\n\n" + half));
        Assert.Equal(Reviews.MaxTextCharacters, Reviews.Text(half + "\n\n" + half[1..])!.Length);
    }

    [Fact]
    public void WhenItWasRatedMustBeBelievable()
    {
        var now = Evening;
        Assert.Equal(now, Reviews.When(null, now));
        Assert.Equal(now.Minutes(5), Reviews.When(now.Minutes(5), now)); // a device's clock a little ahead
        Assert.Throws<AppDataException>(() => Reviews.When(now.AddHours(1), now));
        Assert.Throws<AppDataException>(() => Reviews.When(new DateTimeOffset(1985, 1, 1, 0, 0, 0, TimeSpan.Zero), now));
    }

    [Fact]
    public void OnePersonsReviewsAreNotAnothers()
    {
        using var h = new Harness();
        Rate(h, Harness.Film(), 7, Evening);
        Rate(h, Harness.Film(), 2, Evening, user: Harness.Sam);

        Assert.Equal(7, ReviewOf(h, Harness.Film())!.Rating);
        Assert.Equal(2, Assert.Single(Feed(h, user: Harness.Sam).Changed).Rating);
    }

    [Fact]
    public void TheFeedComesInPagesAndStartsAgainForAnotherDatabase()
    {
        using var h = new Harness();
        Rate(h, Harness.Film(), 7, Evening);
        Rate(h, Harness.Episode(), 8, Evening.Minutes(1));
        Rate(h, Harness.Show(), 9, Evening.Minutes(2));

        var first = Feed(h, limit: 2);
        Assert.Equal(2, first.Changed.Count);
        Assert.True(first.More);
        var second = Feed(h, first.Next, limit: 2);
        Assert.Equal("Series", Assert.Single(second.Changed).Item.Type);
        Assert.False(second.More);
        Assert.Empty(Feed(h, second.Next).Changed);

        var stranger = Convert.ToBase64String(Encoding.UTF8.GetBytes("another-database:2")).TrimEnd('=');
        var resync = Feed(h, stranger);
        Assert.True(resync.Resync);
        Assert.Equal(3, resync.Changed.Count);
    }

    [Fact]
    public void TheExportCarriesTheReviewsStandingNow()
    {
        using var h = new Harness();
        Rate(h, Harness.Film(), 7, Evening, "Words, with a comma");
        Rate(h, Harness.Show(), 9, Evening.Minutes(1));
        Delete(h, Harness.Show(), Evening.Minutes(2));
        var queries = new HistoryQueries(h.Database);

        using var json = new MemoryStream();
        queries.ExportJson(json, [Harness.Jon.Id]);
        using var document = JsonDocument.Parse(json.ToArray());
        var reviews = document.RootElement.GetProperty("People")[0].GetProperty("Reviews");
        var only = Assert.Single(reviews.EnumerateArray());
        Assert.Equal(7, only.GetProperty("Rating").GetInt32());
        Assert.Equal("The Matrix", only.GetProperty("Item").GetProperty("Name").GetString());

        using var csv = new StringWriter();
        queries.ExportCsv(csv, [Harness.Jon.Id]);
        var lines = csv.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.EndsWith(",rated_at,stars,review,server", lines[0], StringComparison.Ordinal);
        var row = Assert.Single(lines, l => l.Contains(",Review,", StringComparison.Ordinal));
        Assert.Contains(",Movie,The Matrix,", row, StringComparison.Ordinal);
        Assert.EndsWith(",3.5,\"Words, with a comma\",", row, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExportOfEveryoneIncludesWhoeverOnlyReviewed()
    {
        using var h = new Harness();
        Rate(h, Harness.Film(), 7, Evening, user: Harness.Sam);
        Assert.Contains(Harness.Sam.Id, new HistoryQueries(h.Database).Reviewers());
    }
}
