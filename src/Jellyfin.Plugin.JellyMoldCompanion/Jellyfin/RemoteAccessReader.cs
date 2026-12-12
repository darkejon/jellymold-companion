using System.Net;
using JellyMoldCompanion.Network;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyMoldCompanion.Jellyfin;

/// <summary>
/// What an app cannot see from outside about reaching this server, for <c>GET /RemoteAccess</c> (design §19 decision
/// 33): Jellyfin's network settings, read as they are on 10.10 and 12 alike (<c>GetNetworkConfiguration()</c>), the
/// published address given at startup, which replaces the settings' own, the computer's interfaces, and Tailscale's own
/// status where it can be asked. The rules for what to make of them are in Core (<see cref="RemoteAccess"/>,
/// <see cref="TailscaleStatus"/>).
/// </summary>
public sealed class RemoteAccessReader
{
    /// <summary>The longest a request waits for the reverse lookup that names the server on its tailnet.</summary>
    private static readonly TimeSpan LookupLimit = TimeSpan.FromSeconds(2);

    /// <summary>The longest a request waits for Tailscale's status.</summary>
    private static readonly TimeSpan AskLimit = TimeSpan.FromSeconds(2);

    /// <summary>How long Tailscale's status, or its silence, is remembered: long enough that a page reading this twice
    /// asks once, short enough that Tailscale turned on is seen within the minute.</summary>
    private static readonly TimeSpan RememberAsked = TimeSpan.FromMinutes(1);

    /// <summary>How long a name, or the lack of one, is remembered: the lookup is not made for every request.</summary>
    private static readonly TimeSpan Remember = TimeSpan.FromMinutes(10);

    private readonly IServerConfigurationManager _configuration;
    private readonly IConfiguration _startup;
    private readonly ILogger<RemoteAccessReader> _logger;

    // A container cannot become one, or stop being one, while the server runs.
    private readonly Lazy<bool> _inContainer = new(ServerNetwork.InContainer);
    private Named? _named;
    private Asked? _asked;
    private string? _problemLogged;

    public RemoteAccessReader(IServerConfigurationManager configuration, IConfiguration startup, ILogger<RemoteAccessReader> logger)
    {
        _configuration = configuration;
        _startup = startup;
        _logger = logger;
    }

    private sealed record Named(string Address, string? Name, DateTimeOffset At);

    private sealed record Asked(TailscaleReading Reading, DateTimeOffset At);

    public async Task<RemoteAccessInfo> ReadAsync(CancellationToken cancellationToken)
    {
        var network = _configuration.GetNetworkConfiguration();
        var settings = new NetworkSettings(
            network.EnableRemoteAccess,
            network.PublishedServerUriBySubnet,
            _startup[MediaBrowser.Controller.Extensions.ConfigurationExtensions.AddressOverrideKey],
            network.BaseUrl,
            network.LocalNetworkSubnets,
            network.RemoteIPFilter,
            network.IsRemoteIPFilterBlacklist,
            network.EnableIPv4,
            network.EnableIPv6);
        var asked = await AskTailscaleAsync(cancellationToken).ConfigureAwait(false);
        var info = RemoteAccess.Describe(settings, ServerNetwork.Interfaces(), _inContainer.Value, asked.State);
        if (asked.State is null && info.Tailscale is { } tailscale)
        {
            info = info with { Tailscale = tailscale with { HostName = await NameAsync(tailscale.Address, cancellationToken).ConfigureAwait(false) } };
        }

        return info;
    }

    /// <summary>
    /// Tailscale's own status, where a Tailscale on this computer answers (<see cref="TailscaleStatus"/>). Why one that
    /// is there could not be asked is logged once, not at every request: a Synology that keeps Tailscale's folder from
    /// Jellyfin says so here.
    /// </summary>
    private async Task<TailscaleReading> AskTailscaleAsync(CancellationToken cancellationToken)
    {
        if (_asked is { } known && DateTimeOffset.UtcNow - known.At < RememberAsked)
        {
            return known.Reading;
        }

        var reading = await TailscaleStatus.ReadAsync(TailscaleStatus.Sockets, AskLimit, cancellationToken).ConfigureAwait(false);
        _asked = new Asked(reading, DateTimeOffset.UtcNow);
        var problem = reading.Problem is null ? null : $"{reading.Socket}: {reading.Problem}";
        if (problem != _problemLogged)
        {
            if (problem is not null)
            {
                _logger.LogInformation("Tailscale's status could not be read at {Socket}: {Problem}", reading.Socket, reading.Problem);
            }

            _problemLogged = problem;
        }

        return reading;
    }

    /// <summary>
    /// The server's MagicDNS name, by a reverse lookup of its Tailscale address through the server's own resolver: given
    /// only where Tailscale answers it (the server takes Tailscale's DNS), and null otherwise.
    /// </summary>
    private async Task<string?> NameAsync(string address, CancellationToken cancellationToken)
    {
        if (_named is { } known && known.Address == address && DateTimeOffset.UtcNow - known.At < Remember)
        {
            return known.Name;
        }

        string? name = null;
        try
        {
            var entry = await Dns.GetHostEntryAsync(address, cancellationToken).WaitAsync(LookupLimit, cancellationToken).ConfigureAwait(false);
            name = RemoteAccess.MagicDnsName(entry.HostName);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or TimeoutException or ArgumentException)
        {
            _logger.LogDebug("No name for the Tailscale address {Address}: {Reason}", address, e.Message);
        }

        _named = new Named(address, name, DateTimeOffset.UtcNow);
        return name;
    }
}
