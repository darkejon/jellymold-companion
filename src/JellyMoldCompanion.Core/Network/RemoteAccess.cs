using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace JellyMoldCompanion.Network;

/// <summary>One address on one of the server's network interfaces, as the system lists it.</summary>
/// <param name="Interface">The interface's name: <c>eth0</c>, <c>en1</c>, <c>tailscale0</c>.</param>
public sealed record InterfaceAddress(string Interface, IPAddress Address, int PrefixLength);

/// <summary>
/// Jellyfin's network settings that decide who can reach it, as Dashboard › Networking holds them
/// (<c>NetworkConfiguration</c>, the same on 10.10 and 12).
/// </summary>
/// <param name="StartupPublishedServerUrl">The published address given at startup (<c>JELLYFIN_PublishedServerUrl</c>,
/// <c>--published-server-url</c>), which Jellyfin uses in place of every published address in the settings.</param>
public sealed record NetworkSettings(
    bool EnableRemoteAccess,
    IReadOnlyList<string> PublishedServerUriBySubnet,
    string? StartupPublishedServerUrl,
    string? BaseUrl,
    IReadOnlyList<string> LocalNetworkSubnets,
    IReadOnlyList<string> RemoteIpFilter,
    bool IsRemoteIpFilterBlacklist,
    bool EnableIPv4,
    bool EnableIPv6);

/// <summary>An address Jellyfin gives clients in place of its own, and which clients it gives it to.</summary>
/// <param name="For"><c>all</c>, <c>external</c> (clients outside the LAN), <c>internal</c> (clients on it), a network
/// (<c>100.64.0.0/10</c>) or an interface's name.</param>
/// <param name="Address">As the admin wrote it, without a trailing slash: a full address
/// (<c>https://jellyfin.example.com</c>) or a host alone, which Jellyfin completes with its scheme, port and base URL.</param>
public sealed record PublishedAddress(string For, string Address);

/// <summary>A network the server has an address on.</summary>
public sealed record LocalNetwork(string Network, string Address, string Interface);

/// <summary>The server's own address on a tailnet, and its name there when that can be told.</summary>
/// <param name="Userspace">Tailscale has no network interface on the server (its userspace mode, how it runs on a
/// Synology under DSM 7 until its <c>configure-host</c> step is run): then the server is reached through Tailscale
/// itself, and Jellyfin may not see a visitor's own Tailscale address.</param>
public sealed record TailscaleAddress(string Address, string? HostName, bool Userspace = false);

/// <summary>What <c>GET /JellyMold/v1/RemoteAccess</c> answers (decided 2026-12-11, design §19 decision 33).</summary>
public sealed record RemoteAccessInfo(
    bool RemoteAccessEnabled,
    string? RemoteAddressFilter,
    IReadOnlyList<string> LanNetworks,
    IReadOnlyList<PublishedAddress> PublishedAddresses,
    string? BaseUrl,
    IReadOnlyList<LocalNetwork> LocalNetworks,
    TailscaleAddress? Tailscale,
    bool InContainer);

/// <summary>
/// What an app cannot see from outside about reaching this server (design §19 decision 33): whether Jellyfin lets in
/// anyone from outside its LAN, who it counts as on its LAN, the addresses it publishes, the networks the server is on,
/// its Tailscale address, and whether it runs in a container. The settings are read the way Jellyfin itself reads them
/// (its <c>NetworkManager</c>, 10.10.7 and 12.1, which agree), so what is reported here is what Jellyfin does.
/// </summary>
public static class RemoteAccess
{
    /// <summary>Tailscale's addresses, and every other carrier-grade NAT address (RFC 6598).</summary>
    public static readonly (IPAddress Network, int Prefix) TailscaleRange = (IPAddress.Parse("100.64.0.0"), 10);

    /// <summary>Jellyfin's LAN when its LAN networks setting names none: the private ranges (RFC 1918, RFC 4193, RFC 4291).</summary>
    private static readonly string[] PrivateIPv4 = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"];
    private static readonly string[] PrivateIPv6 = ["fec0::/10", "fc00::/7"];

    /// <summary>
    /// The beginnings of interface names, on Linux and macOS, that are bridges to containers or virtual machines on this
    /// computer, not a network anyone reaches it on: Docker (<c>docker0</c>, <c>br-…</c>, <c>veth…</c>), libvirt,
    /// VirtualBox, VMware, Kubernetes' network plugins, Podman, LXC and LXD. Tailscale's own interface is reported apart.
    /// Matched as written: Windows names its interfaces in words, and <c>vEthernet (…)</c> can be the real network.
    /// </summary>
    private static readonly string[] BridgePrefixes =
    [
        "docker", "br-", "veth", "virbr", "vnet", "vmnet", "vboxnet", "cni", "flannel", "cali", "weave", "kube",
        "podman", "lxcbr", "lxdbr", "tailscale",
    ];

