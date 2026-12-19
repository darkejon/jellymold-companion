using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;

namespace JellyMoldCompanion.Import;

/// <summary>One play in a Plex server's history (§8.7): who, what and when. Plex keeps no seconds.</summary>
/// <param name="Key">The server's own id for the play (from <c>historyKey</c>), for importing twice adding nothing.</param>
/// <param name="RatingKey">The item's key on the server; null, or naming nothing, once the item has been deleted there.</param>
/// <param name="ShowRatingKey">An episode's show's key on the server.</param>
public sealed record PlexPlay(string Key, long AccountId, DateTimeOffset ViewedAt, string Type, string? RatingKey, string? Title,
    string? ShowTitle, string? ShowRatingKey, int? Season, int? Episode, int? Year);

/// <summary>An item as the Plex server describes it now, with the provider ids it knows it by.</summary>
/// <param name="ShowIds">An episode's show's ids, where an older agent's <c>guid</c> names them; otherwise read from the show itself.</param>
public sealed record PlexItem(string RatingKey, string Type, string? Title, int? Year, IReadOnlyDictionary<string, string> Ids,
    string? ShowRatingKey, int? Season, int? Episode, IReadOnlyDictionary<string, string> ShowIds);

/// <summary>An account on a Plex server: its owner, someone it is shared with, or a managed profile.</summary>
public sealed record PlexAccount(long Id, string Name);

/// <summary>A Plex Media Server an account can reach, as plex.tv lists it.</summary>
/// <param name="Id">The server's machine identifier.</param>
/// <param name="Token">The token for this server, from plex.tv. Never written down, logged or returned.</param>
public sealed record PlexServer(string Id, string Name, bool Owned, string Token, IReadOnlyList<PlexConnection> Connections);

public sealed record PlexConnection(Uri Uri, bool Local, bool Relay);

/// <summary>A sign-in code from plex.tv, for Plex's sign-in page.</summary>
public sealed record PlexPin(long Id, string Code, DateTimeOffset ExpiresAt);

/// <summary>Where a sign-in code stands: used (with the token Plex gave for it), still waiting, or gone.</summary>
public sealed record PlexPinState(string? Token, bool Expired);

/// <summary>Who the plugin is to Plex: a name of its own, and an id it keeps, under which Plex lists it as a device.</summary>
public sealed record PlexIdentity(string ClientId, string Product, string Version, string DeviceName);

/// <summary>
/// Plex's API, for the calls a household's import makes (§8.7): signing in through plex.tv's sign-in codes, listing the
/// account's servers, and reading a server's accounts, plays and items.
///
/// <b>Tokens go in a header, never in an address</b>, so no address this class uses contains one, and none is ever put
/// in a message. The HttpClient given here must be one of the plugin's own, never Jellyfin's factory client, whose
/// handlers log what they send.
/// </summary>
public sealed class PlexClient(HttpClient http, PlexIdentity identity)
{
    public static readonly Uri PlexTv = new("https://plex.tv/");

    /// <summary>Plays read in one request. Plex's own apps ask for fewer; the server answers this many happily.</summary>
    internal const int HistoryPage = 500;

    /// <summary>Items asked about in one request, their keys joined in its address.</summary>
    internal const int ItemBatch = 50;

    /// <summary>The most plays read from one server: a household's decade, many times over.</summary>
    internal const int MostPlays = 500_000;

    /// <summary>How long a server's address is given to answer before the next is tried.</summary>
    private static readonly TimeSpan ReachWait = TimeSpan.FromSeconds(5);

    // — plex.tv: signing in —

    /// <summary>A new sign-in code. Plex's sign-in page, opened with it, lets the person sign in and allow the plugin.</summary>
    public async Task<PlexPin> CreatePin(CancellationToken token)
    {
        using var request = Request(HttpMethod.Post, new Uri(PlexTv, "api/v2/pins?strong=true"), null);
        var text = await Send(request, "plex.tv", token).ConfigureAwait(false);
        return PlexJson.Pin(text) ?? throw new ImportException("plex.tv did not give a sign-in code.");
    }

    /// <summary>Plex's sign-in page for a code: the person signs in there, and allows the plugin.</summary>
    public string SignInPage(PlexPin pin) =>
        "https://app.plex.tv/auth#?" + string.Join("&",
            "clientID=" + Uri.EscapeDataString(identity.ClientId),
            "code=" + Uri.EscapeDataString(pin.Code),
            "context%5Bdevice%5D%5Bproduct%5D=" + Uri.EscapeDataString(identity.Product));

