using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace JellyMoldCompanion.Network;

/// <summary>
/// What Tailscale says of this computer when asked: whether it is connected, its address and MagicDNS name on the
/// tailnet, and whether it has a network interface of its own (<c>TUN</c>; without one it runs in userspace mode).
/// </summary>
/// <param name="Running">Connected to its tailnet (<c>BackendState</c> is <c>Running</c>).</param>
/// <param name="Tun">Whether Tailscale says it has a network interface; null from a Tailscale too old to say.</param>
public sealed record TailscaleState(bool Running, string? Address, string? Name, bool? Tun);

/// <summary>What asking Tailscale came to.</summary>
/// <param name="State">Tailscale's answer, when one came. When it did, it stands, connected or not.</param>
/// <param name="Socket">The socket asked, when there was one to ask.</param>
/// <param name="Problem">Why a socket that is there gave no answer: for the log, never for the API.</param>
public sealed record TailscaleReading(TailscaleState? State, string? Socket, string? Problem)
{
    /// <summary>No Tailscale to ask: none of its sockets' folders is there.</summary>
    public static readonly TailscaleReading None = new(null, null, null);
}

/// <summary>
/// The server's Tailscale address and name, asked of Tailscale itself through its local API, the socket its own
/// <c>tailscale status</c> uses (design §19 decision 33). This finds Tailscale where it has no network interface to find
/// it by: its userspace mode, which is how it runs on a Synology under DSM 7 until an admin runs its
/// <c>configure-host</c> step. Reading is open to any program on the computer: the socket is open to all, and Tailscale
/// lets any local caller read on Linux and macOS (<c>ipnserver</c>); only changing anything needs root. Only the status
/// is asked for, without the tailnet's other machines.
/// </summary>
public static class TailscaleStatus
{
    /// <summary>
    /// Where tailscaled puts its socket (Tailscale's <c>paths.DefaultTailscaledSocket</c>): on a Synology under DSM 7,
    /// then DSM 6; on a QNAP; on Linux; and the open-source tailscaled on macOS. Tailscale's own apps for macOS and
    /// Windows are found by their interface instead (<see cref="RemoteAccess.Tailscale(IReadOnlyList{InterfaceAddress})"/>).
    /// </summary>
    public static readonly string[] Sockets =
    [
        "/var/packages/Tailscale/var/tailscaled.sock",
        "/var/packages/Tailscale/etc/tailscaled.sock",
        "/tmp/tailscale/tailscaled.sock",
        "/var/run/tailscale/tailscaled.sock",
        "/run/tailscale/tailscaled.sock",
        "/var/run/tailscaled.socket",
    ];

    /// <summary>The status, without the tailnet's other machines. The host is the one Tailscale's own tools send.</summary>
    private static readonly Uri StatusUri = new("http://local-tailscaled.sock/localapi/v0/status?peers=false");

    /// <summary>
    /// Asks the first Tailscale that answers. A socket whose folder is not there is no Tailscale, and is passed over
    /// without a word; one whose folder is there but that cannot be read, or gives no answer within the limit, is passed
    /// over with the reason, for the log.
    /// </summary>
    public static async Task<TailscaleReading> ReadAsync(IReadOnlyList<string> sockets, TimeSpan limit, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            return TailscaleReading.None;
        }

        TailscaleReading? unanswered = null;
        foreach (var socket in sockets)
        {
            if (!Directory.Exists(Path.GetDirectoryName(socket)))
            {
                continue;
            }

            var reading = await AskAsync(socket, limit, cancellationToken).ConfigureAwait(false);
            if (reading.State is not null)
            {
                return reading;
            }

            unanswered ??= reading.Problem is null ? null : reading;
        }

        return unanswered ?? TailscaleReading.None;
    }

    private static async Task<TailscaleReading> AskAsync(string socket, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (_, token) =>
            {
                var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket), token).ConfigureAwait(false);
                    return new NetworkStream(connection, ownsSocket: true);
                }
                catch
                {
                    connection.Dispose();
                    throw;
                }
            },
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1 << 20 };
        using var within = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        within.CancelAfter(limit);
        try
        {
            using var response = await client.GetAsync(StatusUri, within.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new TailscaleReading(null, socket, $"it answered {(int)response.StatusCode}");
            }

            var json = await response.Content.ReadAsStringAsync(within.Token).ConfigureAwait(false);
            return Parse(json) is { } state
                ? new TailscaleReading(state, socket, null)
                : new TailscaleReading(null, socket, "its answer is not a status");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new TailscaleReading(null, socket, "no answer in time");
        }
        catch (HttpRequestException e) when (Find<SocketException>(e) is { } refused)
        {
            // No socket in a folder that is there: Tailscale is installed and not running, which is no Tailscale.
            return IsNoSuchFile(refused)
                ? TailscaleReading.None
                : new TailscaleReading(null, socket, refused.SocketErrorCode.ToString());
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException)
        {
            return new TailscaleReading(null, socket, e.GetType().Name);
        }
    }

    /// <summary>
    /// Tailscale's status (<c>ipnstate.Status</c>), as far as the server's own place on the tailnet goes: null when it is
    /// not a status at all. Its address is its first IPv4 one; its name is its MagicDNS name, without the final dot.
    /// </summary>
    public static TailscaleState? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("BackendState", out var backend)
                || backend.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            bool? tun = root.TryGetProperty("TUN", out var t) && t.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? t.GetBoolean()
                : null;
            if (backend.GetString() != "Running")
            {
                return new TailscaleState(false, null, null, tun);
            }

            var self = root.TryGetProperty("Self", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
            var address = Strings(self, "TailscaleIPs").Concat(Strings(root, "TailscaleIPs"))
                .Select(a => IPAddress.TryParse(a, out var ip) ? ip : null)
                .FirstOrDefault(ip => ip?.AddressFamily == AddressFamily.InterNetwork);
            var name = self.ValueKind == JsonValueKind.Object && self.TryGetProperty("DNSName", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString()?.Trim().TrimEnd('.').ToLowerInvariant()
                : null;
            return new TailscaleState(true, address?.ToString(), string.IsNullOrEmpty(name) ? null : name, tun);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<string> Strings(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)
            : [];

    private static T? Find<T>(Exception e)
        where T : Exception
    {
        for (Exception? inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is T found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>ENOENT, which .NET does not always name: 2 on Linux and macOS alike.</summary>
    private static bool IsNoSuchFile(SocketException e) => e.NativeErrorCode == 2 || e.SocketErrorCode == SocketError.AddressNotAvailable;
}
