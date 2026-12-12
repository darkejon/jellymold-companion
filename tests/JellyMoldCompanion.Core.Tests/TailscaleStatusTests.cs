using System.Net;
using System.Net.Sockets;
using System.Text;
using JellyMoldCompanion.Network;

namespace JellyMoldCompanion.Tests;

/// <summary>
/// The server's Tailscale address and name, asked of Tailscale itself (design §19 decision 33): what its status says,
/// how that sits with the interfaces, and asking it over a real socket, with a stand-in for tailscaled at the other end.
/// </summary>
public class TailscaleStatusTests
{
    /// <summary>A Synology under DSM 7 without <c>configure-host</c>, as <c>localapi/v0/status?peers=false</c> gives it.</summary>
    private const string SynologyUserspace = """
        {
        	"Version": "1.84.0-t1234567-gabcdef",
        	"TUN": false,
        	"BackendState": "Running",
        	"HaveNodeKey": true,
        	"AuthURL": "",
        	"TailscaleIPs": ["100.101.102.103", "fd7a:115c:a1e0::6f01:6667"],
        	"Self": {
        		"ID": "nX9kQ2CNTRL",
        		"PublicKey": "nodekey:0000000000000000000000000000000000000000000000000000000000000000",
        		"HostName": "JRDisk",
        		"DNSName": "jrdisk.tail1234.ts.net.",
        		"OS": "linux",
        		"UserID": 123456,
        		"TailscaleIPs": ["100.101.102.103", "fd7a:115c:a1e0::6f01:6667"],
        		"Online": true
        	},
        	"Health": [],
        	"MagicDNSSuffix": "tail1234.ts.net",
        	"CurrentTailnet": { "Name": "someone@example.com", "MagicDNSSuffix": "tail1234.ts.net", "MagicDNSEnabled": true },
        	"CertDomains": ["jrdisk.tail1234.ts.net"],
        	"Peer": null,
        	"User": { "123456": { "ID": 123456, "LoginName": "someone@example.com", "DisplayName": "Someone" } }
        }
        """;

    private static InterfaceAddress At(string name, string address, int prefix) => new(name, IPAddress.Parse(address), prefix);

    /// <summary>JRDisk as Jellyfin saw it on 2026-12-11: its network and an outgoing VPN, no interface for Tailscale.</summary>
    private static readonly InterfaceAddress[] JRDisk =
    [
        At("lo", "127.0.0.1", 8), At("eth1", "192.168.4.126", 22), At("tun0", "10.100.0.2", 22),
    ];

    private static readonly NetworkSettings Settings = new(true, [], null, null, [], [], false, true, false);

    // — What the status says —

    [Fact]
    public void ARunningTailscaleGivesItsAddressAndName()
    {
        var state = TailscaleStatus.Parse(SynologyUserspace);
        Assert.Equal(new TailscaleState(true, "100.101.102.103", "jrdisk.tail1234.ts.net", false), state);
    }

    [Theory]
    [InlineData("NeedsLogin")]
    [InlineData("Stopped")]
    [InlineData("Starting")]
    [InlineData("NoState")]
    public void ATailscaleThatIsNotConnectedHasNoAddress(string backend)
    {
        var state = TailscaleStatus.Parse($$"""{ "TUN": true, "BackendState": "{{backend}}", "TailscaleIPs": null, "Self": null }""");
        Assert.Equal(new TailscaleState(false, null, null, true), state);
    }

    [Fact]
    public void ATailscaleTooOldToSayWhetherItHasAnInterfaceSaysNothingOfIt()
    {
        var state = TailscaleStatus.Parse("""{ "BackendState": "Running", "TailscaleIPs": ["100.88.1.2"] }""");
        Assert.Equal(new TailscaleState(true, "100.88.1.2", null, null), state);
    }