    /// <summary>Whether a code has been used yet, and the token Plex gave for it if so.</summary>
    public async Task<PlexPinState> CheckPin(PlexPin pin, CancellationToken token)
    {
        using var request = Request(HttpMethod.Get,
            new Uri(PlexTv, string.Create(CultureInfo.InvariantCulture, $"api/v2/pins/{pin.Id}?code={Uri.EscapeDataString(pin.Code)}")), null);
        using var response = await Exchange(request, "plex.tv", token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new PlexPinState(null, true);
        }

        var text = await Read(response, "plex.tv", token).ConfigureAwait(false);
        var state = PlexJson.PinState(text);
        return state.Token is null && pin.ExpiresAt <= DateTimeOffset.UtcNow ? new PlexPinState(null, true) : state;
    }

    /// <summary>Ends a token at Plex, so the plugin is no longer one of the account's devices. Best effort.</summary>
    public async Task SignOut(string plexToken, CancellationToken token)
    {
        try
        {
            using var request = Request(HttpMethod.Delete, new Uri(PlexTv, "api/v2/users/signout"), plexToken);
            using var response = await Exchange(request, "plex.tv", token).ConfigureAwait(false);
        }
        catch (ImportException)
        {
            // Forgotten here either way.
        }
    }

    // — plex.tv: the account's servers —

    /// <summary>The Plex Media Servers the account can reach, owned ones first.</summary>
    public async Task<IReadOnlyList<PlexServer>> Servers(string plexToken, CancellationToken token)
    {
        using var request = Request(HttpMethod.Get, new Uri(PlexTv, "api/v2/resources?includeHttps=1&includeRelay=1&includeIPv6=1"), plexToken);
        var text = await Send(request, "plex.tv", token).ConfigureAwait(false);
        return PlexJson.Servers(text);
    }

    /// <summary>
    /// The first of a server's addresses that answers as that server from here: its local ones first, each also as plain
    /// http on its own address (a router that refuses plex.direct's names still lets that through), then its remote
    /// ones, then Plex's relay. Null, with the addresses tried, when none does.
    /// </summary>
    public async Task<(Uri? Address, IReadOnlyList<string> Tried)> Reach(PlexServer server, CancellationToken token)
    {
        var tried = new List<string>();
        foreach (var address in PlexJson.Addresses(server))
        {
            tried.Add(address.GetLeftPart(UriPartial.Authority));
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(ReachWait);
            try
            {
                using var request = Request(HttpMethod.Get, new Uri(address, "identity"), server.Token);
                var text = await Send(request, server.Name, wait.Token).ConfigureAwait(false);
                if (string.Equals(PlexJson.MachineIdentifier(text), server.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return (address, tried);
                }
            }
            catch (Exception e) when (e is ImportException or OperationCanceledException && !token.IsCancellationRequested)
            {
                // The next address.
            }
        }

        return (null, tried);
    }

    // — A Plex Media Server —

    /// <summary>The accounts the server knows: its owner, the people it is shared with, managed profiles.</summary>
    public async Task<IReadOnlyList<PlexAccount>> Accounts(Uri server, string serverToken, CancellationToken token)
    {
        using var request = Request(HttpMethod.Get, new Uri(server, "accounts"), serverToken);
        return PlexJson.Accounts(await Send(request, "the Plex server", token).ConfigureAwait(false));
    }

    /// <summary>Every play the server has kept, oldest first, a page at a time. With an owner's token, everyone's.</summary>
    public async Task<IReadOnlyList<PlexPlay>> History(Uri server, string serverToken, CancellationToken token)
    {
        var plays = new List<PlexPlay>();
        var start = 0;
        while (plays.Count < MostPlays)
        {
            using var request = Request(HttpMethod.Get, new Uri(server, "status/sessions/history/all?sort=viewedAt:asc"), serverToken);
            request.Headers.Add("X-Plex-Container-Start", start.ToString(CultureInfo.InvariantCulture));
            request.Headers.Add("X-Plex-Container-Size", HistoryPage.ToString(CultureInfo.InvariantCulture));
            var (page, entries, total) = PlexJson.History(await Send(request, "the Plex server", token).ConfigureAwait(false));
            plays.AddRange(page);
            start += entries;
            if (entries == 0 || (total is { } all && start >= all) || (total is null && entries < HistoryPage))
            {
                break;
            }
        }

        return plays;
    }

    /// <summary>
    /// The items with these keys, as the server describes them now, with their provider ids; a key naming nothing (an
    /// item since deleted) is left out. Asked about <see cref="ItemBatch"/> at a time; a batch the server refuses is asked
    /// about again in halves, so one deleted item does not lose the rest.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, PlexItem>> Items(Uri server, string serverToken, IEnumerable<string> ratingKeys,
        CancellationToken token)
    {
        var found = new Dictionary<string, PlexItem>();
        var keys = ratingKeys.Where(k => PlexJson.IsKey(k)).Distinct().ToList();
        for (var i = 0; i < keys.Count; i += ItemBatch)
        {
            await Batch(keys.GetRange(i, Math.Min(ItemBatch, keys.Count - i))).ConfigureAwait(false);
        }

        return found;

        async Task Batch(List<string> batch)
        {
            using var request = Request(HttpMethod.Get,
                new Uri(server, "library/metadata/" + string.Join(",", batch) + "?includeGuids=1"), serverToken);
            using var response = await Exchange(request, "the Plex server", token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                if (batch.Count > 1)
                {
                    var half = batch.Count / 2;
                    await Batch(batch.GetRange(0, half)).ConfigureAwait(false);
                    await Batch(batch.GetRange(half, batch.Count - half)).ConfigureAwait(false);
                }

                return;
            }

            foreach (var item in PlexJson.Items(await Read(response, "the Plex server", token).ConfigureAwait(false)))
            {
                found[item.RatingKey] = item;
            }
        }
    }