    /// <summary>The same on Windows: the switches WSL and Hyper-V make for themselves, and VirtualBox's and VMware's.</summary>
    private static readonly string[] WindowsBridgePrefixes =
    [
        "vEthernet (WSL", "vEthernet (Default Switch)", "VirtualBox Host-Only", "VMware Network Adapter",
    ];

    /// <param name="asked">What Tailscale said when asked (<see cref="TailscaleStatus"/>), or null when no Tailscale
    /// answered: then its address is looked for on the interfaces.</param>
    public static RemoteAccessInfo Describe(
        NetworkSettings settings, IReadOnlyList<InterfaceAddress> interfaces, bool inContainer, TailscaleState? asked = null) =>
        new(
            settings.EnableRemoteAccess,
            AddressFilter(settings),
            LanNetworks(settings),
            Published(settings, interfaces),
            string.IsNullOrWhiteSpace(settings.BaseUrl) ? null : settings.BaseUrl,
            LocalNetworks(interfaces),
            asked is not null ? Tailscale(asked, interfaces)
                : Tailscale(interfaces) is { } tailscale ? new TailscaleAddress(tailscale.ToString(), null) : null,
            inContainer);

    /// <summary>
    /// Jellyfin's remote IP address filter (Networking › Remote IP address filter): <c>allow</c> when only the addresses
    /// it lists may connect from outside the LAN, <c>block</c> when they may not, null when it lists none Jellyfin can read.
    /// </summary>
    public static string? AddressFilter(NetworkSettings settings)
    {
        var filter = settings.RemoteIpFilter;
        if (filter.Count == 0 || string.IsNullOrWhiteSpace(filter[0]) || !filter.Any(f => TryParseNetwork(f, out _, out _)))
        {
            return null;
        }

        return settings.IsRemoteIpFilterBlacklist ? "block" : "allow";
    }

    /// <summary>
    /// The networks Jellyfin counts as its LAN, and so lets in with remote access off: those in its LAN networks setting,
    /// or, when it names none Jellyfin can read, the private ranges. An address excluded with <c>!</c> is not listed.
    /// </summary>
    public static IReadOnlyList<string> LanNetworks(NetworkSettings settings)
    {
        var named = settings.LocalNetworkSubnets
            .Where(s => !s.AsSpan().Trim().StartsWith("!", StringComparison.Ordinal))
            .Select(s => TryParseNetwork(s, out var network, out var prefix) ? Cidr(network, prefix) : null)
            .OfType<string>()
            .Distinct()
            .ToList();
        if (named.Count > 0)
        {
            return named;
        }

        return [.. settings.EnableIPv4 ? PrivateIPv4 : [], .. settings.EnableIPv6 ? PrivateIPv6 : []];
    }

    /// <summary>
    /// The published server addresses, as Jellyfin reads them (<c>NetworkManager.InitializeOverrides</c>): one given at
    /// startup replaces them all; each entry is <c>for=address</c>; an entry for <c>all</c> replaces every other; an entry
    /// for something that is neither a keyword, a network nor one of the server's interfaces is skipped; and an entry
    /// without exactly one <c>=</c> makes Jellyfin use none of them, so none is reported.
    /// </summary>
    public static IReadOnlyList<PublishedAddress> Published(NetworkSettings settings, IReadOnlyList<InterfaceAddress> interfaces)
    {
        if (!string.IsNullOrEmpty(settings.StartupPublishedServerUrl))
        {
            return [new PublishedAddress("all", Clean(settings.StartupPublishedServerUrl))];
        }

        var published = new List<PublishedAddress>();
        foreach (var entry in settings.PublishedServerUriBySubnet)
        {
            var parts = entry.Split('=');
            if (parts.Length != 2)
            {
                return [];
            }

            var address = Clean(parts[1]);
            var forWhom = parts[0];
            if (string.Equals(forWhom, "all", StringComparison.OrdinalIgnoreCase))
            {
                return [new PublishedAddress("all", address)];
            }

            if (string.Equals(forWhom, "external", StringComparison.OrdinalIgnoreCase)
                || string.Equals(forWhom, "internal", StringComparison.OrdinalIgnoreCase))
            {
                published.Add(new PublishedAddress(forWhom.ToLowerInvariant(), address));
            }
            else if (TryParseNetwork(forWhom, out var network, out var prefix))
            {
                published.Add(new PublishedAddress(Cidr(network, prefix), address));
            }
            else if (interfaces.FirstOrDefault(i => string.Equals(i.Interface, forWhom, StringComparison.OrdinalIgnoreCase)) is { } named)
            {
                published.Add(new PublishedAddress(named.Interface, address));
            }
        }

        return published;
    }