    [Fact]
    public void OnlyAnIPv4AddressIsTheServersAddress()
    {
        var state = TailscaleStatus.Parse("""{ "BackendState": "Running", "Self": { "TailscaleIPs": ["fd7a:115c:a1e0::1"] } }""");
        Assert.Equal(new TailscaleState(true, null, null, null), state);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{ "BackendState": 6 }""")]
    [InlineData("""{ "message": "status access denied" }""")]
    public void AnythingElseIsNotAStatus(string json) => Assert.Null(TailscaleStatus.Parse(json));

    // — With the interfaces —

    [Fact]
    public void OnASynologyWithoutConfigureHostTailscaleIsFoundAndInUserspace()
    {
        var info = RemoteAccess.Describe(Settings, JRDisk, false, TailscaleStatus.Parse(SynologyUserspace));
        Assert.Equal(new TailscaleAddress("100.101.102.103", "jrdisk.tail1234.ts.net", Userspace: true), info.Tailscale);
        Assert.Equal(["eth1", "tun0"], info.LocalNetworks.Select(n => n.Interface));
    }

    [Fact]
    public void WithItsOwnInterfaceTailscaleIsNotInUserspace()
    {
        var asked = new TailscaleState(true, "100.101.102.103", "jrdisk.tail1234.ts.net", true);
        var info = RemoteAccess.Describe(Settings, [.. JRDisk, At("tailscale0", "100.101.102.103", 32)], false, asked);
        Assert.False(info.Tailscale?.Userspace);

        // Tailscale's word stands over what the interfaces show: a container given the computer's Tailscale socket
        // sees none of the computer's interfaces.
        Assert.False(RemoteAccess.Describe(Settings, JRDisk, true, asked).Tailscale?.Userspace);
    }

    [Fact]
    public void ATailscaleTooOldToSayIsInUserspaceWhenNoInterfaceHoldsItsAddress()
    {
        var asked = new TailscaleState(true, "100.101.102.103", null, null);
        Assert.True(RemoteAccess.Tailscale(asked, JRDisk)?.Userspace);
        Assert.False(RemoteAccess.Tailscale(asked, [.. JRDisk, At("tailscale0", "100.101.102.103", 32)])?.Userspace);
    }

    [Fact]
    public void WhenTailscaleSaysItIsNotConnectedAnInterfaceInItsRangeIsNotTakenForIt()
    {
        var info = RemoteAccess.Describe(Settings, [.. JRDisk, At("tailscale0", "100.101.102.103", 32)], false,
            new TailscaleState(false, null, null, true));
        Assert.Null(info.Tailscale);
    }

    [Fact]
    public void WhenNoTailscaleAnswersItsInterfaceIsLookedForAsBefore()
    {
        var info = RemoteAccess.Describe(Settings, [.. JRDisk, At("tailscale0", "100.101.102.103", 32)], false);
        Assert.Equal(new TailscaleAddress("100.101.102.103", null, Userspace: false), info.Tailscale);
    }

    // — Asking over the socket —

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    /// <summary>A folder short enough for a socket's path (104 bytes on macOS), removed afterwards.</summary>
    private sealed class Folder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "jmc-" + Guid.NewGuid().ToString("N")[..8]);

        public Folder() => Directory.CreateDirectory(Path);

        public string Socket => System.IO.Path.Combine(Path, "tailscaled.sock");

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    /// <summary>A stand-in for tailscaled: answers each request with what it is given, or never, and keeps the last request.</summary>
    private sealed class FakeTailscale : IDisposable
    {
        private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly CancellationTokenSource _stop = new();

        public FakeTailscale(string path, string? response)
        {
            _listener.Bind(new UnixDomainSocketEndPoint(path));
            _listener.Listen();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        using var connection = await _listener.AcceptAsync(_stop.Token);
                        var buffer = new byte[8192];
                        var request = new StringBuilder();
                        while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                        {
                            var read = await connection.ReceiveAsync(buffer, SocketFlags.None, _stop.Token);
                            if (read == 0)
                            {
                                break;
                            }

                            request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                        }

                        Request = request.ToString();
                        if (response is null)
                        {
                            await Task.Delay(Timeout.Infinite, _stop.Token);
                        }

                        await connection.SendAsync(Encoding.UTF8.GetBytes(response!), SocketFlags.None, _stop.Token);
                        connection.Shutdown(SocketShutdown.Both);
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                }
            });
        }

        public string? Request { get; private set; }

        public static string Answer(int status, string body) =>
            $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Forbidden")}\r\nContent-Type: application/json\r\n"
            + $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Dispose();
        }
    }

    [Fact]
    public async Task TailscaleIsAskedForItsStatusAsItsOwnToolsAskIt()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new Folder();
        using var tailscale = new FakeTailscale(folder.Socket, FakeTailscale.Answer(200, SynologyUserspace));
        var reading = await TailscaleStatus.ReadAsync([folder.Socket], Limit, CancellationToken.None);

        Assert.Equal(new TailscaleReading(new TailscaleState(true, "100.101.102.103", "jrdisk.tail1234.ts.net", false), folder.Socket, null), reading);
        Assert.StartsWith("GET /localapi/v0/status?peers=false HTTP/1.1\r\n", tailscale.Request, StringComparison.Ordinal);
        Assert.Contains("\r\nHost: local-tailscaled.sock\r\n", tailscale.Request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Origin:", tailscale.Request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Referer:", tailscale.Request, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NoFolderIsNoTailscale()
    {
        var reading = await TailscaleStatus.ReadAsync(["/nonexistent-jmc/tailscaled.sock"], Limit, CancellationToken.None);
        Assert.Equal(TailscaleReading.None, reading);
    }

    [Fact]
    public async Task AFolderWithNoSocketIsATailscaleNotRunningAndSaysNothing()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new Folder();
        Assert.Equal(TailscaleReading.None, await TailscaleStatus.ReadAsync([folder.Socket], Limit, CancellationToken.None));
    }

    [Fact]
    public async Task ASocketNobodyListensOnIsAProblemForTheLog()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // A socket that is there with nothing listening, as a stuck tailscaled leaves it. Kept open: .NET removes the
        // file of a socket it bound when that socket is closed.
        using var folder = new Folder();
        using var left = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        left.Bind(new UnixDomainSocketEndPoint(folder.Socket));

        var reading = await TailscaleStatus.ReadAsync([folder.Socket], Limit, CancellationToken.None);
        Assert.Null(reading.State);
        Assert.Equal(folder.Socket, reading.Socket);
        Assert.Equal(nameof(SocketError.ConnectionRefused), reading.Problem);
    }

    [Fact]
    public async Task ASocketJellyfinMayNotOpenIsAProblemForTheLog()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new Folder();
        using var tailscale = new FakeTailscale(folder.Socket, FakeTailscale.Answer(200, SynologyUserspace));
        File.SetUnixFileMode(folder.Socket, UnixFileMode.None);

        var reading = await TailscaleStatus.ReadAsync([folder.Socket], Limit, CancellationToken.None);
        Assert.Null(reading.State);
        Assert.Equal(nameof(SocketError.AccessDenied), reading.Problem);
    }

    [Fact]
    public async Task ARefusalIsAProblemForTheLog()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new Folder();
        using var tailscale = new FakeTailscale(folder.Socket, FakeTailscale.Answer(403, "status access denied\n"));
        var reading = await TailscaleStatus.ReadAsync([folder.Socket], Limit, CancellationToken.None);
        Assert.Equal(new TailscaleReading(null, folder.Socket, "it answered 403"), reading);
    }

    [Fact]
    public async Task ATailscaleThatNeverAnswersIsGivenUpOnWithinTheLimit()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new Folder();
        using var tailscale = new FakeTailscale(folder.Socket, response: null);
        var started = DateTimeOffset.UtcNow;
        var reading = await TailscaleStatus.ReadAsync([folder.Socket], TimeSpan.FromMilliseconds(300), CancellationToken.None);

        Assert.Equal(new TailscaleReading(null, folder.Socket, "no answer in time"), reading);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task TheFirstTailscaleThatAnswersIsTheOne()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var refusing = new Folder();
        using var answering = new Folder();
        using var first = new FakeTailscale(refusing.Socket, FakeTailscale.Answer(403, "status access denied\n"));
        using var second = new FakeTailscale(answering.Socket, FakeTailscale.Answer(200, SynologyUserspace));

        var reading = await TailscaleStatus.ReadAsync(["/nonexistent-jmc/tailscaled.sock", refusing.Socket, answering.Socket], Limit, CancellationToken.None);
        Assert.Equal(answering.Socket, reading.Socket);
        Assert.Equal("100.101.102.103", reading.State?.Address);
    }
}