    // — Requests —

    private HttpRequestMessage Request(HttpMethod method, Uri address, string? plexToken)
    {
        var request = new HttpRequestMessage(method, address);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("X-Plex-Client-Identifier", identity.ClientId);
        request.Headers.Add("X-Plex-Product", identity.Product);
        request.Headers.Add("X-Plex-Version", identity.Version);
        request.Headers.Add("X-Plex-Device-Name", identity.DeviceName);
        request.Headers.Add("X-Plex-Platform", "Jellyfin");
        if (plexToken is not null)
        {
            request.Headers.Add("X-Plex-Token", plexToken);
        }

        return request;
    }

    private async Task<string> Send(HttpRequestMessage request, string who, CancellationToken token)
    {
        using var response = await Exchange(request, who, token).ConfigureAwait(false);
        return await Read(response, who, token).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> Exchange(HttpRequestMessage request, string who, CancellationToken token)
    {
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // Its message can name the address: the host alone is said, by name.
            throw new ImportException($"{Capital(who)} could not be reached.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new ImportException($"{Capital(who)} took too long to answer.");
        }
    }

    private static async Task<string> Read(HttpResponseMessage response, string who, CancellationToken token)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new ImportException($"{Capital(who)} refused the sign-in. Sign in with Plex again.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new ImportException($"{Capital(who)} answered {(int)response.StatusCode}.");
        }

        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    private static string Capital(string who) => who.Length > 0 ? char.ToUpperInvariant(who[0]) + who[1..] : who;
}

/// <summary>Plex's answers, read. Plex writes numbers as strings in some places and numbers in others: both are taken.</summary>
internal static partial class PlexJson
{
    public static PlexPin? Pin(string text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        var id = Long(root, "id");
        var code = Str(root, "code");
        if (id is null || string.IsNullOrEmpty(code))
        {
            return null;
        }

        var expires = Str(root, "expiresAt") is { } at && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)
            ? when
            : DateTimeOffset.UtcNow.AddSeconds(Long(root, "expiresIn") ?? 900);
        return new PlexPin(id.Value, code, expires);
    }

    public static PlexPinState PinState(string text)
    {
        using var document = JsonDocument.Parse(text);
        var token = Str(document.RootElement, "authToken");
        return new PlexPinState(string.IsNullOrEmpty(token) ? null : token, false);
    }

    public static IReadOnlyList<PlexServer> Servers(string text)
    {
        using var document = JsonDocument.Parse(text);
        var servers = new List<PlexServer>();
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return servers;
        }

        foreach (var resource in document.RootElement.EnumerateArray())
        {
            var provides = (Str(resource, "provides") ?? string.Empty).Split(',', StringSplitOptions.TrimEntries);
            var id = Str(resource, "clientIdentifier");
            var token = Str(resource, "accessToken");
            if (!provides.Contains("server") || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(token))
            {
                continue;
            }

            var connections = new List<PlexConnection>();
            if (resource.TryGetProperty("connections", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in list.EnumerateArray())
                {
                    if (Str(c, "uri") is { } uri && Uri.TryCreate(uri, UriKind.Absolute, out var address) && address.Scheme is "http" or "https")
                    {
                        connections.Add(new PlexConnection(address, Bool(c, "local"), Bool(c, "relay")));
                    }
                }
            }

            servers.Add(new PlexServer(id, Str(resource, "name") ?? "Plex Media Server", Bool(resource, "owned"), token, connections));
        }

