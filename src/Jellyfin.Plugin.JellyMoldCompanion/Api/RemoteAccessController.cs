using System.Net.Mime;
using JellyMoldCompanion.Network;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyMoldCompanion.Api;

/// <summary>
/// What an app cannot see from outside about reaching this server (decided 2026-12-11, design §19 decision 33), for
/// JellyMold's Remote access page: whether Jellyfin lets in anyone from outside its LAN and who it counts as on it, the
/// addresses it publishes, the networks the server is on, its Tailscale address, and whether it runs in a container.
/// Any signed-in person, as each sets up their own phone; nothing about anyone's account is in it, and nothing is kept.
/// Listed in <c>/Info</c>'s features as <c>remoteAccess</c>.
/// </summary>
[ApiController]
[Authorize]
[Route("JellyMold/v1")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class RemoteAccessController : CompanionControllerBase
{
    private readonly global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.RemoteAccessReader _reader;

    public RemoteAccessController(global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.RemoteAccessReader reader) => _reader = reader;

    [HttpGet("RemoteAccess")]
    public async Task<ActionResult<RemoteAccessInfo>> Get() => await _reader.ReadAsync(HttpContext.RequestAborted).ConfigureAwait(false);
}
