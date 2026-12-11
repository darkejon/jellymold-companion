using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace JellyMoldCompanion.Network;

/// <summary>The computer the server runs on, as the system describes it: its addresses, and whether it is a container.</summary>
public static class ServerNetwork
{
    /// <summary>Every address on every interface that is up, IPv4 and IPv6, as Jellyfin lists them for itself.</summary>
    public static IReadOnlyList<InterfaceAddress> Interfaces()
    {
        var found = new List<InterfaceAddress>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(a => a.OperationalStatus == OperationalStatus.Up))
        {
            try
            {
                found.AddRange(adapter.GetIPProperties().UnicastAddresses
                    .Where(u => u.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                    .Select(u => new InterfaceAddress(adapter.Name, u.Address, u.PrefixLength)));
            }
            catch (NetworkInformationException)
            {
                // An interface that cannot be read is left out, as Jellyfin leaves it out.
            }
        }

        return found;
    }

    /// <summary>Whether this process runs in a container (<see cref="Container.Detect"/>).</summary>
    public static bool InContainer() => Container.Detect(File.Exists, ReadSmall, Environment.GetEnvironmentVariable);

    /// <summary>
    /// The start of a file, a quarter of a million characters at most: a container's mount table is short, and a host
    /// with many containers mounted, whose table is long, has none of a container's signs in it.
    /// </summary>
    private static string? ReadSmall(string path)
    {
        try
        {
            using var reader = new StreamReader(path);
            var buffer = new char[1 << 18];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            return new string(buffer, 0, read);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// Whether a process runs in a container. Any one sign is enough, and a computer that is not Linux has none of them:
/// Docker's <c>/.dockerenv</c>; Podman's <c>/run/.containerenv</c>; systemd's <c>/run/systemd/container</c> (LXC,
/// systemd-nspawn); a <c>container</c> or <c>KUBERNETES_SERVICE_HOST</c> environment variable; a container runtime named
/// in <c>/proc/1/cgroup</c> (cgroup v1); or <c>/etc/hostname</c>, <c>/etc/hosts</c> or <c>/etc/resolv.conf</c> mounted
/// over from outside, which every container runtime does and a computer of its own does not (cgroup v2, where
/// <c>/proc/1/cgroup</c> says nothing).
/// </summary>
public static class Container
{
    private static readonly string[] RuntimesInCgroup = ["/docker", "kubepods", "containerd", "libpod", "/lxc"];
    private static readonly string[] FilesMountedIn = ["/etc/hostname", "/etc/hosts", "/etc/resolv.conf"];

    public static bool Detect(Func<string, bool> exists, Func<string, string?> read, Func<string, string?> environment)
    {
        if (exists("/.dockerenv") || exists("/run/.containerenv") || exists("/run/systemd/container"))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(environment("container")) || !string.IsNullOrEmpty(environment("KUBERNETES_SERVICE_HOST")))
        {
            return true;
        }

        if (read("/proc/1/cgroup") is { } cgroup && RuntimesInCgroup.Any(r => cgroup.Contains(r, StringComparison.Ordinal)))
        {
            return true;
        }

        // mountinfo: "id parent major:minor root mount-point options …"; the mount point is the fifth field.
        return read("/proc/self/mountinfo") is { } mounts && mounts.Split('\n')
            .Select(line => line.Split(' '))
            .Any(fields => fields.Length > 4 && FilesMountedIn.Contains(fields[4], StringComparer.Ordinal));
    }
}
