using System.Net;
using JellyMoldCompanion.Network;

namespace JellyMoldCompanion.Tests;

/// <summary>What an app cannot see from outside about reaching the server (design §19 decision 33).</summary>
public class RemoteAccessTests
{
    private static NetworkSettings Settings(
        bool remote = true, string[]? published = null, string? startup = null, string? baseUrl = null,
        string[]? lan = null, string[]? filter = null, bool blocklist = false, bool ipv6 = false) =>
        new(remote, published ?? [], startup, baseUrl, lan ?? [], filter ?? [], blocklist, true, ipv6);

    private static InterfaceAddress At(string name, string address, int prefix) => new(name, IPAddress.Parse(address), prefix);

    /// <summary>The Mac mini the local test server runs on: Wi-Fi, loopback, and OrbStack's two bridges.</summary>
    private static readonly InterfaceAddress[] MacMini =
    [
        At("lo0", "127.0.0.1", 8), At("lo0", "::1", 128), At("en1", "fe80::1c2b:3a4d:5e6f:7081", 64),
        At("en1", "192.168.4.39", 22), At("bridge100", "192.168.139.3", 23), At("bridge101", "192.168.215.0", 24),
    ];

    /// <summary>A NAS running Jellyfin in a container on the host's network: what the container sees is the host's.</summary>
    private static readonly InterfaceAddress[] NasOnHostNetwork =
    [
        At("lo", "127.0.0.1", 8), At("ovs_eth0", "192.168.4.126", 24), At("docker0", "172.17.0.1", 16),
        At("docker-8f2a1c", "172.20.0.1", 16), At("br-51ab0e7d", "172.18.0.1", 16), At("vethd31f0a2", "169.254.12.7", 16),
        At("tailscale0", "100.101.102.103", 32), At("wg0", "10.8.0.1", 24),
    ];

    // — Remote connections —

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemoteAccessIsJellyfinsSetting(bool on) =>
        Assert.Equal(on, RemoteAccess.Describe(Settings(remote: on), MacMini, false).RemoteAccessEnabled);

    [Fact]
    public void NoAddressFilterWhenItListsNothing()
    {
        Assert.Null(RemoteAccess.AddressFilter(Settings()));
        Assert.Null(RemoteAccess.AddressFilter(Settings(filter: [""])));
        Assert.Null(RemoteAccess.AddressFilter(Settings(filter: ["not an address"])));
    }

    [Fact]
    public void TheAddressFilterSaysWhetherItAllowsOrBlocks()
    {
        Assert.Equal("allow", RemoteAccess.AddressFilter(Settings(filter: ["81.2.69.0/24"])));
        Assert.Equal("block", RemoteAccess.AddressFilter(Settings(filter: ["81.2.69.160"], blocklist: true)));
    }

    // — Who counts as on the LAN —

    [Fact]
    public void WithNoLanNetworksSetJellyfinsLanIsThePrivateRanges()
    {
        Assert.Equal(["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"], RemoteAccess.LanNetworks(Settings()));
        Assert.Equal(["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fec0::/10", "fc00::/7"],
            RemoteAccess.LanNetworks(Settings(ipv6: true)));
    }

    [Fact]
    public void LanNetworksSetAreJellyfinsLan()
    {
        var lan = RemoteAccess.LanNetworks(Settings(lan: [" 192.168.4.0/24", "100.64.0.0/10", "192.168.4.20", "!192.168.4.99", "nonsense"]));
        Assert.Equal(["192.168.4.0/24", "100.64.0.0/10", "192.168.4.20/32"], lan);
    }

    [Fact]
    public void LanNetworksJellyfinCannotReadLeaveThePrivateRanges() =>
        Assert.Equal(["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"],
            RemoteAccess.LanNetworks(Settings(lan: ["nonsense", "!192.168.4.99"])));

    [Fact]
    public void ANetworkWithItsHostBitsSetIsItsNetwork()
    {
        Assert.True(RemoteAccess.TryParseNetwork("192.168.4.39/22", out var network, out var prefix));
        Assert.Equal(("192.168.4.0", 22), (network.ToString(), prefix));
        Assert.False(RemoteAccess.TryParseNetwork("192.168.4.0/33", out _, out _));
        Assert.False(RemoteAccess.TryParseNetwork("192.168.4.0/-1", out _, out _));
    }

    // — Published addresses —

