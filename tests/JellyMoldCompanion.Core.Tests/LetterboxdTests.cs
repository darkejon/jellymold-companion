using System.IO.Compression;
using System.Text;
using JellyMoldCompanion.Api;
using JellyMoldCompanion.AppData;
using JellyMoldCompanion.Import;
using JellyMoldCompanion.Lookup;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;

namespace JellyMoldCompanion.Tests;

/// <summary>Design §8.5: a Letterboxd export's history, ratings and reviews.</summary>
public class LetterboxdTests
{
    private static readonly CountingRules Rules = new();
    private static readonly DateTimeOffset Install = Harness.Tuesday.AddDays(100);
    private static readonly LibraryIndex Library = new([Harness.Film(minutes: 136)]);

    private const string Diary = """
        Date,Name,Year,Letterboxd URI,Rating,Rewatch,Tags,Watched Date
        2024-03-02,The Matrix,1999,https://boxd.it/d1,4,,,2024-03-01
        2024-05-10,The Matrix,1999,https://boxd.it/d2,4.5,Yes,,2024-05-09
        2024-03-09,"Paris, Texas",1984,https://boxd.it/d3,,,,2024-03-08
        """;

    private const string Watched = """
        Date,Name,Year,Letterboxd URI
        2024-03-02,The Matrix,1999,https://boxd.it/f1
        2023-01-15,Stalker,1979,https://boxd.it/f2
        """;

    private const string Ratings = """
        Date,Name,Year,Letterboxd URI,Rating
        2024-06-01,The Matrix,1999,https://boxd.it/f1,5
        2023-01-15,Stalker,1979,https://boxd.it/f2,3.5
        """;

    private const string ReviewsCsv = """
        Date,Name,Year,Letterboxd URI,Rating,Rewatch,Review,Tags,Watched Date
        2024-03-02,The Matrix,1999,https://boxd.it/r1,4,,"First time. <i>Whoa.</i>",,2024-03-01
        2024-05-10,The Matrix,1999,https://boxd.it/r2,4.5,Yes,"Better again.<br />Still holds up &amp; then some.",,2024-05-09
        2024-03-09,"Paris, Texas",1984,https://boxd.it/r3,,,"No stars, just words. I <3 it.",,2024-03-08
        """;

    private static LetterboxdExport Csv(string csv) => LetterboxdExport.FromCsv(new StringReader(csv));

    private static (IReadOnlyList<ImportCandidate> Viewings, IReadOnlyList<ImportReviewCandidate> Reviews) Build(
        LetterboxdExport export, bool halfStar = false, LibraryIndex? library = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? tmdb = null, DateTimeOffset? now = null) =>
        LetterboxdSource.Build(export, Harness.Jon.Id, Harness.Jon.Name, library ?? Library,
            tmdb ?? new Dictionary<string, IReadOnlyDictionary<string, string>>(), Rules, halfStar, now ?? Install);

