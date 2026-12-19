using System.Reflection;
using JellyMoldCompanion.Import;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyMoldCompanion.Jellyfin;

/// <summary>
/// The admin's Plex sign-in, for bringing a household's history over from a Plex server (design §8.7), and what has
/// been read from that server so far.
///
/// <b>The Plex token is held here, in memory, and nowhere else</b>: never written to the database, the settings or a
/// log, never returned by the API. It is forgotten, and ended at Plex, when the admin signs out on the settings page, an
/// hour after it was last used, or when Jellyfin stops. The plays read are kept with it, so the pairing and the preview
/// do not read them twice, and go with it.
/// </summary>
public sealed class PlexSignIn : IDisposable
{
    public const string Product = "JellyMold Companion";

    private static readonly TimeSpan Idle = TimeSpan.FromHours(1);

    private readonly IServerApplicationHost _host;
    private readonly ILogger<PlexSignIn> _logger;
    private readonly HttpClient _http;
    private readonly Timer _forget;
    private readonly object _gate = new();
    private readonly Dictionary<long, PlexPin> _pins = [];
    private readonly Dictionary<string, Opened> _opened = new(StringComparer.OrdinalIgnoreCase);
    private string? _token;
    private DateTimeOffset _lastUsed;
    private IReadOnlyList<PlexServer>? _servers;

    /// <summary>A server reached, and what was read from it.</summary>
    public sealed record Opened(PlexServer Server, Uri Address, IReadOnlyList<PlexPlay> Plays, IReadOnlyList<PlexAccount> Accounts);