    [Fact]
    public void PublishedAddressesSayWhoTheyAreFor()
    {
        var published = RemoteAccess.Published(Settings(published:
        [
            "External=https://jellyfin.example.com/ ", "internal=http://192.168.4.126:8096", "100.64.0.0/10=jrdisk",
            "192.168.9.7=http://nas.lan:8096", "en1=http://mac-mini.local:8096", "eth9=http://nowhere", "nonsense=http://x",
        ]), MacMini);
        Assert.Equal(
        [
            new PublishedAddress("external", "https://jellyfin.example.com"),
            new PublishedAddress("internal", "http://192.168.4.126:8096"),
            new PublishedAddress("100.64.0.0/10", "jrdisk"),
            new PublishedAddress("192.168.9.7/32", "http://nas.lan:8096"),
            new PublishedAddress("en1", "http://mac-mini.local:8096"),
        ], published);
    }

    [Fact]
    public void AnAddressForAllReplacesEveryOther() =>
        Assert.Equal([new PublishedAddress("all", "https://media.example.org")],
            RemoteAccess.Published(Settings(published: ["external=https://a.example.com", "ALL=https://media.example.org", "internal=http://b"]), MacMini));

    [Fact]
    public void AnAddressGivenAtStartupReplacesTheSettings() =>
        Assert.Equal([new PublishedAddress("all", "https://from-docker.example.com")],
            RemoteAccess.Published(Settings(published: ["external=https://a.example.com"], startup: "https://from-docker.example.com/"), MacMini));

    [Theory]
    [InlineData("external https://a.example.com")]
    [InlineData("external=https://a.example.com/?x=1")]
    public void AnEntryJellyfinCannotSplitLeavesNone(string broken) =>
        Assert.Empty(RemoteAccess.Published(Settings(published: ["internal=http://192.168.4.126:8096", broken]), MacMini));

    [Fact]
    public void TheBaseUrlIsGivenOnlyWhenSet()
    {
        Assert.Null(RemoteAccess.Describe(Settings(baseUrl: ""), MacMini, false).BaseUrl);
        Assert.Equal("/jellyfin", RemoteAccess.Describe(Settings(baseUrl: "/jellyfin"), MacMini, false).BaseUrl);
    }

    // — The server's own networks —

    [Fact]
    public void TheMacMinisNetworkIsItsWiFiAlone() =>
        Assert.Equal([new LocalNetwork("192.168.4.0/22", "192.168.4.39", "en1")], RemoteAccess.LocalNetworks(MacMini));

    [Fact]
    public void OnTheHostsNetworkContainerBridgesAndTailscaleAreLeftOut() =>
        Assert.Equal(
            [new LocalNetwork("192.168.4.0/24", "192.168.4.126", "ovs_eth0"), new LocalNetwork("10.8.0.0/24", "10.8.0.1", "wg0")],
            RemoteAccess.LocalNetworks(NasOnHostNetwork));

    [Fact]
    public void InABridgedContainerItsOwnNetworkIsWhatThereIs()
    {
        var info = RemoteAccess.Describe(Settings(), [At("lo", "127.0.0.1", 8), At("eth0", "172.17.0.2", 16)], inContainer: true);
        Assert.Equal([new LocalNetwork("172.17.0.0/16", "172.17.0.2", "eth0")], info.LocalNetworks);
        Assert.Null(info.Tailscale);
        Assert.True(info.InContainer);
    }

    [Fact]
    public void OnWindowsAHyperVSwitchOnTheRealNetworkIsKept()
    {
        // Jellyfin's own default list of virtual interfaces ("veth", in any case) would take this one.
        InterfaceAddress[] machine = [At("vEthernet (External Switch)", "192.168.1.20", 24), At("vEthernet (WSL)", "172.28.96.1", 20)];
        Assert.Equal(["vEthernet (External Switch)"], RemoteAccess.LocalNetworks(machine).Select(n => n.Interface));
    }

    [Theory]
    [InlineData("docker0", true)]
    [InlineData("br-51ab0e7d", true)]
    [InlineData("veth9a1", true)]
    [InlineData("virbr0", true)]
    [InlineData("bridge100", true)]
    [InlineData("bridge0", false)]
    [InlineData("bridge", false)]
    [InlineData("vEthernet (WSL (Hyper-V firewall))", true)]
    [InlineData("vEthernet (Default Switch)", true)]
    [InlineData("vEthernet (External Switch)", false)]
    [InlineData("VirtualBox Host-Only Network", true)]
    [InlineData("VMware Network Adapter VMnet8", true)]
    [InlineData("Docker", false)]
    [InlineData("eth0", false)]
    [InlineData("en0", false)]
    [InlineData("Ethernet", false)]
    public void BridgesToContainersAndVirtualMachinesAreKnownByName(string name, bool bridge) =>
        Assert.Equal(bridge, RemoteAccess.IsBridge(name));

