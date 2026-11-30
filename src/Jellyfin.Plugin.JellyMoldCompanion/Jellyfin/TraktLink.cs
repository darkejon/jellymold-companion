using JellyMoldCompanion.Model;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyMoldCompanion.Jellyfin;

/// <summary>
/// Whether Jellyfin's Trakt plugin is running here, and whether a person has linked their Trakt account to it (design
/// §16 idea 17), for <c>/Info</c>: the Trakt plugin's own calls that say so are for admins only, and an app sending a
/// rating to Trakt through it needs to know.
///
/// Read from the Trakt plugin's settings as it holds them in memory, by reflection (<see cref="TraktSettings"/>): the
/// plugin is not referenced, so any version or none can be installed. The token is only tested for being there — never
/// kept, copied, logged or returned. A Trakt plugin whose settings take another shape answers "don't know" (null).
/// </summary>
public sealed class TraktLink
{
    /// <summary>The Trakt plugin's id, the same in every version (its <c>build.yaml</c>).</summary>
    public static readonly Guid TraktPluginId = Guid.Parse("4fe3201e-d6ae-4f2e-8917-e12bda571281");

    private readonly IPluginManager _plugins;
    private readonly ILogger<TraktLink> _logger;
    private int _warned;

    public TraktLink(IPluginManager plugins, ILogger<TraktLink> logger)
    {
        _plugins = plugins;
        _logger = logger;
    }

    /// <param name="Installed">The Trakt plugin is loaded and running, so its calls answer.</param>
    /// <param name="Linked">The person has linked their Trakt account to it; null when that cannot be told (no person
    /// signed in, or a Trakt plugin whose settings this does not know).</param>
    public sealed record Status(bool Installed, bool? Linked);

    public Status For(Guid? userId)
    {
        var running = _plugins.Plugins
            .Where(p => p.Id == TraktPluginId && p.Instance is not null)
            .Where(p => p.Manifest.Status is PluginStatus.Active or PluginStatus.Restart)
            .Select(p => p.Instance)
            .FirstOrDefault();
        if (running is null)
        {
            return new Status(false, false);
        }

        return new Status(true, userId is { } id && id != Guid.Empty ? Linked(running, id) : null);
    }

    private bool? Linked(IPlugin plugin, Guid userId)
    {
        var linked = TraktSettings.IsLinked((plugin as IHasPluginConfiguration)?.Configuration, userId, out var unknown);
        return unknown is null ? linked : Unknown(unknown);
    }

    private bool? Unknown(string why)
    {
        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            _logger.LogWarning("JellyMold Companion cannot tell who is linked to Trakt from this version of the Trakt plugin: {Why}", why);
        }

        return null;
    }
}