        return servers.OrderByDescending(s => s.Owned).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A server's addresses in the order to try them: local, local as plain http, remote, relay.</summary>
    public static IReadOnlyList<Uri> Addresses(PlexServer server)
    {
        var order = new List<Uri>();
        foreach (var c in server.Connections.Where(c => c.Local && !c.Relay))
        {
            order.Add(Base(c.Uri));
            // https://192-168-1-2.<hash>.plex.direct:32400 is http://192.168.1.2:32400 underneath.
            if (PlexDirect().Match(c.Uri.Host) is { Success: true } m && IPAddress.TryParse(m.Groups["ip"].Value.Replace('-', '.'), out var ip))
            {
                order.Add(new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{ip}:{c.Uri.Port}/")));
            }
        }

        order.AddRange(server.Connections.Where(c => !c.Local && !c.Relay).Select(c => Base(c.Uri)));
        order.AddRange(server.Connections.Where(c => c.Relay).Select(c => Base(c.Uri)));
        return order.Distinct().ToList();

        static Uri Base(Uri uri) => new(uri.GetLeftPart(UriPartial.Authority) + "/");
    }

    public static string? MachineIdentifier(string text)
    {
        using var document = JsonDocument.Parse(text);
        return Container(document.RootElement) is { } c ? Str(c, "machineIdentifier") : null;
    }

    public static IReadOnlyList<PlexAccount> Accounts(string text)
    {
        using var document = JsonDocument.Parse(text);
        var accounts = new List<PlexAccount>();
        foreach (var a in Children(document.RootElement, "Account"))
        {
            if (Long(a, "id") is { } id)
            {
                accounts.Add(new PlexAccount(id, Str(a, "name") ?? string.Empty));
            }
        }

        return accounts;
    }

    /// <summary>A page of plays: those read, how many entries the page held (read or not), and the total, if Plex said.</summary>
    public static (IReadOnlyList<PlexPlay> Plays, int Entries, int? Total) History(string text)
    {
        using var document = JsonDocument.Parse(text);
        var container = Container(document.RootElement);
        var plays = new List<PlexPlay>();
        var entries = 0;
        foreach (var m in Children(document.RootElement, "Metadata"))
        {
            entries++;
            var account = Long(m, "accountID");
            var viewed = Long(m, "viewedAt");
            var type = Str(m, "type");
            if (account is null || viewed is null || type is null)
            {
                continue;
            }

            var ratingKey = Str(m, "ratingKey");
            var at = DateTimeOffset.FromUnixTimeSeconds(viewed.Value);
            var key = Str(m, "historyKey") is { } history && history.Split('/', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } parts
                ? "h" + parts[^1]
                : string.Create(CultureInfo.InvariantCulture, $"a{account}|{ratingKey}|{viewed}");
            plays.Add(new PlexPlay(key, account.Value, at, type, ratingKey, Str(m, "title"), Str(m, "grandparentTitle"),
                Str(m, "grandparentRatingKey") ?? LastPart(Str(m, "grandparentKey")),
                Int(m, "parentIndex"), Int(m, "index"),
                Int(m, "year") ?? (type == "movie" ? YearOf(Str(m, "originallyAvailableAt")) : null)));
        }

        var total = container is { } c ? (int?)Long(c, "totalSize") : null;
        return (plays, entries, total);
    }

    public static IReadOnlyList<PlexItem> Items(string text)
    {
        using var document = JsonDocument.Parse(text);
        var items = new List<PlexItem>();
        foreach (var m in Children(document.RootElement, "Metadata"))
        {
            var ratingKey = Str(m, "ratingKey");
            var type = Str(m, "type");
            if (ratingKey is null || type is null)
            {
                continue;
            }

            var guids = new List<string>();
            if (m.TryGetProperty("Guid", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                guids.AddRange(list.EnumerateArray().Select(g => Str(g, "id")).OfType<string>());
            }

            var (ids, showIds) = Ids(guids, Str(m, "guid"), type);
            items.Add(new PlexItem(ratingKey, type, Str(m, "title"), Int(m, "year"), ids,
                Str(m, "grandparentRatingKey") ?? LastPart(Str(m, "grandparentKey")), Int(m, "parentIndex"), Int(m, "index"), showIds));
        }

        return items;
    }

    /// <summary>
    /// Provider ids from Plex's <c>Guid</c> entries (<c>imdb://tt0133093</c>, <c>tmdb://603</c>, <c>tvdb://73244</c>),
    /// and from an older agent's <c>guid</c> (<c>com.plexapp.agents.imdb://tt0133093?lang=en</c>, an episode's
    /// <c>com.plexapp.agents.thetvdb://73244/3/7?lang=en</c>, which names its show). Plex's own <c>plex://</c> ids name
    /// nothing anywhere else, and are left out.
    /// </summary>
    public static (IReadOnlyDictionary<string, string> Ids, IReadOnlyDictionary<string, string> ShowIds) Ids(
        IEnumerable<string> guids, string? legacy, string type)
    {
        var ids = new Dictionary<string, string>();
        var showIds = new Dictionary<string, string>();
        foreach (var guid in guids)
        {
            if (Modern().Match(guid) is { Success: true } m && m.Groups["id"].Value.Length > 0)
            {
                ids.TryAdd(m.Groups["provider"].Value.ToLowerInvariant() switch { "imdb" => "Imdb", "tmdb" => "Tmdb", _ => "Tvdb" }, m.Groups["id"].Value);
            }
        }

        if (legacy is not null && Legacy().Match(legacy) is { Success: true } old)
        {
            var provider = old.Groups["agent"].Value switch { "imdb" => "Imdb", "themoviedb" => "Tmdb", _ => "Tvdb" };
            var path = old.Groups["path"].Value.Split('/');
            if (type == "episode" && path.Length >= 3)
            {
                // An episode's guid is its show's id and its numbers, not an id of its own.
                showIds.TryAdd(provider, path[0]);
            }
            else if (path[0].Length > 0)
            {
                ids.TryAdd(provider, path[0]);
            }
        }

        return (ids, showIds);
    }

    public static bool IsKey(string? key) => key is { Length: > 0 and < 20 } && key.All(char.IsAsciiDigit);

    private static JsonElement? Container(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("MediaContainer", out var c) && c.ValueKind == JsonValueKind.Object ? c : null;

    private static IEnumerable<JsonElement> Children(JsonElement root, string name) =>
        Container(root) is { } c && c.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().ToList()
            : [];

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;

    private static long? Long(JsonElement e, string name) =>
        long.TryParse(Str(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static int? Int(JsonElement e, string name) =>
        int.TryParse(Str(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) &&
        (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n != 0) ||
         (v.ValueKind == JsonValueKind.String && v.GetString() is "1" or "true"));

    private static string? LastPart(string? path) => path?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();

    private static int? YearOf(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) ? y : null;

    [GeneratedRegex(@"^(?<provider>imdb|tmdb|tvdb)://(?<id>[^/?#]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Modern();

    [GeneratedRegex(@"^com\.plexapp\.agents\.(?<agent>imdb|themoviedb|thetvdb)://(?<path>[^?#]*)")]
    private static partial Regex Legacy();

    [GeneratedRegex(@"^(?<ip>\d{1,3}-\d{1,3}-\d{1,3}-\d{1,3})\.[0-9a-z]+\.plex\.direct$", RegexOptions.IgnoreCase)]
    private static partial Regex PlexDirect();
}

/// <summary>
/// A Plex server's plays, made into an import (§8.7): each a finished viewing on its day, credited its running time and
/// marked estimated, for the person here its Plex account is paired with. Films and TV only.
/// </summary>
public static class PlexSource
{
    /// <summary>A Plex account, and the person here its plays go to.</summary>
    public sealed record Pair(long AccountId, Guid UserId, string UserName);

    public static (IReadOnlyList<ImportCandidate> Candidates, IReadOnlyList<string> Notes) Build(string serverId, string serverName,
        IReadOnlyList<PlexPlay> plays, IReadOnlyDictionary<string, PlexItem> items, IReadOnlyList<Pair> pairs, LibraryIndex library,
        CountingRules rules)
    {
        var to = pairs.GroupBy(p => p.AccountId).ToDictionary(g => g.Key, g => g.First());
        var candidates = new List<ImportCandidate>();
        int unpaired = 0, music = 0, other = 0, gone = 0;
        var goneTitles = new HashSet<string>();
        foreach (var play in plays)
        {
            if (play.Type is not ("movie" or "episode"))
            {
                if (play.Type == "track")
                {
                    music++;
                }
                else
                {
                    other++;
                }

                continue;
            }

            if (!to.TryGetValue(play.AccountId, out var person))
            {
                unpaired++;
                continue;
            }

            // A title deleted from the Plex server since has no key in its history at all, or one that names nothing now.
            var item = play.RatingKey is { } k ? items.GetValueOrDefault(k) : null;
            if (item is null)
            {
                gone++;
                goneTitles.Add(play.Type + ":" + (play.ShowTitle ?? play.Title));
            }

            var (snapshot, matched) = play.Type == "movie" ? Film(play, item, library) : Episode(play, item, items, library);
            candidates.Add(TraktExportSource.Watched(person.UserId, person.UserName, snapshot, matched,
                serverId + ":" + play.Key, play.ViewedAt, rules));
        }

        var notes = new List<string>
        {
            $"{Count(plays.Count, "play")} read from {serverName}.",
            "Plex keeps no time watched, so each play counts as the whole movie or episode.",
        };
        if (unpaired > 0)
        {
            notes.Add($"{Count(unpaired, "play")} by Plex accounts not paired with anyone here left out.");
        }

        if (music + other > 0)
        {
            notes.Add($"Movies and TV only: {string.Join(" and ", new[] { (music, "music play"), (other, "other play") }.Where(x => x.Item1 > 0).Select(x => Count(x.Item1, x.Item2)))} left out.");
        }

        if (gone > 0)
        {
            notes.Add($"{Count(goneTitles.Count, "title")} no longer on the Plex server: movies matched by title and year, episodes by their show's name and numbers.");
        }

        return (candidates, notes);
    }

    /// <summary>
    /// Each Plex account with plays, paired with the person here of the same name — ignoring case, spaces and
    /// punctuation — where exactly one person has it. The admin can change any pairing.
    /// </summary>
    public static IReadOnlyDictionary<long, RecordedUser> SuggestPairs(IEnumerable<PlexAccount> accounts, IEnumerable<RecordedUser> people)
    {
        var byName = people.GroupBy(p => Plain(p.Name)).Where(g => g.Key.Length > 0 && g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        var pairs = new Dictionary<long, RecordedUser>();
        foreach (var account in accounts)
        {
            if (byName.TryGetValue(Plain(account.Name), out var person))
            {
                pairs[account.Id] = person;
            }
        }

        return pairs;
    }

    /// <summary>Every item the plays name that the server should be asked about: the items, and their shows.</summary>
    public static IEnumerable<string> Keys(IEnumerable<PlexPlay> plays) =>
        plays.Where(p => p.Type is "movie" or "episode")
            .SelectMany(p => new[] { p.RatingKey, p.Type == "episode" ? p.ShowRatingKey : null })
            .OfType<string>()
            .Distinct();

    private static (MediaSnapshot Item, bool Matched) Film(PlexPlay play, PlexItem? item, LibraryIndex library)
    {
        var ids = item?.Ids ?? new Dictionary<string, string>();
        var title = item?.Title ?? play.Title ?? "Untitled";
        var year = item?.Year ?? play.Year;
        var found = library.Film(ids, title, year);
        return found is not null ? (found, true) : (Unmatched.Film(title, year, ids), false);
    }

    private static (MediaSnapshot Item, bool Matched) Episode(PlexPlay play, PlexItem? item, IReadOnlyDictionary<string, PlexItem> items,
        LibraryIndex library)
    {
        var episodeIds = item?.Ids ?? new Dictionary<string, string>();
        var showKey = item?.ShowRatingKey ?? play.ShowRatingKey;
        var show = showKey is not null ? items.GetValueOrDefault(showKey) : null;
        var showIds = new Dictionary<string, string>(show?.Ids ?? new Dictionary<string, string>());
        foreach (var (provider, id) in item?.ShowIds ?? new Dictionary<string, string>())
        {
            showIds.TryAdd(provider, id);
        }

        var season = item?.Season ?? play.Season;
        var number = item?.Episode ?? play.Episode;
        var showTitle = show?.Title ?? play.ShowTitle;
        var found = library.Episode(showIds, season, number, episodeIds) ?? library.EpisodeByShowName(showTitle, season, number);
        return found is not null
            ? (found, true)
            : (Unmatched.Episode(showTitle ?? "Untitled", showIds, season, number, item?.Title ?? play.Title, episodeIds), false);
    }

    private static string Plain(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string Count(int n, string what) => n.ToString("N0", CultureInfo.InvariantCulture) + " " + what + (n == 1 ? string.Empty : "s");
}