    /// <summary>
    /// The IPv4 networks the server has an address on, each with that address: everything but loopback, link-local
    /// addresses, the Tailscale range (<see cref="Tailscale"/>), bridges to containers and virtual machines on this
    /// computer (<see cref="IsBridge"/>). In a container, these are the container's own.
    ///
    /// Jellyfin's own list of virtual interfaces to ignore (<c>VirtualInterfaceNames</c>) is not used: it is for what
    /// Jellyfin listens on, and its default, <c>veth</c> compared in any case, also takes Windows' <c>vEthernet</c>.
    /// </summary>
    public static IReadOnlyList<LocalNetwork> LocalNetworks(IReadOnlyList<InterfaceAddress> interfaces) =>
        interfaces
            .Where(i => i.Address.AddressFamily == AddressFamily.InterNetwork && i.PrefixLength is >= 0 and <= 32)
            .Where(i => !IPAddress.IsLoopback(i.Address) && !Within(i.Address, IPAddress.Parse("169.254.0.0"), 16)
                && !Within(i.Address, TailscaleRange.Network, TailscaleRange.Prefix) && !i.Address.Equals(IPAddress.Any))
            .Where(i => !IsBridge(i.Interface))
            .Select(i => new LocalNetwork(Cidr(Mask(i.Address, i.PrefixLength), i.PrefixLength), i.Address.ToString(), i.Interface))
            .Distinct()
            .ToList();

    /// <summary>
    /// The server's Tailscale address: an IPv4 address in 100.64.0.0/10 on Tailscale's own interface (<c>tailscale0</c>,
    /// <c>Tailscale</c> on Windows), or else on an interface of that one address alone (<c>/32</c>), as Tailscale's
    /// tunnel is on macOS. An address in that range on an ordinary network is carrier-grade NAT, not Tailscale.
    /// </summary>
    public static IPAddress? Tailscale(IReadOnlyList<InterfaceAddress> interfaces)
    {
        var candidates = interfaces
            .Where(i => i.Address.AddressFamily == AddressFamily.InterNetwork && Within(i.Address, TailscaleRange.Network, TailscaleRange.Prefix))
            .ToList();
        return (candidates.FirstOrDefault(i => i.Interface.Contains("tailscale", StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault(i => i.PrefixLength == 32))?.Address;
    }

    /// <summary>
    /// The server on its tailnet as Tailscale itself gives it: none unless Tailscale is connected with an IPv4 address.
    /// It is in userspace mode when it says it has no network interface; a Tailscale too old to say is in userspace mode
    /// when no interface holds its address.
    /// </summary>
    public static TailscaleAddress? Tailscale(TailscaleState asked, IReadOnlyList<InterfaceAddress> interfaces)
    {
        if (!asked.Running || asked.Address is null)
        {
            return null;
        }

        var userspace = asked.Tun is { } tun ? !tun : !interfaces.Any(i => i.Address.ToString() == asked.Address);
        return new TailscaleAddress(asked.Address, asked.Name, userspace);
    }

    /// <summary>
    /// The name a reverse lookup of the Tailscale address gave, when it is a MagicDNS name (<c>jrdisk.tail1234.ts.net</c>):
    /// anything else, the machine's name on its own network for one, is not the server's name on the tailnet.
    /// </summary>
    public static string? MagicDnsName(string? name)
    {
        var trimmed = name?.Trim().TrimEnd('.');
        return trimmed is { Length: > 7 } && trimmed.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)
            && !IPAddress.TryParse(trimmed, out _) ? trimmed.ToLowerInvariant() : null;
    }

    /// <summary>
    /// Whether an interface is a bridge to containers or virtual machines on this computer: by the beginning of its name
    /// (<see cref="BridgePrefixes"/>, <see cref="WindowsBridgePrefixes"/>); and on macOS, a <c>bridge</c> numbered from
    /// 100, which is how its virtualisation framework names the networks it makes for virtual machines and containers
    /// (OrbStack, Docker Desktop, UTM). <c>bridge0</c> is Thunderbolt Bridge, a real network.
    /// </summary>
    public static bool IsBridge(string name)
    {
        if (BridgePrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal))
            || WindowsBridgePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return name.StartsWith("bridge", StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 100;
    }

    /// <summary>
    /// A network as Jellyfin's settings write one: <c>192.168.4.0/24</c>, or an address alone, which is that address.
    /// Lenient where Jellyfin 12 is not: an address with bits beyond its prefix (<c>192.168.4.10/24</c>) is its network.
    /// </summary>
    public static bool TryParseNetwork(string value, out IPAddress network, out int prefix)
    {
        network = IPAddress.None;
        prefix = 0;
        var text = value.AsSpan().Trim();
        var slash = text.IndexOf('/');
        if (!IPAddress.TryParse(slash < 0 ? text : text[..slash], out var address))
        {
            return false;
        }

        var bits = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (slash < 0)
        {
            prefix = bits;
        }
        else if (!int.TryParse(text[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix > bits)
        {
            return false;
        }

        network = Mask(address, prefix);
        return true;
    }

    public static bool Within(IPAddress address, IPAddress network, int prefix) =>
        address.AddressFamily == network.AddressFamily && Mask(address, prefix).Equals(Mask(network, prefix));

    private static string Cidr(IPAddress network, int prefix) => $"{network}/{prefix}";

    private static string Clean(string address) => address.Trim().TrimEnd('/');

    private static IPAddress Mask(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var keep = Math.Clamp(prefix - (i * 8), 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - keep));
        }

        return new IPAddress(bytes);
    }
}
