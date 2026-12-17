using JellyMoldCompanion.AppData;
using JellyMoldCompanion.Elsewhere;
using JellyMoldCompanion.Import;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;
using JellyMoldCompanion.Storage;

namespace JellyMoldCompanion.Tests;

/// <summary>
/// Design §19, decision 5: when Jellyfin deletes an account, the person's history is kept, marked deleted, unless the
/// server's admin has chosen to remove it. Then nothing of the person is left behind, and nobody else loses anything.
/// </summary>
public class DeletedAccountTests
{
    private static readonly DateTimeOffset Evening = Harness.Tuesday;
    private static readonly DateTimeOffset Later = Harness.Tuesday.AddDays(2);
    private static readonly DateTimeOffset LastMonth = Harness.Tuesday.AddDays(-30);
    private static readonly RecordingScope Removes = RecordingScope.Everything with { RemovesDeletedAccounts = true };
    private static readonly Guid Fenwick = Guid.Parse("f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0");

    /// <summary>A film only Jon's import named, and one Sam's import named too.</summary>
    private static readonly MediaSnapshot OnlyJons = Unmatched.Film("Jon's Obscure Film", 1971, new Dictionary<string, string> { ["Tmdb"] = "111" });
    private static readonly MediaSnapshot BothImported = Unmatched.Film("A Film They Both Imported", 1984, new Dictionary<string, string> { ["Tmdb"] = "222" });

    private static readonly MediaSnapshot Film = Harness.Film();
    private static readonly MediaSnapshot Episode = Harness.Episode();

    private static void Watch(Harness h, RecordedUser who, MediaSnapshot item, DateTimeOffset at, string session)
    {
        var runtime = item.Runtime!.Value.TotalSeconds;
        h.Recorder.Apply(h.Report(ReportKind.Start, item, at, 0, session: session, users: who));
        for (var position = 60.0; position <= runtime; position += 60)
        {
            h.Recorder.Apply(h.Report(ReportKind.Progress, item, at.AddSeconds(position), position, session: session, users: who));
        }

        h.Recorder.Apply(h.Report(ReportKind.Stop, item, at.AddSeconds(runtime), runtime, session: session, users: who));
    }

    private static ImportCandidate Watched(RecordedUser who, MediaSnapshot item, string key, bool matched = false) => new()
    {
        UserId = who.Id,
        UserName = who.Name,
        Item = item,
        Matched = matched,
        SourceKey = key,
        Completed = true,
        StartedAt = LastMonth,
        LastActivityAt = LastMonth,
        CompletedAt = LastMonth,
        Estimated = true,
    };

    private static ImportReport Preview(Harness h, string source, RecordedUser? who, params ImportCandidate[] candidates)
    {
        var request = new ImportPreviewRequest(Evening.AddHours(3)) { Source = source, UserId = who?.Id, UserName = who?.Name, Candidates = candidates };
        h.Recorder.Apply(request);
        return Harness.Answer(request.Done.Task);
    }

    private static ImportReport Commit(Harness h, Guid importId)
    {
        var request = new ImportCommitRequest(Evening.AddHours(3), importId);
        h.Recorder.Apply(request);
        return Harness.Answer(request.Done.Task);
    }

    private static TitleInput Elsewhere(string name, string tmdb) => new()
    {
        Id = Guid.NewGuid(),
        Type = "Movie",
        Name = name,
        ProductionYear = 1999,
        RuntimeSeconds = 6000,
        ProviderIds = new Dictionary<string, string> { ["Tmdb"] = tmdb },
    };