    public PlexSignIn(IServerApplicationHost host, ILogger<PlexSignIn> logger)
    {
        _host = host;
        _logger = logger;

        // The plugin's own client, never Jellyfin's factory one, whose handlers log what they send.
        _http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        _forget = new Timer(_ => ForgetIfIdle(), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    public bool SignedIn
    {
        get
        {
            lock (_gate)
            {
                return _token is not null;
            }
        }
    }

    /// <summary>A new sign-in code, and Plex's sign-in page for it, to open in a new tab.</summary>
    public async Task<(PlexPin Pin, string Page)> Start(CancellationToken token)
    {
        var client = Client();
        var pin = await client.CreatePin(token).ConfigureAwait(false);
        lock (_gate)
        {
            foreach (var gone in _pins.Where(p => p.Value.ExpiresAt < DateTimeOffset.UtcNow).Select(p => p.Key).ToList())
            {
                _pins.Remove(gone);
            }

            _pins[pin.Id] = pin;
        }

        return (pin, client.SignInPage(pin));
    }

    /// <summary>Whether the code has been used on Plex's page. When it has, the admin is signed in from then on.</summary>
    public async Task<(bool SignedIn, bool Expired)> Check(long pinId, CancellationToken token)
    {
        PlexPin? pin;
        lock (_gate)
        {
            _pins.TryGetValue(pinId, out pin);
        }

        if (pin is null)
        {
            return (SignedIn, !SignedIn);
        }

        var state = await Client().CheckPin(pin, token).ConfigureAwait(false);
        if (state.Token is { } plexToken)
        {
            string? replaced;
            lock (_gate)
            {
                _pins.Remove(pinId);
                replaced = _token;
                Clear();
                _token = plexToken;
                _lastUsed = DateTimeOffset.UtcNow;
            }

            if (replaced is not null && replaced != plexToken)
            {
                _ = Client().SignOut(replaced, CancellationToken.None);
            }

            _logger.LogInformation("JellyMold Companion signed in to Plex, to import history from a Plex server");
            return (true, false);
        }

        if (state.Expired)
        {
            lock (_gate)
            {
                _pins.Remove(pinId);
            }
        }

        return (false, state.Expired);
    }

    /// <summary>The servers the signed-in account can reach, owned ones first.</summary>
    public async Task<IReadOnlyList<PlexServer>> Servers(CancellationToken token)
    {
        var plexToken = Token();
        lock (_gate)
        {
            if (_servers is not null)
            {
                return _servers;
            }
        }

        var servers = await Client().Servers(plexToken, token).ConfigureAwait(false);
        lock (_gate)
        {
            _servers = servers;
        }

        return servers;
    }

    /// <summary>A server reached, its accounts and every play it has kept: read once, then kept until signing out.</summary>
    public async Task<Opened> Open(string serverId, CancellationToken token)
    {
        Token();
        lock (_gate)
        {
            if (_opened.TryGetValue(serverId, out var known))
            {
                return known;
            }
        }

        var server = (await Servers(token).ConfigureAwait(false)).FirstOrDefault(s => string.Equals(s.Id, serverId, StringComparison.OrdinalIgnoreCase))
                     ?? throw new ImportException("That Plex server is not on this Plex account.");
        if (!server.Owned)
        {
            throw new ImportException($"{server.Name} is shared with this Plex account, not owned by it, so only the account's own plays could be read there. Sign in as its owner.");
        }

        var client = Client();
        var (address, tried) = await client.Reach(server, token).ConfigureAwait(false);
        if (address is null)
        {
            throw new ImportException($"{server.Name} could not be reached from this server. Tried: {string.Join(", ", tried)}.");
        }

        var accounts = await client.Accounts(address, server.Token, token).ConfigureAwait(false);
        var plays = await client.History(address, server.Token, token).ConfigureAwait(false);
        var opened = new Opened(server, address, plays, accounts);
        lock (_gate)
        {
            if (_token is null)
            {
                throw new ImportException("Signed out of Plex. Sign in with Plex again.");
            }

            _opened[serverId] = opened;
        }

        _logger.LogInformation("JellyMold Companion read {Plays} plays and {Accounts} accounts from the Plex server {Name}",
            plays.Count, accounts.Count, server.Name);
        return opened;
    }

    /// <summary>The items these plays name, and their shows, as the Plex server describes them now.</summary>
    public async Task<IReadOnlyDictionary<string, PlexItem>> Items(Opened server, IEnumerable<PlexPlay> plays, CancellationToken token)
    {
        Token();
        return await Client().Items(server.Address, server.Server.Token, PlexSource.Keys(plays), token).ConfigureAwait(false);
    }

    /// <summary>Forgets the sign-in and everything read with it, and ends it at Plex.</summary>
    public async Task SignOut(CancellationToken token)
    {
        string? plexToken;
        lock (_gate)
        {
            plexToken = _token;
            _token = null;
            Clear();
            _pins.Clear();
        }

        if (plexToken is not null)
        {
            await Client().SignOut(plexToken, token).ConfigureAwait(false);
            _logger.LogInformation("JellyMold Companion signed out of Plex");
        }
    }

    public void Dispose()
    {
        _forget.Dispose();

        // Jellyfin stopping: the sign-in is ended at Plex too, if Plex answers in a few seconds, so the plugin does not
        // stay on the account's list of devices.
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            SignOut(wait.Token).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or ImportException)
        {
        }

        _http.Dispose();
    }

    /// <summary>The token, which counts as using it; a refusal to show when there is none.</summary>
    private string Token()
    {
        lock (_gate)
        {
            if (_token is null)
            {
                throw new ImportException("Not signed in to Plex. Sign in with Plex first.");
            }

            _lastUsed = DateTimeOffset.UtcNow;
            return _token;
        }
    }

    private void ForgetIfIdle()
    {
        bool idle;
        lock (_gate)
        {
            idle = _token is not null && DateTimeOffset.UtcNow - _lastUsed > Idle;
        }

        if (idle)
        {
            _ = SignOut(CancellationToken.None);
        }
    }

    private void Clear()
    {
        _servers = null;
        _opened.Clear();
    }

    private PlexClient Client() => new(_http, Identity());

    /// <summary>Who the plugin is to Plex: under an id made once and kept in the settings, so Plex lists it as one device.</summary>
    private PlexIdentity Identity()
    {
        var id = CompanionService.Settings.PlexClientId;
        if (string.IsNullOrWhiteSpace(id) && Plugin.Instance is { } plugin)
        {
            lock (_gate)
            {
                id = plugin.Configuration.PlexClientId;
                if (string.IsNullOrWhiteSpace(id))
                {
                    id = "jellymold-companion-" + Guid.NewGuid().ToString("N");
                    plugin.Configuration.PlexClientId = id;
                    plugin.SaveConfiguration();
                }
            }
        }

        var version = typeof(PlexSignIn).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
        var name = string.IsNullOrWhiteSpace(_host.FriendlyName) ? "Jellyfin" : _host.FriendlyName;
        return new PlexIdentity(id ?? "jellymold-companion", Product, version.Split('+')[0], name);
    }
}
