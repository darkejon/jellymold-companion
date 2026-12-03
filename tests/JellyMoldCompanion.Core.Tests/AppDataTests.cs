using JellyMoldCompanion.AppData;
using JellyMoldCompanion.Storage;

namespace JellyMoldCompanion.Tests;

/// <summary>Design §16: the app's own data on the server.</summary>
public class DocumentTests
{
    private static readonly string Jon = Documents.Owner(Harness.Jon.Id);

    private static T Write<T>(Harness h, Func<HistoryStore, T> work)
    {
        T result = default!;
        h.Store.InTransaction(() => result = work(h.Store));
        return result;
    }

    [Fact]
    public void AWriteNamesTheVersionItRead()
    {
        using var h = new Harness();
        var first = Write(h, s => Documents.Put(s, Jon, "settings", """{"theme":"dark"}""", 0, Harness.Jon.Id, Harness.Tuesday));
        Assert.True(first.Saved);
        Assert.Equal(1, first.Document!.Version);

        var second = Write(h, s => Documents.Put(s, Jon, "settings", """{"theme":"light"}""", 1, Harness.Jon.Id, Harness.Tuesday));
        Assert.Equal(2, second.Document!.Version);
        Assert.Equal("light", new AppDataQueries(h.Database).Get(Jon, "settings")!.Value!.Value.GetProperty("theme").GetString());
    }

    [Fact]
    public void AStaleWriteIsRefusedWithTheCurrentDocument()
    {
        using var h = new Harness();
        Write(h, s => Documents.Put(s, Jon, "settings", """{"a":1}""", 0, Harness.Jon.Id, Harness.Tuesday));
        Write(h, s => Documents.Put(s, Jon, "settings", """{"a":2}""", 1, Harness.Jon.Id, Harness.Tuesday)); // the iPad

        var phone = Write(h, s => Documents.Put(s, Jon, "settings", """{"a":3}""", 1, Harness.Jon.Id, Harness.Tuesday));
        Assert.False(phone.Saved);
        Assert.Equal(2, phone.Document!.Version);
        Assert.Equal(2, phone.Document.Value!.Value.GetProperty("a").GetInt32());
    }

    [Fact]
    public void CreatingWhatAlreadyExistsIsAClash()
    {
        using var h = new Harness();
        Write(h, s => Documents.Put(s, Jon, "k", "1", 0, Harness.Jon.Id, Harness.Tuesday));
        Assert.False(Write(h, s => Documents.Put(s, Jon, "k", "2", 0, Harness.Jon.Id, Harness.Tuesday)).Saved);
    }

    [Fact]
    public void ADeletionLeavesAMarkerOtherDevicesHear()
    {
        using var h = new Harness();
        var queries = new AppDataQueries(h.Database);
        Write(h, s => Documents.Put(s, Jon, "k", "1", 0, Harness.Jon.Id, Harness.Tuesday));
        var (_, token) = queries.Changes(Jon, 0, 100);

        Assert.True(Write(h, s => Documents.Delete(s, Jon, "k", 1, Harness.Jon.Id, Harness.Tuesday)).Saved);
        Assert.Null(queries.Get(Jon, "k"));
        var (changed, _) = queries.Changes(Jon, token, 100);
        Assert.True(Assert.Single(changed).Deleted);

        // And it can be made again, carrying on from the marker's version.
        Assert.True(Write(h, s => Documents.Put(s, Jon, "k", "2", 2, Harness.Jon.Id, Harness.Tuesday)).Saved);
    }