    // — Tailscale —

    [Fact]
    public void TailscalesOwnInterfaceGivesItsAddress() =>
        Assert.Equal("100.101.102.103", RemoteAccess.Describe(Settings(), NasOnHostNetwork, true).Tailscale?.Address);

    [Fact]
    public void OnMacOSTailscaleIsATunnelOfOneAddress() =>
        Assert.Equal(IPAddress.Parse("100.88.1.2"), RemoteAccess.Tailscale([.. MacMini, At("utun4", "100.88.1.2", 32)]));

    [Fact]
    public void OnWindowsTailscaleIsNamed() =>
        Assert.Equal(IPAddress.Parse("100.88.1.2"), RemoteAccess.Tailscale([At("Ethernet", "192.168.1.5", 24), At("Tailscale", "100.88.1.2", 10)]));

    [Fact]
    public void CarrierGradeNatIsNotTailscaleAndNotALocalNetwork()
    {
        InterfaceAddress[] router = [At("eth0", "100.70.1.5", 22), At("eth1", "192.168.1.1", 24)];
        Assert.Null(RemoteAccess.Tailscale(router));
        Assert.Equal(["eth1"], RemoteAccess.LocalNetworks(router).Select(n => n.Interface));
    }

    [Fact]
    public void WithNoTailscaleThereIsNone() => Assert.Null(RemoteAccess.Describe(Settings(), MacMini, false).Tailscale);

    [Theory]
    [InlineData("jrdisk.tail1234.ts.net.", "jrdisk.tail1234.ts.net")]
    [InlineData("JRDisk.Tail1234.ts.net", "jrdisk.tail1234.ts.net")]
    [InlineData("Mac-mini.local", null)]
    [InlineData("100.101.102.103", null)]
    [InlineData(".ts.net", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlyAMagicDnsNameIsTheServersNameOnTheTailnet(string? looked, string? name) =>
        Assert.Equal(name, RemoteAccess.MagicDnsName(looked));

    // — Containers —

    private static bool Detect(string[]? files = null, Dictionary<string, string>? contents = null, Dictionary<string, string>? env = null) =>
        Container.Detect(p => files?.Contains(p) == true, p => contents?.GetValueOrDefault(p), v => env?.GetValueOrDefault(v));

    [Fact]
    public void AComputerOfItsOwnIsNotAContainer()
    {
        Assert.False(Detect());
        Assert.False(Detect(contents: new() { ["/proc/1/cgroup"] = "0::/init.scope\n" }));
    }

    [Theory]
    [InlineData("/.dockerenv")]
    [InlineData("/run/.containerenv")]
    [InlineData("/run/systemd/container")]
    public void AContainerRuntimesFileSaysSo(string file) => Assert.True(Detect(files: [file]));

    [Theory]
    [InlineData("container")]
    [InlineData("KUBERNETES_SERVICE_HOST")]
    public void AContainersEnvironmentSaysSo(string variable) => Assert.True(Detect(env: new() { [variable] = "podman" }));

    [Fact]
    public void ARuntimeInCgroupV1SaysSo() =>
        Assert.True(Detect(contents: new() { ["/proc/1/cgroup"] = "12:pids:/docker/aba0b77a0c06\n11:memory:/docker/aba0b77a0c06\n" }));

    [Fact]
    public void HostFilesMountedInSaySoUnderCgroupV2()
    {
        // Read from the Docker test server's own mount table (OrbStack, cgroup v2, where /proc/1/cgroup is "0::/").
        const string inside = "252 126 0:53 / / rw,relatime - overlay overlay rw\n"
            + "264 252 0:38 /docker/containers/aba0b77a0c06/hostname /etc/hostname rw,noatime - btrfs /dev/vdb1 rw\n";
        Assert.True(Detect(contents: new() { ["/proc/1/cgroup"] = "0::/", ["/proc/self/mountinfo"] = inside }));
    }

    [Fact]
    public void AHostRunningContainersIsNotOne()
    {
        // A Docker host's own mount table lists its containers' mounts, but none over its own /etc.
        const string host = "22 1 8:1 / / rw,relatime - ext4 /dev/sda1 rw\n"
            + "301 22 0:51 / /var/lib/docker/containers/aba0b77a0c06/mounts/shm rw - tmpfs shm rw\n"
            + "302 22 0:52 / /var/lib/docker/overlay2/4f1e/merged rw - overlay overlay rw\n";
        Assert.False(Detect(contents: new() { ["/proc/1/cgroup"] = "0::/init.scope", ["/proc/self/mountinfo"] = host }));
    }
}