    private static byte[] Zip(params (string Name, string Csv)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, csv) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(csv);
            }
        }

        return memory.ToArray();
    }

    // — Reading the export —

    [Theory]
    [InlineData(Diary, LetterboxdFile.Diary)]
    [InlineData(Watched, LetterboxdFile.Watched)]
    [InlineData(Ratings, LetterboxdFile.Ratings)]
    [InlineData(ReviewsCsv, LetterboxdFile.Reviews)]
    public void EachFileIsToldByItsColumns(string csv, LetterboxdFile kind) =>
        Assert.Equal(kind, Assert.Single(Csv(csv).Files).Key);

    [Fact]
    public void AFileThatIsNotLetterboxdsIsRefused() =>
        Assert.Throws<FormatException>(() => Csv("date,title,tmdb\n2024-01-01,Heat,949\n"));

    [Fact]
    public void TheZipIsReadFromItsTopFilesOnly()
    {
        var bytes = Zip(("diary.csv", Diary), ("ratings.csv", Ratings), ("reviews.csv", ReviewsCsv),
            ("deleted/reviews.csv", ReviewsCsv), ("likes/films.csv", Watched), ("watchlist.csv", Watched));

        var export = LetterboxdExport.Read(new MemoryStream(bytes));

        Assert.Equal([LetterboxdFile.Diary, LetterboxdFile.Ratings, LetterboxdFile.Reviews], export.Files.Keys.Order());
    }

    [Fact]
    public void AZipWithNoneOfItsFilesIsRefused() =>
        Assert.Throws<FormatException>(() => LetterboxdExport.Read(new MemoryStream(Zip(("watchlist.csv", Watched)))));

    [Fact]
    public void OneCsvIsReadAsWellAsTheZip() =>
        Assert.Equal(LetterboxdFile.Ratings,
            Assert.Single(LetterboxdExport.Read(new MemoryStream(Encoding.UTF8.GetBytes(Ratings))).Files).Key);

    [Theory]
    [InlineData("0.5", 1)]
    [InlineData("3.5", 7)]
    [InlineData("5", 10)]
    [InlineData("", null)]
    [InlineData("0", null)]
    public void StarsAreHalfStarsTimesTwo(string stars, int? rating) =>
        Assert.Equal(rating, LetterboxdSource.Rating(stars));

    [Theory]
    [InlineData("<b>Great</b> film.<br/>Second line &amp; more", "Great film.\nSecond line & more")]
    [InlineData("I <3 it, and a < b", "I <3 it, and a < b")]
    [InlineData("<blockquote>Quoted</blockquote>Mine", "Quoted\nMine")]
    [InlineData("<a href=\"https://letterboxd.com\">a link</a>", "a link")]
    [InlineData("   ", null)]
    public void AReviewsFormattingBecomesPlainText(string html, string? text) =>
        Assert.Equal(text, LetterboxdSource.PlainText(html));

    // — What it brings in —

    [Fact]
    public void RatingsAloneAddNoViewings()
    {
        // Their dates are when a film was rated, not watched: read as history, they would make up viewings.
        var (viewings, reviews) = Build(Csv(Ratings));

        Assert.Empty(viewings);
        Assert.Equal(2, reviews.Count);
        Assert.Empty(LetterboxdSource.Read(new StringReader(Ratings), Harness.Jon.Id, "jon", Library, Rules));
    }

    [Fact]
    public void TheWatchedListAddsOnlyFilmsTheDiaryNeverLogged()
    {
        var export = LetterboxdExport.Read(new MemoryStream(Zip(("diary.csv", Diary), ("watched.csv", Watched))));
        var (viewings, _) = Build(export);

        Assert.Equal(4, viewings.Count); // three diary entries, and Stalker from the watched list
        Assert.Single(viewings, v => v.Item.Name == "Stalker");
        Assert.Equal(2, viewings.Count(v => v.Item.Name == "The Matrix"));
    }

    [Fact]
    public void EachFilmGetsItsCurrentRatingAndItsNewestWords()
    {
        var export = LetterboxdExport.Read(new MemoryStream(Zip(("ratings.csv", Ratings), ("reviews.csv", ReviewsCsv))));
        var (_, reviews) = Build(export);

        var matrix = Assert.Single(reviews, r => r.Item.Name == "The Matrix");
        Assert.True(matrix.Matched);
        Assert.Equal(10, matrix.Rating); // ratings.csv: five stars now, though the review gave four and a half
        Assert.Equal("Better again.\nStill holds up & then some.", matrix.Text);
        Assert.Equal(new DateTimeOffset(2024, 6, 1, 12, 0, 0, TimeSpan.Zero), matrix.RatedAt); // the later of the two

        var stalker = Assert.Single(reviews, r => r.Item.Name == "Stalker");
        Assert.Equal(7, stalker.Rating);
        Assert.Null(stalker.Text);
        Assert.False(stalker.Matched);
    }

    [Fact]
    public void ADiaryAloneGivesEachFilmItsLatestRating()
    {
        var (viewings, reviews) = Build(Csv(Diary));

        Assert.Equal(3, viewings.Count);
        var matrix = Assert.Single(reviews);
        Assert.Equal(9, matrix.Rating);
        Assert.Equal(new DateTimeOffset(2024, 5, 10, 12, 0, 0, TimeSpan.Zero), matrix.RatedAt);
    }

    [Fact]
    public void AReviewWithNoStarsIsLeftOutUnlessBroughtInAtHalfAStar()
    {
        var left = Assert.Single(Build(Csv(ReviewsCsv)).Reviews, r => r.Item.Name == "Paris, Texas");
        Assert.Null(left.Rating);
        Assert.False(left.AtHalfStar);

        var brought = Assert.Single(Build(Csv(ReviewsCsv), halfStar: true).Reviews, r => r.Item.Name == "Paris, Texas");
        Assert.Equal(1, brought.Rating);
        Assert.True(brought.AtHalfStar);
        Assert.Equal("No stars, just words. I <3 it.", brought.Text);
    }

    [Fact]
    public void ARatingIsNeverDatedAfterNow()
    {
        var now = new DateTimeOffset(2024, 6, 1, 9, 0, 0, TimeSpan.Zero); // the morning of the day it was rated
        var matrix = Assert.Single(Build(Csv(Ratings), now: now).Reviews, r => r.Item.Name == "The Matrix");
        Assert.Equal(now, matrix.RatedAt);
    }

    [Fact]
    public void AFilmFoundOnTmdbIsMatchedToTheLibraryUnderAnotherTitle()
    {
        // The library has it as "The Matrix"; Letterboxd, say, under its working title.
        const string csv = "Date,Name,Year,Letterboxd URI,Rating\n2024-06-01,Matrix (Working Title),1999,https://boxd.it/x,5\n";
        var tmdb = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            [LetterboxdSource.FilmKey("Matrix (Working Title)", 1999)] = new Dictionary<string, string> { ["Tmdb"] = "603" },
        };

        var found = Assert.Single(Build(Csv(csv), tmdb: tmdb).Reviews);
        Assert.True(found.Matched);
        Assert.Equal(Harness.Film().ItemId, found.Item.ItemId);

        var notFound = Assert.Single(Build(Csv(csv)).Reviews);
        Assert.False(notFound.Matched);
    }

    [Fact]
    public void AFilmNotInTheLibraryIsKeptWithTmdbsId()
    {
        var tmdb = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            [LetterboxdSource.FilmKey("Stalker", 1979)] = new Dictionary<string, string> { ["Tmdb"] = "1398", ["Imdb"] = "tt0079944" },
        };

        var stalker = Assert.Single(Build(Csv(Ratings), tmdb: tmdb).Reviews, r => r.Item.Name == "Stalker");
        Assert.False(stalker.Matched);
        Assert.Equal("1398", stalker.Item.ProviderIds!["Tmdb"]);
    }

    // — TMDB's ids —

    private sealed class FakeTmdb(Func<string, IReadOnlyList<TitleCandidate>> answer) : ITitleSource
    {
        public int Asked;

        public Task<IReadOnlyList<TitleCandidate>> SearchAsync(TitleKind kind, string term, CancellationToken token)
        {
            Interlocked.Increment(ref Asked);
            return Task.FromResult(answer(term));
        }

        public Task<IReadOnlyList<TitleSeason>?> SeasonsAsync(int tmdbId, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<TitleSeason>?>(null);
    }

    private static TitleCandidate Found(string name, int? year, string tmdb) =>
        new(TitleKind.Movie, name, year, null, new Dictionary<string, string?> { ["Tmdb"] = tmdb }, null, null);

    [Fact]
    public void TmdbsAnswerIsTheSameTitleAndYear()
    {
        IReadOnlyList<TitleCandidate> results = [Found("Solaris", 2002, "2103"), Found("Solaris", 1972, "593"), Found("Solaris Rising", 1972, "1")];

        Assert.Equal("593", LetterboxdTitles.Pick(results, "Solaris", 1972)!["Tmdb"]);
        Assert.Equal("593", LetterboxdTitles.Pick(results, "Solaris", 1973)!["Tmdb"]); // a year either side
        Assert.Null(LetterboxdTitles.Pick(results, "Solaris", 1990));
        Assert.Null(LetterboxdTitles.Pick(results, "Solaris", null)); // two of that name and no year to choose by
    }

    [Fact]
    public async Task EachFilmIsLookedUpOnceAndFoundByItsKey()
    {
        var tmdb = new FakeTmdb(term => term == "Stalker" ? [Found("Stalker", 1979, "1398")] : []);
        var found = await LetterboxdTitles.IdentifyAsync(tmdb, [("Stalker", 1979), ("Nothing Like It", 2001)], 4,
            TimeSpan.FromMinutes(1), CancellationToken.None);

        Assert.Equal(2, tmdb.Asked);
        Assert.Equal("1398", found.Ids[LetterboxdSource.FilmKey("Stalker", 1979)]["Tmdb"]);
        Assert.Single(found.Ids);
        Assert.False(found.Unavailable);
    }

    [Fact]
    public async Task WhenTmdbCannotBeAskedItStopsTrying()
    {
        var tmdb = new FakeTmdb(_ => throw new TitleSourceUnavailableException("no provider"));
        var films = Enumerable.Range(1, 40).Select(i => ($"Film {i}", (int?)2000)).ToList();

        var found = await LetterboxdTitles.IdentifyAsync(tmdb, films, 1, TimeSpan.FromMinutes(1), CancellationToken.None);

        Assert.True(found.Unavailable);
        Assert.Equal(5, tmdb.Asked);
        Assert.Empty(found.Ids);
    }

    // — Importing them —

    private static Harness Started()
    {
        var h = new Harness();
        h.Store.InTransaction(() => h.Store.UpsertUser(Harness.Jon, Install));
        return h;
    }

    private static ImportReport Preview(Harness h, IReadOnlyList<ImportCandidate> viewings, IReadOnlyList<ImportReviewCandidate> reviews)
    {
        var request = new ImportPreviewRequest(Install)
        {
            Source = ImportSources.Letterboxd, UserId = Harness.Jon.Id, Candidates = viewings, Reviews = reviews,
        };
        h.Recorder.Apply(request);
        return Harness.Answer(request.Done.Task);
    }

    private static ImportReport Commit(Harness h, Guid importId)
    {
        var request = new ImportCommitRequest(Install, importId);
        h.Recorder.Apply(request);
        return Harness.Answer(request.Done.Task);
    }

    private static ImportReport Import(Harness h, LetterboxdExport export, bool halfStar = false)
    {
        var (viewings, reviews) = Build(export, halfStar);
        return Commit(h, Preview(h, viewings, reviews).ImportId);
    }

    private static ImportUndone Undo(Harness h, Guid importId)
    {
        var undo = new ImportUndoRequest(Install.AddMinutes(5), importId);
        h.Recorder.Apply(undo);
        return Harness.Answer(undo.Done.Task);
    }

    private static Review? ReviewOf(Harness h, Guid itemId) => new HistoryQueries(h.Database).Review(Harness.Jon.Id, itemId);

    private static void Rate(Harness h, MediaSnapshot item, int rating, DateTimeOffset at, string? text = null) =>
        h.Store.InTransaction(() => Reviews.Put(h.Store, Harness.Jon.Id, item.ItemId, item,
            new ReviewInput { Rating = rating, Text = text, RatedAt = at }, at));

    private static LetterboxdExport Everything() =>
        LetterboxdExport.Read(new MemoryStream(Zip(("diary.csv", Diary), ("ratings.csv", Ratings), ("reviews.csv", ReviewsCsv))));

    [Fact]
    public void APreviewSaysWhatItWouldBringInAndWritesNothing()
    {
        using var h = Started();
        var (viewings, reviews) = Build(Everything());

        var preview = Preview(h, viewings, reviews);

        Assert.Equal(3, preview.ReviewRows);
        Assert.Equal(2, preview.Reviews); // The Matrix and Stalker
        Assert.Equal(1, preview.ReviewsNotInLibrary); // Stalker
        Assert.Equal(1, preview.ReviewsWithoutStars); // Paris, Texas
        Assert.Equal(3, preview.ReviewSample.Count);
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM reviews"));
    }

    [Fact]
    public void ACommitWritesThePersonsRatingsAsTheImports()
    {
        using var h = Started();
        var report = Import(h, Everything());

        Assert.Equal(2, report.Reviews);
        var matrix = ReviewOf(h, Harness.Film().ItemId)!;
        Assert.Equal(10, matrix.Rating);
        Assert.Equal("Better again. Still holds up & then some.", matrix.Text); // one paragraph, as every review is
        Assert.Equal(2, h.Scalar($"SELECT COUNT(*) FROM reviews WHERE import_id = '{report.ImportId:N}'"));
    }

    [Fact]
    public void AReviewIsKeptWholeHoweverLong()
    {
        using var h = Started();
        var words = string.Concat(Enumerable.Repeat("A long review, as Letterboxd reviews can be. ", 100)).Trim();
        var csv = $"Date,Name,Year,Letterboxd URI,Rating,Rewatch,Review,Tags,Watched Date\n2024-05-10,The Matrix,1999,https://boxd.it/r,4,,\"{words}\",,\n";

        Import(h, Csv(csv));

        Assert.True(words.Length > 4000);
        Assert.Equal(words, ReviewOf(h, Harness.Film().ItemId)!.Text);
    }

    [Fact]
    public void ANewerRatingHereStays()
    {
        using var h = Started();
        Rate(h, Harness.Film(), 6, new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), "Changed my mind.");

        var report = Import(h, Everything());

        Assert.Equal(1, report.ReviewsNewerHere);
        Assert.Equal(6, ReviewOf(h, Harness.Film().ItemId)!.Rating);
    }

    [Fact]
    public void ImportingTheSameExportAgainChangesNothing()
    {
        using var h = Started();
        Import(h, Everything());

        var again = Import(h, Everything());

        Assert.Equal(0, again.Reviews);
        Assert.Equal(2, again.ReviewsAlreadyHere);
    }

    [Fact]
    public void BroughtInAtHalfAStarWhenThePersonChooses()
    {
        using var h = Started();
        var report = Import(h, Everything(), halfStar: true);

        Assert.Equal(3, report.Reviews);
        Assert.Equal(1, report.ReviewsAtHalfStar);
        Assert.Equal(0, report.ReviewsWithoutStars);
    }

    [Fact]
    public void UndoTakesBackItsRatingsButNotOnesRatedSince()
    {
        using var h = Started();
        var report = Import(h, Everything());
        var stalker = Unmatched.Film("Stalker", 1979, new Dictionary<string, string>()).ItemId;
        // The person rates The Matrix again in JellyMold: it is theirs now, not the import's.
        Rate(h, Harness.Film(), 8, Install.AddMinutes(1));

        var undone = Undo(h, report.ImportId);

        Assert.Equal(1, undone.Reviews); // Stalker
        Assert.Equal(8, ReviewOf(h, Harness.Film().ItemId)!.Rating);
        // A marker, so the person's devices hear of it.
        Assert.Equal(1, h.Scalar($"SELECT deleted FROM reviews WHERE item_id = '{stalker:N}'"));
    }

    [Fact]
    public void AnUndoneImportCanBeMadeAgain()
    {
        using var h = Started();
        var first = Import(h, Everything());
        Undo(h, first.ImportId);

        var again = Import(h, Everything());

        Assert.Equal(2, again.Reviews);
        Assert.Equal(10, ReviewOf(h, Harness.Film().ItemId)!.Rating);
    }

    [Fact]
    public void ADeletionOfThePersonsOwnIsNotUndoneByImportingAgain()
    {
        using var h = Started();
        Import(h, Everything());
        h.Store.InTransaction(() => Reviews.Delete(h.Store, Harness.Jon.Id, Harness.Film().ItemId, Install.AddMinutes(1), Install.AddMinutes(1)));

        var again = Import(h, Everything());

        Assert.Equal(1, again.ReviewsNewerHere); // The Matrix: deleted since, by the person
        Assert.Equal(1, h.Scalar($"SELECT deleted FROM reviews WHERE item_id = '{Harness.Film().ItemId:N}'"));
    }

    [Fact]
    public void TheSameReviewSentBackCutShortKeepsItsWholeWords()
    {
        // JellyMold keeps and shows at most 700 characters: a device that sends back what it holds must not cut it.
        using var h = Started();
        var words = new string('a', 1200);
        var at = new DateTimeOffset(2024, 5, 10, 12, 0, 0, TimeSpan.Zero);
        Import(h, Csv($"Date,Name,Year,Letterboxd URI,Rating,Rewatch,Review,Tags,Watched Date\n2024-05-10,The Matrix,1999,https://boxd.it/r,4,,{words},,\n"));

        Rate(h, Harness.Film(), 8, at, words[..700]);
        Rate(h, Harness.Film(), 8, at, words[..699] + "…");

        Assert.Equal(words, ReviewOf(h, Harness.Film().ItemId)!.Text);
    }

    // A device holding only JellyMold's cut of a long review (its iCloud copy) gives it new stars before it has the
    // whole words: the new stars and time are taken, and the words stay whole.

    private static readonly DateTimeOffset Reviewed = new(2024, 5, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly string LongWords = string.Concat(Enumerable.Range(1, 200).Select(i => $"word{i} ")).Trim();

    private static Harness WithLongReview(string words)
    {
        var h = Started();
        Import(h, Csv($"Date,Name,Year,Letterboxd URI,Rating,Rewatch,Review,Tags,Watched Date\n2024-05-10,The Matrix,1999,https://boxd.it/r,4,,\"{words}\",,\n"));
        return h;
    }

    [Fact]
    public void NewStarsWithJellyMoldsCutKeepTheWholeWords()
    {
        using var h = WithLongReview(LongWords);
        var cut = LongWords[..LongWords.LastIndexOf(' ', 690)] + "…"; // at a space, as JellyMold cuts

        Rate(h, Harness.Film(), 6, Reviewed.AddDays(3), cut);

        var review = ReviewOf(h, Harness.Film().ItemId)!;
        Assert.Equal(6, review.Rating);
        Assert.Equal(Reviewed.AddDays(3).UtcDateTime, review.RatedAt);
        Assert.Equal(LongWords, review.Text);
    }

    [Fact]
    public void NewStarsFromABuildThatKeptTheFirst700KeepTheWholeWords()
    {
        using var h = WithLongReview(LongWords);

        Rate(h, Harness.Film(), 6, Reviewed.AddDays(3), LongWords[..Reviews.ShownTextCharacters]);

        Assert.Equal(LongWords, ReviewOf(h, Harness.Film().ItemId)!.Text);
    }

    [Fact]
    public void NewWordsThatAreTheStartOfTheOldOnesReplaceThem()
    {
        // Cut by the person, not by JellyMold: no ellipsis, and not JellyMold's 700.
        using var h = WithLongReview(LongWords);

        Rate(h, Harness.Film(), 6, Reviewed.AddDays(3), LongWords[..300].TrimEnd());

        Assert.Equal(LongWords[..300].TrimEnd(), ReviewOf(h, Harness.Film().ItemId)!.Text);
    }

    [Fact]
    public void AShortReviewIsNotKeptOverNewerWords()
    {
        // Under 700 characters, every device holds the whole of it: newer words, ellipsis or not, are the person's.
        var shortWords = LongWords[..500].TrimEnd();
        using var h = WithLongReview(shortWords);

        Rate(h, Harness.Film(), 6, Reviewed.AddDays(3), shortWords[..200].TrimEnd() + "…");

        Assert.Equal(shortWords[..200].TrimEnd() + "…", ReviewOf(h, Harness.Film().ItemId)!.Text);
    }

    [Fact]
    public void ARecognisedCutCopyIsOnlyTheStartOfTheSameWords()
    {
        Assert.True(Reviews.IsCutCopy("Hello there, world", "Hello there"));
        Assert.True(Reviews.IsCutCopy("Hello there, world", "Hello there…"));
        Assert.False(Reviews.IsCutCopy("Hello there, world", "Hello there, world"));
        Assert.False(Reviews.IsCutCopy("Hello there, world", "Goodbye"));
        Assert.False(Reviews.IsCutCopy("Hello", null));
        Assert.False(Reviews.IsCutCopy(null, "Hello"));
    }
}