    /// <summary>
    /// Jon and Sam each use everything the plugin keeps: plays, a watched tick, imports, ratings, history from another
    /// server, quiz scores, the app's documents. Jon also sends things kept for everyone: a skip segment, a black-bar
    /// report and a household document. A Playback Reporting import of them both waits, previewed but not committed.
    /// </summary>
    private static Guid Household(Harness h)
    {
        Watch(h, Harness.Jon, Film, Evening, "phone");
        Watch(h, Harness.Sam, Film, Evening, "tv");
        h.Marked(Episode, Evening.AddHours(2), played: true);

        Commit(h, Preview(h, ImportSources.Csv, Harness.Jon, Watched(Harness.Jon, OnlyJons, "jon-1"), Watched(Harness.Jon, BothImported, "jon-2")).ImportId);
        Commit(h, Preview(h, ImportSources.Csv, Harness.Sam, Watched(Harness.Sam, BothImported, "sam-1")).ImportId);
        var waiting = Preview(h, ImportSources.PlaybackReporting, null,
            Watched(Harness.Jon, Episode, "pr-jon", matched: true), Watched(Harness.Sam, Episode, "pr-sam", matched: true)).ImportId;

        h.Store.InTransaction(() =>
        {
            foreach (var who in new[] { Harness.Jon, Harness.Sam })
            {
                Reviews.Put(h.Store, who.Id, Film.ItemId, Film, new ReviewInput { Rating = 8, Text = "Good.", RatedAt = Evening }, Evening);
                Reviews.PutTitle(h.Store, who.Id, new TitleReviewInput { Item = Elsewhere($"Seen elsewhere by {who.Name}", who == Harness.Jon ? "333" : "334"), Rating = 6, RatedAt = Evening }, null, Evening);
                Quiz.Record(h.Store, who.Id, [new QuizScoreInput { ScoreId = "q-" + who.Name, SeriesId = Episode.SeriesId, SeriesName = "Deep Space Nine", Score = 4, OutOf = 5, CompletedAt = Evening.UtcDateTime }]);
                Quiz.SetSharing(h.Store, who.Id, true, Evening);
                Documents.Put(h.Store, Documents.Owner(who.Id), "settings", """{"theme":"dark"}""", 0, who.Id, Evening);
            }

            h.Store.NoteOtherServer(Fenwick, "Fenwick", Evening);
            OtherServerHistory.Save(h.Store, Harness.Jon.Id, Fenwick, "Fenwick", new OtherServerEntry
            {
                Id = "fen-1",
                Item = Elsewhere("Watched at Fenwick's", "444"),
                Kind = "Played",
                Status = "Completed",
                StartedAt = LastMonth.AddHours(-2),
                LastActivityAt = LastMonth,
                CompletedAt = LastMonth,
                FurthestSeconds = 6000,
                ActualSeconds = 6000,
                CreditedSeconds = 6000,
            }, null, RecordingScope.Everything, Evening);

            Documents.Put(h.Store, Documents.Household, "chapters", """{"names":[]}""", 0, Harness.Jon.Id, Evening);
            Segments.Put(h.Store, [new SegmentInput { ItemId = Episode.ItemId, Kind = "Intro", StartSeconds = 60, EndSeconds = 120, Source = "learned" }],
                _ => Episode.RuntimeTicks, Harness.Jon.Id, Evening);
            h.Store.Execute("""
                INSERT INTO picture_crops (media_source_id, source, item_id, outcome, width, height, bar_top, bar_bottom, bar_left, bar_right,
                    samples, method, reported_by, measured_at)
                VALUES ($source, 'app', $item, 'measured', 1920, 1080, 140, 140, 0, 0, 0, 1, $by, 0);
                """, ("$source", Film.ItemId.ToString("N")), ("$item", Film.ItemId.ToString("N")), ("$by", Harness.Jon.Id.ToString("N")));
        });

        return waiting;
    }