    [Fact]
    public void OnePersonsDocumentsAreNotAnothers()
    {
        using var h = new Harness();
        Write(h, s => Documents.Put(s, Jon, "settings", "1", 0, Harness.Jon.Id, Harness.Tuesday));
        Assert.Null(new AppDataQueries(h.Database).Get(Documents.Owner(Harness.Sam.Id), "settings"));
        Assert.Null(new AppDataQueries(h.Database).Get(Documents.Household, "settings"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("../escape")]
    [InlineData("-leading")]
    public void KeysAreKeptPlain(string key)
    {
        using var h = new Harness();
        Assert.Throws<AppDataException>(() => Write(h, s => Documents.Put(s, Jon, key, "1", 0, Harness.Jon.Id, Harness.Tuesday)));
    }

    [Fact]
    public void AValueMustBeJson()
    {
        using var h = new Harness();
        Assert.Throws<AppDataException>(() => Write(h, s => Documents.Put(s, Jon, "k", "{not json", 0, Harness.Jon.Id, Harness.Tuesday)));
    }

    [Fact]
    public void AListCanBeNarrowedByPrefix()
    {
        using var h = new Harness();
        foreach (var key in new[] { "quiz-round:a", "quiz-round:b", "chapters:a" })
        {
            Write(h, s => Documents.Put(s, Documents.Household, key, "{}", 0, Harness.Jon.Id, Harness.Tuesday));
        }

        Assert.Equal(2, new AppDataQueries(h.Database).List(Documents.Household, "quiz-round:").Count);
    }
}

public class QuizLeaderboardTests
{
    private static QuizScoreInput Score(string id, int score, Guid? series = null) => new()
    {
        ScoreId = id,
        SeriesId = series ?? Harness.Episode().SeriesId,
        SeriesName = "Deep Space Nine",
        Score = score,
        OutOf = 5,
        CompletedAt = Harness.Tuesday.UtcDateTime,
    };

    [Fact]
    public void PostingTheSameQuizTwiceCountsItOnce()
    {
        using var h = new Harness();
        var added = 0;
        h.Store.InTransaction(() =>
        {
            added += Quiz.Record(h.Store, Harness.Jon.Id, [Score("q1", 4)]);
            added += Quiz.Record(h.Store, Harness.Jon.Id, [Score("q1", 4)]);
        });
        Assert.Equal(1, added);
    }

    [Fact]
    public void OthersAppearOnlyOnceTheyChooseToShare()
    {
        using var h = new Harness();
        h.Store.InTransaction(() =>
        {
            h.Store.UpsertUser(Harness.Jon, Harness.Tuesday);
            h.Store.UpsertUser(Harness.Sam, Harness.Tuesday);
            Quiz.Record(h.Store, Harness.Jon.Id, [Score("j1", 3)]);
            Quiz.Record(h.Store, Harness.Sam.Id, [Score("s1", 5)]);
        });
        var queries = new AppDataQueries(h.Database);

        var before = queries.Leaderboard(Harness.Jon.Id, null, null);
        Assert.True(Assert.Single(before).IsYou);

        h.Store.InTransaction(() => Quiz.SetSharing(h.Store, Harness.Sam.Id, true, Harness.Tuesday));
        var after = queries.Leaderboard(Harness.Jon.Id, null, null);
        Assert.Equal(["sam", "jon"], after.Select(r => r.Name));
        Assert.Equal(1, after[0].Perfect);
    }

    [Fact]
    public void ALeaderboardCanBeForOneProgramme()
    {
        using var h = new Harness();
        var other = Guid.NewGuid();
        h.Store.InTransaction(() => Quiz.Record(h.Store, Harness.Jon.Id, [Score("a", 3), Score("b", 5, other)]));
        Assert.Equal(1, Assert.Single(new AppDataQueries(h.Database).Leaderboard(Harness.Jon.Id, other, null)).Quizzes);
    }

    [Fact]
    public void AnImplausibleResultIsRefused()
    {
        using var h = new Harness();
        Assert.Throws<AppDataException>(() => h.Store.InTransaction(() => Quiz.Record(h.Store, Harness.Jon.Id, [Score("x", 9)])));
    }
}

public class SegmentTests
{
    private static readonly Guid Item = Harness.Episode().ItemId;
    private static long? Runtime(Guid id) => id == Item ? TimeSpan.FromMinutes(44).Ticks : null;

    [Fact]
    public void ALearnedIntroIsKeptOnePerKind()
    {
        using var h = new Harness();
        h.Store.InTransaction(() =>
        {
            Segments.Put(h.Store, [new SegmentInput { ItemId = Item, Kind = "intro", StartSeconds = 60, EndSeconds = 120, Source = "learned" }], Runtime, Harness.Jon.Id, Harness.Tuesday);
            Segments.Put(h.Store, [new SegmentInput { ItemId = Item, Kind = "Intro", StartSeconds = 62, EndSeconds = 121 }], Runtime, Harness.Jon.Id, Harness.Tuesday);
        });

        var segment = Assert.Single(new AppDataQueries(h.Database).SegmentsFor(Item));
        Assert.Equal("Intro", segment.Kind);
        Assert.Equal(62, segment.StartSeconds, 3);
    }

    [Theory]
    [InlineData("Intro", 120, 60)]
    [InlineData("Intro", 0, 99999)]
    [InlineData("Credits", 0, 60)]
    public void ImplausibleSegmentsAreRefused(string kind, double start, double end)
    {
        using var h = new Harness();
        Assert.Throws<AppDataException>(() => h.Store.InTransaction(() =>
            Segments.Put(h.Store, [new SegmentInput { ItemId = Item, Kind = kind, StartSeconds = start, EndSeconds = end }], Runtime, Harness.Jon.Id, Harness.Tuesday)));
    }

    [Fact]
    public void AnItemNotInTheLibraryIsRefused()
    {
        using var h = new Harness();
        Assert.Throws<AppDataException>(() => h.Store.InTransaction(() =>
            Segments.Put(h.Store, [new SegmentInput { ItemId = Guid.NewGuid(), Kind = "Intro", StartSeconds = 0, EndSeconds = 30 }], Runtime, Harness.Jon.Id, Harness.Tuesday)));
    }
}

/// <summary>
/// Learned intros and credits that cannot be right (2026-12-02). <i>Yellowjackets</i> is chaptered every ten minutes;
/// JellyMold took S1E1's second chapter, 601–1202 s, for the title sequence and published it here. The rule matches the
/// app's own (its ChapterGridTests), whose cases these are.
/// </summary>
public class BadSegmentTests
{
    private static readonly Guid Grid = Guid.Parse("54c740ed000000000000000000000001");
    private static readonly Guid Shaped = Guid.Parse("54c740ed000000000000000000000002");
    private static readonly Guid Gone = Guid.Parse("54c740ed000000000000000000000003");

    /// <summary>Chapter starts from chapter lengths (the last one's included, as a file has it).</summary>
    private static IReadOnlyList<double> Starts(params double[] lengths)
    {
        var starts = new List<double>();
        var at = 0.0;
        foreach (var length in lengths)
        {
            starts.Add(at);
            at += length;
        }

        return starts;
    }

    /// <summary>Yellowjackets S1E1, as the phone logged it.</summary>
    private static readonly IReadOnlyList<double> TenMinuteGrid = Starts(602, 601, 604, 596, 601, 340);

    /// <summary>A show with a real title sequence: a cold open, 62 s of titles, then acts.</summary>
    private static readonly IReadOnlyList<double> RealChapters = Starts(45, 62, 610, 540, 700, 480);

    private static long? Runtime(Guid id) => id == Grid || id == Shaped ? TimeSpan.FromMinutes(56).Ticks : null;

    private static IReadOnlyList<double>? Chapters(Guid id) => id == Grid ? TenMinuteGrid : id == Shaped ? RealChapters : null;

    private static SegmentInput Learned(Guid item, string kind, double start, double end) =>
        new() { ItemId = item, Kind = kind, StartSeconds = start, EndSeconds = end, Source = "learned" };

    [Fact]
    public void AGridIsTheWholeFile()
    {
        Assert.False(SegmentRules.IsChapterGrid(Starts(60, 60, 2000)), "two chapters besides the last are not a pattern");
        Assert.True(SegmentRules.IsChapterGrid(Starts(300, 302, 298, 301, 120)));
        Assert.True(SegmentRules.IsChapterGrid(TenMinuteGrid), "Yellowjackets S1E1");
        Assert.True(SegmentRules.IsChapterGrid(Starts(95, 600, 600, 600, 600, 340)), "a cold open cut at its own mark");
        Assert.False(SegmentRules.IsChapterGrid(Starts(90, 600, 540, 700, 300)));
        Assert.False(SegmentRules.IsChapterGrid(Starts(300, 302, 120, 60, 40)), "two alike and a tail is not a pattern");
        Assert.False(SegmentRules.IsChapterGrid(RealChapters));
        Assert.False(SegmentRules.IsChapterGrid([]));
    }

    /// <summary>
    /// <i>Yellowjackets</i> S1E1–4 as JRDisk has them (2026-12-03): five ten-minute chapters, then the clock's remainder
    /// in two or three short ones. The first version of the rule passed them (five alike in seven); 0.13.0's cleanup
    /// removed their ten-minute intros only for being too long.
    /// </summary>
    [Theory]
    [InlineData(new[] { 0, 601.8, 1202.3, 1806.4, 2402.5, 3003.2, 3296.8, 3377.7 })]
    [InlineData(new[] { 0, 599.1, 1201.5, 1803.8, 2402.4, 3003.2, 3313.4, 3393.2 })]
    [InlineData(new[] { 0, 600.6, 1202.7, 1807, 2401.9, 3003.7, 3368.8, 3414.9 })]
    [InlineData(new[] { 0, 600.9, 1201.4, 1802.1, 2402.8, 3003.9, 3420.6, 3467.2 })]
    public void AGridWithATailIsAGrid(double[] starts) => Assert.True(SegmentRules.IsChapterGrid(starts));

    [Fact]
    public void OnTheRealFilesNeitherIntroNorCreditsIsBelieved()
    {
        IReadOnlyList<double> pilot = [0, 601.8, 1202.3, 1806.4, 2402.5, 3003.2, 3296.8, 3377.7];
        Assert.Equal("chapterGrid", SegmentRules.Fault("Intro", "learned", 601.8, 1202.3, pilot));
        Assert.Equal("chapterGrid", SegmentRules.Fault("Outro", "learned", 3296.8, 3377.7, pilot));
    }

    [Theory]
    [InlineData("Intro", "learned", 601, 1202, true, "chapterGrid")]
    [InlineData("Outro", "learned", 3004, 3344, true, "chapterGrid")]
    [InlineData("Intro", "Learned", 45, 107, true, "chapterGrid")]
    [InlineData("Intro", "learned", 45, 107, false, null)]
    [InlineData("Intro", "learned", 40, 340, false, "tooLong")]
    [InlineData("Intro", "learned", 40, 220, false, null)]
    [InlineData("Outro", "learned", 2500, 3344, false, null)]
    [InlineData("Recap", "learned", 0, 600, true, null)]
    [InlineData("Intro", "chapter", 601, 1202, true, null)]
    [InlineData("Intro", null, 601, 1202, true, null)]
    public void OnlyALearnedIntroOrCreditsIsJudged(string kind, string? source, double start, double end, bool grid, string? fault) =>
        Assert.Equal(fault, SegmentRules.Fault(kind, source, start, end, grid ? TenMinuteGrid : RealChapters));

    [Fact]
    public void WithTheChaptersUnknownOnlyTheLengthIsJudged()
    {
        Assert.Equal("tooLong", SegmentRules.Fault("Intro", "learned", 601, 1202, null));
        Assert.Null(SegmentRules.Fault("Outro", "learned", 3004, 3344, null));
    }

    [Fact]
    public void ABadLearnedSegmentRefusesOnlyItself()
    {
        using var h = new Harness();
        SegmentsOutcome outcome = null!;
        h.Store.InTransaction(() => outcome = Segments.Put(h.Store,
            [Learned(Grid, "Intro", 601, 1202), Learned(Grid, "Outro", 3004, 3344), Learned(Shaped, "Intro", 45, 107),
             Learned(Shaped, "Intro", 45, 107 + 200), new SegmentInput { ItemId = Grid, Kind = "Recap", StartSeconds = 0, EndSeconds = 40 }],
            Runtime, Harness.Jon.Id, Harness.Tuesday, Chapters));

        Assert.Equal(2, outcome.Saved);
        Assert.Equal(["Intro chapterGrid", "Outro chapterGrid", "Intro tooLong"], outcome.Refused.Select(r => $"{r.Kind} {r.Reason}"));
        var queries = new AppDataQueries(h.Database);
        Assert.Equal("Recap", Assert.Single(queries.SegmentsFor(Grid)).Kind);
        Assert.Equal(107, Assert.Single(queries.SegmentsFor(Shaped)).EndSeconds, 3);
    }

    [Fact]
    public void AMalformedSegmentStillRefusesTheBatch()
    {
        using var h = new Harness();
        Assert.Throws<AppDataException>(() => h.Store.InTransaction(() => Segments.Put(h.Store,
            [Learned(Shaped, "Intro", 45, 107), Learned(Shaped, "Outro", 900, 100)], Runtime, Harness.Jon.Id, Harness.Tuesday, Chapters)));
        Assert.Empty(new AppDataQueries(h.Database).SegmentsFor(Shaped));
    }

    /// <summary>What an app put here before the rule: kept as it came, as 0.12 did.</summary>
    private static void Seed(Harness h, Guid item, string kind, double start, double end, string? source) =>
        h.Store.InTransaction(() => h.Store.Execute(
            "INSERT INTO segments (item_id, kind, start_ticks, end_ticks, source, updated_by, updated_at) VALUES ($i, $k, $s, $e, $src, NULL, 0);",
            ("$i", item.ToString("N")), ("$k", kind), ("$s", TimeSpan.FromSeconds(start).Ticks), ("$e", TimeSpan.FromSeconds(end).Ticks), ("$src", source)));

    [Fact]
    public void TheCleanupRemovesTheBadOnesOnce()
    {
        using var h = new Harness();
        Seed(h, Grid, "Intro", 601, 1202, "learned");
        Seed(h, Grid, "Outro", 3004, 3344, "learned");
        Seed(h, Grid, "Recap", 0, 40, "learned");
        Seed(h, Shaped, "Intro", 45, 107, "learned");
        Seed(h, Shaped, "Outro", 2457, 2937, "learned");
        Seed(h, Gone, "Intro", 30, 400, "learned");
        Seed(h, Gone, "Outro", 2000, 2600, "learned");

        Assert.False(BadSegmentCleanup.Done(h.Database));
        Assert.Equal([Grid, Shaped, Gone], BadSegmentCleanup.Candidates(h.Database).Order());

        var chapters = new Dictionary<Guid, IReadOnlyList<double>?> { [Grid] = TenMinuteGrid, [Shaped] = RealChapters, [Gone] = null };
        IReadOnlyList<SegmentRefusal> removed = null!;
        h.Store.InTransaction(() => removed = BadSegmentCleanup.Run(h.Store, chapters, Harness.Tuesday));

        Assert.Equal(["Grid Intro chapterGrid", "Grid Outro chapterGrid", "Gone Intro tooLong"],
            removed.Select(r => $"{(r.ItemId == Grid ? "Grid" : "Gone")} {r.Kind} {r.Reason}"));
        Assert.Equal(601, removed[0].StartSeconds, 3);
        Assert.Equal(1202, removed[0].EndSeconds, 3);

        var queries = new AppDataQueries(h.Database);
        Assert.Equal("Recap", Assert.Single(queries.SegmentsFor(Grid)).Kind);
        Assert.Equal(2, queries.SegmentsFor(Shaped).Count);
        Assert.Equal("Outro", Assert.Single(queries.SegmentsFor(Gone)).Kind);
        Assert.True(BadSegmentCleanup.Done(h.Database));

        // Once: a bad one put back by hand afterwards is not the cleanup's to find.
        Seed(h, Grid, "Intro", 601, 1202, "learned");
        h.Store.InTransaction(() => removed = BadSegmentCleanup.Run(h.Store, chapters, Harness.Tuesday));
        Assert.Empty(removed);
        Assert.Equal(2, queries.SegmentsFor(Grid).Count);
    }

    [Fact]
    public void TheCleanupLeavesEverySegmentAnAppDidNotLearn()
    {
        using var h = new Harness();
        Seed(h, Grid, "Intro", 601, 1202, "chapter");
        Seed(h, Grid, "Outro", 3004, 3344, null);
        h.Store.InTransaction(() => Assert.Empty(BadSegmentCleanup.Run(h.Store,
            new Dictionary<Guid, IReadOnlyList<double>?> { [Grid] = TenMinuteGrid }, Harness.Tuesday)));
        Assert.Equal(2, new AppDataQueries(h.Database).SegmentsFor(Grid).Count);
    }
}
