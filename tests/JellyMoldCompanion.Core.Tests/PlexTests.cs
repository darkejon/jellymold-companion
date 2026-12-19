using System.Net;
using System.Text;
using JellyMoldCompanion.Import;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;

namespace JellyMoldCompanion.Tests;

/// <summary>Design §8.7: a household's history, brought over from a Plex server by its owner.</summary>
public class PlexTests
{
    private const string ServerId = "abc123machine";
    private const string Token = "plex-secret-token";
    private const string ServerToken = "server-secret-token";

    private static readonly CountingRules Rules = new();
    private static readonly LibraryIndex Library = new([Harness.Film(minutes: 136), Harness.Episode(minutes: 44)]);
    private static readonly RecordedUser Sam = new(Guid.Parse("55555555555555555555555555555555"), "Sam");
    private static readonly DateTimeOffset Install = Harness.Tuesday.AddDays(100);

    // — Reading Plex's answers —

    [Fact]
    public void ASignInCodeAndItsTokenAreRead()
    {
        var pin = PlexJson.Pin("""{"id":4242,"code":"x7k2p9","expiresIn":1800,"expiresAt":"2026-12-19T12:30:00Z","authToken":null}""");
        Assert.Equal(4242, pin!.Id);
        Assert.Equal("x7k2p9", pin.Code);
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 12, 30, 0, TimeSpan.Zero), pin.ExpiresAt);

        Assert.Null(PlexJson.PinState("""{"id":4242,"authToken":null}""").Token);
        Assert.Equal("t0ken", PlexJson.PinState("""{"id":4242,"authToken":"t0ken"}""").Token);
    }

    [Fact]
    public void OnlyServersAreListedAndOwnedOnesFirst()
    {
        var servers = PlexJson.Servers("""
            [
              {"name":"Phone","provides":"client,player","clientIdentifier":"p1","accessToken":"a","owned":true,"connections":[]},
              {"name":"Friend's","provides":"server","clientIdentifier":"f1","accessToken":"b","owned":false,
               "connections":[{"uri":"https://1-2-3-4.f1hash.plex.direct:32400","local":false,"relay":false}]},
              {"name":"Home","provides":"server","clientIdentifier":"abc123machine","accessToken":"c","owned":true,
               "connections":[
                 {"uri":"https://203-0-113-9.hash.plex.direct:32400","local":false,"relay":false},
                 {"uri":"https://138-199-1-1.hash.plex.direct:8443","local":false,"relay":true},
                 {"uri":"https://192-168-1-20.hash.plex.direct:32400","local":true,"relay":false}]}
            ]
            """);

        Assert.Equal(["Home", "Friend's"], servers.Select(s => s.Name));
        Assert.True(servers[0].Owned);
        Assert.Equal(
            ["https://192-168-1-20.hash.plex.direct:32400/", "http://192.168.1.20:32400/", "https://203-0-113-9.hash.plex.direct:32400/",
             "https://138-199-1-1.hash.plex.direct:8443/"],
            PlexJson.Addresses(servers[0]).Select(a => a.ToString()));
    }

    [Fact]
    public void AccountsAndAPageOfPlaysAreRead()
    {
        var accounts = PlexJson.Accounts("""{"MediaContainer":{"size":3,"Account":[{"id":0,"name":""},{"id":1,"name":"Jon"},{"id":22,"name":"Sam"}]}}""");
        Assert.Equal([0L, 1L, 22L], accounts.Select(a => a.Id));

        var (plays, entries, total) = PlexJson.History("""
            {"MediaContainer":{"size":3,"totalSize":1200,"offset":0,"Metadata":[
              {"historyKey":"/status/sessions/history/12","key":"/library/metadata/101","ratingKey":"101","type":"movie",
               "title":"The Matrix","originallyAvailableAt":"1999-03-31","viewedAt":1700000000,"accountID":1,"deviceID":3},
              {"historyKey":"/status/sessions/history/13","ratingKey":"205","type":"episode","title":"Episode",
               "grandparentTitle":"Deep Space Nine","grandparentKey":"/library/metadata/200","parentIndex":3,"index":7,
               "originallyAvailableAt":"1994-11-14","viewedAt":"1700003600","accountID":22},
              {"historyKey":"/status/sessions/history/14","type":"movie","title":"No account","viewedAt":1700007200}
            ]}}
            """);

        Assert.Equal(3, entries);
        Assert.Equal(1200, total);
        Assert.Equal(2, plays.Count);
        Assert.Equal("h12", plays[0].Key);
        Assert.Equal(1999, plays[0].Year);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), plays[0].ViewedAt);
        Assert.Equal(("200", 3, 7), (plays[1].ShowRatingKey, plays[1].Season, plays[1].Episode));
        Assert.Null(plays[1].Year);
    }

    [Fact]
    public void ProviderIdsComeFromPlexsGuidsAndFromAnOlderAgents()
    {
        var items = PlexJson.Items("""
            {"MediaContainer":{"Metadata":[
              {"ratingKey":"101","type":"movie","title":"The Matrix","year":1999,"guid":"plex://movie/5d776",
               "Guid":[{"id":"imdb://tt0133093"},{"id":"tmdb://603"},{"id":"tvdb://169"}]},
              {"ratingKey":"300","type":"movie","title":"Old Agent","year":2001,"guid":"com.plexapp.agents.imdb://tt0120737?lang=en"},
              {"ratingKey":"301","type":"episode","title":"Old Episode","grandparentRatingKey":"299","parentIndex":2,"index":5,
               "guid":"com.plexapp.agents.thetvdb://73244/2/5?lang=en"}
            ]}}
            """).ToDictionary(i => i.RatingKey);

        Assert.Equal(new Dictionary<string, string> { ["Imdb"] = "tt0133093", ["Tmdb"] = "603", ["Tvdb"] = "169" }, items["101"].Ids);
        Assert.Equal("tt0120737", items["300"].Ids["Imdb"]);
        Assert.Empty(items["301"].Ids);
        Assert.Equal("73244", items["301"].ShowIds["Tvdb"]);
    }

    // — Making the import —

    private static PlexPlay Play(string key, long account, string type, string? ratingKey, string title, DateTimeOffset? when = null,
        string? show = null, string? showKey = null, int? season = null, int? episode = null, int? year = null) =>
        new(key, account, when ?? Harness.Tuesday, type, ratingKey, title, show, showKey, season, episode, year);

    private static readonly IReadOnlyDictionary<string, PlexItem> Items = new Dictionary<string, PlexItem>
    {
        ["101"] = new("101", "movie", "The Matrix", 1999, new Dictionary<string, string> { ["Tmdb"] = "603" }, null, null, null,
            new Dictionary<string, string>()),
        ["205"] = new("205", "episode", "Episode", 1994, new Dictionary<string, string>(), "200", 3, 7, new Dictionary<string, string>()),
        ["200"] = new("200", "show", "Deep Space Nine", 1993, new Dictionary<string, string> { ["Tvdb"] = "73244" }, null, null, null,
            new Dictionary<string, string>()),
    };

    private static readonly PlexSource.Pair[] Pairs = [new(1, Harness.Jon.Id, Harness.Jon.Name), new(22, Sam.Id, Sam.Name)];

    [Fact]
    public void FilmsAndEpisodesAreMatchedByTheirIdsAndGoToWhoeverTheirAccountIsPairedWith()
    {
        var (rows, _) = PlexSource.Build(ServerId, "Home", [
            Play("h1", 1, "movie", "101", "The Matrix"),
            Play("h2", 22, "episode", "205", "Episode", show: "Deep Space Nine", showKey: "200", season: 3, episode: 7),
        ], Items, Pairs, Library, Rules);

        Assert.Equal([Harness.Film().ItemId, Harness.Episode().ItemId], rows.Select(r => r.Item.ItemId));
        Assert.Equal([Harness.Jon.Id, Sam.Id], rows.Select(r => r.UserId));
        Assert.All(rows, r => Assert.True(r.Matched && r.Completed && r.Estimated));
        Assert.Equal(["abc123machine:h1", "abc123machine:h2"], rows.Select(r => r.SourceKey));
        Assert.Equal(136 * 60, rows[0].CreditedSeconds);
    }

    [Fact]
    public void ATitleDeletedFromPlexIsMatchedByTitleAndYearOrKeptWithItsName()
    {
        var (rows, notes) = PlexSource.Build(ServerId, "Home", [
            // As Plex gives them: a deleted title's play has no key at all (measured on Plex Media Server 1.43, 2026-12-19).
            Play("h1", 1, "movie", null, "The Matrix", year: 1999),
            Play("h2", 1, "episode", null, "Gone Episode", show: "Firefly", season: 1, episode: 2),
        ], Items, Pairs, Library, Rules);

        Assert.True(rows[0].Matched);
        Assert.Equal(Harness.Film().ItemId, rows[0].Item.ItemId);
        Assert.False(rows[1].Matched);
        Assert.Equal(("Firefly", 1, 2), (rows[1].Item.SeriesName, rows[1].Item.SeasonNumber, rows[1].Item.EpisodeNumber));
        Assert.Contains(notes, n => n.StartsWith("2 titles no longer on the Plex server", StringComparison.Ordinal));
    }

    [Fact]
    public void AnEpisodeDeletedFromPlexIsFoundByItsShowsNameUnlessTwoShowsHereShareIt()
    {
        var play = Play("h1", 1, "episode", "998", "Episode", show: "Deep Space Nine", showKey: "997", season: 3, episode: 7);

        var (rows, _) = PlexSource.Build(ServerId, "Home", [play], Items, Pairs, Library, Rules);
        Assert.Equal(Harness.Episode().ItemId, Assert.Single(rows).Item.ItemId);

        var remake = Harness.Episode(id: Guid.Parse("ffffffffffffffffffffffffffffffff"), tvdbSeries: "999") with
        {
            SeriesId = Guid.Parse("99999999999999999999999999999999"),
        };
        var (twice, _) = PlexSource.Build(ServerId, "Home", [play], Items, Pairs,
            new LibraryIndex([Harness.Episode(), remake]), Rules);
        Assert.False(Assert.Single(twice).Matched);
    }

    [Fact]
    public void MusicAndAccountsWithNoOneHereAreLeftOutAndSaidSo()
    {
        var (rows, notes) = PlexSource.Build(ServerId, "Home", [
            Play("h1", 1, "movie", "101", "The Matrix"),
            Play("h2", 1, "track", "400", "A Song"),
            Play("h3", 1, "photo", "401", "A Photo"),
            Play("h4", 99, "movie", "101", "The Matrix"),
        ], Items, Pairs, Library, Rules);

        Assert.Single(rows);
        Assert.Contains("1 play by Plex accounts not paired with anyone here left out.", notes);
        Assert.Contains("Movies and TV only: 1 music play and 1 other play left out.", notes);
    }

    [Fact]
    public void AccountsArePairedByNameWhenExactlyOnePersonHasIt()
    {
        var people = new[] { Harness.Jon, new RecordedUser(Guid.NewGuid(), "Mary-Jane"), new RecordedUser(Guid.NewGuid(), "alex"),
            new RecordedUser(Guid.NewGuid(), "Alex") };
        var pairs = PlexSource.SuggestPairs(
            [new PlexAccount(1, "JON"), new PlexAccount(2, "mary jane"), new PlexAccount(3, "Alex"), new PlexAccount(4, "Kim")], people);

        Assert.Equal(Harness.Jon.Id, pairs[1].Id);
        Assert.Equal("Mary-Jane", pairs[2].Name);
        Assert.False(pairs.ContainsKey(3));
        Assert.False(pairs.ContainsKey(4));
    }

    [Fact]
    public void TheItemsAskedAboutAreThePlaysItemsAndTheirShows()
    {
        var keys = PlexSource.Keys([
            Play("h1", 1, "movie", "101", "The Matrix"),
            Play("h2", 1, "episode", "205", "Episode", showKey: "200"),
            Play("h3", 1, "episode", "206", "Episode 2", showKey: "200"),
            Play("h4", 1, "track", "400", "A Song"),
        ]);
        Assert.Equal(["101", "205", "200", "206"], keys);
    }

    // — Importing it —

    private static ImportReport Import(Harness h, IReadOnlyList<ImportCandidate> candidates, string source = ImportSources.Plex)
    {
        var preview = new ImportPreviewRequest(Install.AddDays(30)) { Source = source, Candidates = candidates };
        h.Recorder.Apply(preview);
        var commit = new ImportCommitRequest(Install.AddDays(30), Harness.Answer(preview.Done.Task).ImportId);
        h.Recorder.Apply(commit);
        return Harness.Answer(commit.Done.Task);
    }

    [Fact]
    public void PlexPlaysAfterRecordingBeganAreKeptUnlikeOtherImports()
    {
        using var h = new Harness();
        h.Store.InTransaction(() => h.Store.UpsertUser(Harness.Jon, Install));
        var after = Install.AddDays(3);

        var plex = Import(h, PlexSource.Build(ServerId, "Home", [Play("h1", 1, "movie", "101", "The Matrix", after)], Items, Pairs,
            Library, Rules).Candidates);
        Assert.Equal((1, 0), (plex.New, plex.AfterCutover));

        var trakt = TraktExportSource.Watched(Harness.Jon.Id, Harness.Jon.Name, Harness.Film(), true, "t1", after.AddDays(5), Rules);
        var other = Import(h, [trakt], ImportSources.TraktExport);
        Assert.Equal((0, 1), (other.New, other.AfterCutover));
    }

    [Fact]
    public void ImportingThePlexServerAgainAddsNothingAndAFileOfTheSameViewingGivesWay()
    {
        using var h = new Harness();
        h.Store.InTransaction(() => h.Store.UpsertUser(Harness.Jon, Install));
        var letterboxd = TraktExportSource.Watched(Harness.Jon.Id, Harness.Jon.Name, Harness.Film(), true, "lb", Harness.Tuesday.AddHours(2), Rules);
        Import(h, [letterboxd], ImportSources.Letterboxd);

        var plays = PlexSource.Build(ServerId, "Home", [Play("h1", 1, "movie", "101", "The Matrix")], Items, Pairs, Library, Rules).Candidates;
        var first = Import(h, plays);
        var again = Import(h, plays);

        Assert.Equal(1, first.Replaces);
        Assert.Equal(1, again.AlreadyImported);
        Assert.Equal(2, h.Viewings().Count);
        Assert.Equal(1, h.Scalar("SELECT COUNT(*) FROM viewings WHERE superseded_by IS NULL AND source = 'plex'"));
        Assert.Equal(0, h.Scalar("SELECT COUNT(*) FROM viewings WHERE superseded_by IS NULL AND source = 'letterboxd'"));
    }

    // — Talking to Plex —

    [Fact]
    public async Task AllPlaysAreReadAPageAtATimeAndNoTokenIsEverInAnAddress()
    {
        var plex = new FakePlex { Plays = 1203 };
        var client = new PlexClient(new HttpClient(plex), Identity);

        var plays = await client.History(new Uri("http://192.168.1.20:32400/"), ServerToken, CancellationToken.None);

        Assert.Equal(1203, plays.Count);
        Assert.Equal(3, plex.Requests.Count(r => r.Path.Contains("history", StringComparison.Ordinal)));
        Assert.All(plex.Requests, r => Assert.DoesNotContain("token", r.Path, StringComparison.OrdinalIgnoreCase));
        Assert.All(plex.Requests, r => Assert.Equal(ServerToken, r.Token));
    }

    [Fact]
    public async Task ADeletedItemInABatchDoesNotLoseTheRest()
    {
        var plex = new FakePlex { Missing = ["7"] };
        var client = new PlexClient(new HttpClient(plex), Identity);

        var items = await client.Items(new Uri("http://192.168.1.20:32400/"), ServerToken,
            Enumerable.Range(1, 60).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)), CancellationToken.None);

        Assert.Equal(59, items.Count);
        Assert.False(items.ContainsKey("7"));
    }

    [Fact]
    public async Task TheServersOwnAddressIsUsedWhenItsPlexDirectNameDoesNotAnswer()
    {
        var plex = new FakePlex { Unreachable = ["192-168-1-20.hash.plex.direct"] };
        var client = new PlexClient(new HttpClient(plex), Identity);
        var server = new PlexServer(ServerId, "Home", true, ServerToken, [
            new PlexConnection(new Uri("https://192-168-1-20.hash.plex.direct:32400"), true, false),
            new PlexConnection(new Uri("https://203-0-113-9.hash.plex.direct:32400"), false, false),
        ]);

        var (address, tried) = await client.Reach(server, CancellationToken.None);

        Assert.Equal("http://192.168.1.20:32400/", address!.ToString());
        Assert.Equal(2, tried.Count);
    }

    [Fact]
    public async Task ASignInCodeThatHasGoneSaysSo()
    {
        var plex = new FakePlex();
        var client = new PlexClient(new HttpClient(plex), Identity);
        var pin = await client.CreatePin(CancellationToken.None);
        Assert.Contains("code=" + pin.Code, client.SignInPage(pin), StringComparison.Ordinal);
        Assert.Contains("clientID=jmc-test-id", client.SignInPage(pin), StringComparison.Ordinal);

        Assert.Equal(new PlexPinState(null, false), await client.CheckPin(pin, CancellationToken.None));
        plex.PinUsed = true;
        Assert.Equal(Token, (await client.CheckPin(pin, CancellationToken.None)).Token);
        plex.PinGone = true;
        Assert.True((await client.CheckPin(pin, CancellationToken.None)).Expired);
    }

    private static readonly PlexIdentity Identity = new("jmc-test-id", "JellyMold Companion", "0.21.0", "Mac-mini");

    /// <summary>plex.tv and one Plex Media Server, as far as the import needs them.</summary>
    private sealed class FakePlex : HttpMessageHandler
    {
        public List<(string Path, string? Token)> Requests { get; } = [];

        public int Plays { get; set; }

        public HashSet<string> Missing { get; init; } = [];

        public HashSet<string> Unreachable { get; init; } = [];

        public bool PinUsed { get; set; }

        public bool PinGone { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var token = request.Headers.TryGetValues("X-Plex-Token", out var t) ? t.Single() : null;
            Requests.Add((uri.PathAndQuery, token));
            if (Unreachable.Contains(uri.Host))
            {
                throw new HttpRequestException("No route to " + uri);
            }

            var path = uri.AbsolutePath;
            if (path == "/api/v2/pins" && request.Method == HttpMethod.Post)
            {
                return Json("""{"id":77,"code":"c0de","expiresIn":1800}""");
            }

            if (path == "/api/v2/pins/77")
            {
                return PinGone ? Answer(HttpStatusCode.NotFound, "{}") : Json(PinUsed ? $$"""{"id":77,"authToken":"{{Token}}"}""" : """{"id":77,"authToken":null}""");
            }

            if (path == "/identity")
            {
                return Json("""{"MediaContainer":{"machineIdentifier":""" + "\"" + ServerId + "\"}}");
            }

            if (path == "/status/sessions/history/all")
            {
                var start = int.Parse(request.Headers.GetValues("X-Plex-Container-Start").Single(), System.Globalization.CultureInfo.InvariantCulture);
                var size = int.Parse(request.Headers.GetValues("X-Plex-Container-Size").Single(), System.Globalization.CultureInfo.InvariantCulture);
                var page = Enumerable.Range(start, Math.Max(0, Math.Min(size, Plays - start)))
                    .Select(i => $$"""{"historyKey":"/status/sessions/history/{{i}}","ratingKey":"101","type":"movie","title":"The Matrix","viewedAt":{{1600000000 + i}},"accountID":1}""");
                return Json($$"""{"MediaContainer":{"size":{{page.Count()}},"totalSize":{{Plays}},"Metadata":[{{string.Join(",", page)}}]""" + "}}");
            }

            if (path.StartsWith("/library/metadata/", StringComparison.Ordinal))
            {
                var keys = path["/library/metadata/".Length..].Split(',');
                if (keys.Any(Missing.Contains))
                {
                    return Answer(HttpStatusCode.NotFound, "{}");
                }

                var items = keys.Select(k => $$"""{"ratingKey":"{{k}}","type":"movie","title":"Film {{k}}","year":2000,"Guid":[{"id":"tmdb://{{k}}"}]}""");
                return Json($$"""{"MediaContainer":{"Metadata":[{{string.Join(",", items)}}]""" + "}}");
            }

            return Answer(HttpStatusCode.NotFound, "{}");
        }

        private static Task<HttpResponseMessage> Json(string body) => Answer(HttpStatusCode.OK, body);

        private static Task<HttpResponseMessage> Answer(HttpStatusCode status, string body) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