    /// <summary>Every table and column where the person's id still appears, in either of the ways it is written.</summary>
    private static List<string> Traces(Harness h, Guid userId)
    {
        var forms = new[] { userId.ToString("N"), userId.ToString("D") };
        var found = new List<string>();
        using var connection = h.Database.Open(readOnly: true);
        var tables = new List<string>();
        using (var list = connection.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
        }

        foreach (var table in tables)
        {
            using var rows = connection.CreateCommand();
            rows.CommandText = $"SELECT * FROM \"{table}\";";
            using var reader = rows.ExecuteReader();
            while (reader.Read())
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    if (!reader.IsDBNull(i) && reader.GetValue(i) is string text && forms.Any(f => text.Contains(f, StringComparison.OrdinalIgnoreCase)))
                    {
                        found.Add($"{table}.{reader.GetName(i)}");
                    }
                }
            }
        }

        return found.Distinct().ToList();
    }

    private static long Count(Harness h, string sql) => h.Scalar(sql);

    [Fact]
    public void ByDefaultADeletedAccountsHistoryIsKeptMarkedDeleted()
    {
        using var h = new Harness();
        Household(h);
        var viewings = h.Viewings().Count;

        h.Recorder.Apply(new JellyfinUserDeleted(Later, Harness.Jon.Id));

        Assert.Equal(viewings, h.Viewings().Count);
        Assert.Equal(1, Count(h, $"SELECT COUNT(*) FROM users WHERE user_id = '{Harness.Jon.Id:N}' AND deleted_at IS NOT NULL"));
        Assert.Contains("user-deleted", h.EventKinds());
    }

    [Fact]
    public void WithRemovalOnNothingOfThePersonIsLeft()
    {
        using var h = new Harness(scope: Removes);
        Household(h);
        Assert.NotEmpty(Traces(h, Harness.Jon.Id));

        h.Recorder.Apply(new JellyfinUserDeleted(Later, Harness.Jon.Id));

        Assert.Empty(Traces(h, Harness.Jon.Id));
        Assert.Equal(0, Count(h, $"SELECT COUNT(*) FROM users WHERE user_id = '{Harness.Jon.Id:N}'"));
        Assert.Equal(0, Count(h, "SELECT COUNT(*) FROM progress_samples WHERE session_id NOT IN (SELECT session_id FROM sessions)"));
        Assert.Equal(1, Count(h, "SELECT COUNT(*) FROM events WHERE kind = 'user-removed' AND user_id IS NULL"));
    }

    [Fact]
    public void EveryoneElseKeepsEverything()
    {
        using var h = new Harness(scope: Removes);
        Household(h);
        var sams = Traces(h, Harness.Sam.Id);
        var samsViewings = h.Viewings(Harness.Sam);
        var samsSessions = h.Sessions(Harness.Sam).Count;
        var samsSamples = Count(h, $"SELECT COUNT(*) FROM progress_samples WHERE session_id IN (SELECT session_id FROM sessions WHERE user_id = '{Harness.Sam.Id:N}')");

        h.Recorder.Apply(new JellyfinUserDeleted(Later, Harness.Jon.Id));

        Assert.Equal(sams, Traces(h, Harness.Sam.Id));
        Assert.Equal(samsViewings, h.Viewings(Harness.Sam));
        Assert.Equal(samsSessions, h.Sessions(Harness.Sam).Count);
        Assert.Equal(samsSamples, Count(h, $"SELECT COUNT(*) FROM progress_samples WHERE session_id IN (SELECT session_id FROM sessions WHERE user_id = '{Harness.Sam.Id:N}')"));
        Assert.Equal(2, Count(h, $"SELECT COUNT(*) FROM reviews WHERE user_id = '{Harness.Sam.Id:N}'"));
        Assert.Equal(1, Count(h, $"SELECT COUNT(*) FROM quiz_scores WHERE user_id = '{Harness.Sam.Id:N}'"));
        Assert.Equal(1, Count(h, $"SELECT COUNT(*) FROM documents WHERE owner = '{Harness.Sam.Id:N}'"));
    }

    [Fact]
    public void WhatWasSentForEveryoneStaysWithoutTheirName()
    {
        using var h = new Harness(scope: Removes);
        Household(h);

        h.Recorder.Apply(new JellyfinUserDeleted(Later, Harness.Jon.Id));

        Assert.Equal(1, Count(h, "SELECT COUNT(*) FROM segments WHERE updated_by IS NULL"));
        Assert.Equal(1, Count(h, "SELECT COUNT(*) FROM picture_crops WHERE reported_by IS NULL"));
        Assert.Equal(1, Count(h, "SELECT COUNT(*) FROM documents WHERE owner = '*' AND updated_by IS NULL"));
    }

    [Fact]
    public void TitlesOnlyTheirHistoryNamedGoAndTheRestStay()
    {
        using var h = new Harness(scope: Removes);
        Household(h);
        string Title(MediaSnapshot item) => $"SELECT COUNT(*) FROM media WHERE item_id = '{item.ItemId:N}'";
        Assert.Equal(1, Count(h, Title(OnlyJons)));
        Assert.Equal(0, Count(h, $"SELECT COUNT(*) FROM viewings WHERE item_id = '{Episode.ItemId:N}' AND user_id <> '{Harness.Jon.Id:N}'"));

        h.Recorder.Apply(new JellyfinUserDeleted(Later, Harness.Jon.Id));

        Assert.Equal(0, Count(h, Title(OnlyJons)));
        Assert.Equal(0, Count(h, $"SELECT COUNT(*) FROM media_keys WHERE item_id = '{OnlyJons.ItemId:N}'"));
        Assert.Equal(1, Count(h, Title(BothImported)));
        Assert.Equal(1, Count(h, Title(Film)));
        Assert.Equal(1, Count(h, Title(Episode))); // in the library, and only Jon had watched it
        Assert.Equal(1, Count(h, "SELECT COUNT(*) FROM media WHERE name = 'Seen elsewhere by sam'"));
        Assert.Equal(0, Count(h, "SELECT COUNT(*) FROM media WHERE name IN ('Seen elsewhere by jon', 'Watched at Fenwick''s')"));
        Assert.Equal(0, Count(h, "SELECT COUNT(*) FROM other_servers"));
    }

    [Fact]
    public void AnImportForEveryoneCommittedLaterCannotBringThemBack()
    {
        using var h = new Harness(scope: Removes);
        var waiting = Household(h);

        h.Recorder.Apply(new JellyfinUserDeleted(Later, Harness.Jon.Id));
        var committed = Commit(h, waiting);

        Assert.Equal(1, committed.New);
        Assert.Empty(Traces(h, Harness.Jon.Id));
        Assert.Contains(h.Viewings(Harness.Sam), v => v.ItemId == Episode.ItemId.ToString("N"));
    }

    [Fact]
    public void TurningItOnRemovesAccountsAlreadyDeleted()
    {
        using var h = new Harness();
        Household(h);
        h.Recorder.Apply(new JellyfinUserDeleted(Later, Harness.Jon.Id));

        h.Recorder.Apply(new RemoveDeletedAccounts(Later.AddDays(1)));
        Assert.NotEmpty(Traces(h, Harness.Jon.Id));

        h.Scope = Removes;
        h.Recorder.Apply(new RemoveDeletedAccounts(Later.AddDays(1)));
        Assert.Empty(Traces(h, Harness.Jon.Id));
        Assert.NotEmpty(h.Viewings(Harness.Sam));
    }

    [Fact]
    public void APlayOpenWhenTheAccountGoesIsDroppedWithIt()
    {
        using var h = new Harness(scope: Removes);
        h.Start(Film, Evening, 0);
        h.Progress(Film, Evening.AddMinutes(1), 60);

        h.Recorder.Apply(new JellyfinUserDeleted(Evening.AddMinutes(2), Harness.Jon.Id));
        h.Recorder.Apply(new SweepTick(Evening.AddHours(2)));

        Assert.Empty(Traces(h, Harness.Jon.Id));
        Assert.Equal(0, h.Recorder.OpenSessionCount);
    }
}
