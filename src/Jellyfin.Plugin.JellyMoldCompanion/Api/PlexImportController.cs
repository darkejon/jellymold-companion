using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Jellyfin.Plugin.JellyMoldCompanion.Jellyfin;
using JellyMoldCompanion.Import;
using JellyMoldCompanion.Recording;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyMoldCompanion.Api;

/// <summary>
/// Signing in with Plex and choosing what to bring over, for a household's import from a Plex server (design §8.7).
/// Admins only. The import itself is <c>POST /Imports/plex/Preview</c>, then Commit, as every import is.
///
/// Nothing here returns the Plex token, or puts it in a message.
/// </summary>
[ApiController]
[Authorize]
[Route("JellyMold/v1/Imports/Plex")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class PlexImportController : CompanionControllerBase
{
    private readonly PlexSignIn _plex;
    private readonly CompanionService _companion;

    public PlexImportController(PlexSignIn plex, CompanionService companion)
    {
        _plex = plex;
        _companion = companion;
    }

    /// <summary>Whether this server is signed in to Plex, and if so the Plex servers the account owns.</summary>
    [HttpGet]
    public async Task<ActionResult<object>> State() => await AsAdmin(async () =>
    {
        if (!_plex.SignedIn)
        {
            return new { SignedIn = false, Servers = Array.Empty<object>() };
        }

        var servers = await _plex.Servers(HttpContext.RequestAborted).ConfigureAwait(false);
        return new
        {
            SignedIn = true,
            Servers = servers.Where(s => s.Owned).Select(s => new { s.Id, s.Name }).ToList(),
            SharedServers = servers.Count(s => !s.Owned),
        };
    }).ConfigureAwait(false);

    /// <summary>A sign-in code: open <c>Page</c> in a new tab, then check the code until it has been used.</summary>
    [HttpPost("SignIn")]
    public async Task<ActionResult<object>> SignIn() => await AsAdmin(async () =>
    {
        var (pin, page) = await _plex.Start(HttpContext.RequestAborted).ConfigureAwait(false);
        return new { PinId = pin.Id, Page = page, pin.ExpiresAt };
    }).ConfigureAwait(false);

    /// <summary>Whether the code has been used on Plex's page yet. A POST: once it has, this server is signed in.</summary>
    [HttpPost("SignIn/{pinId}/Check")]
    public async Task<ActionResult<object>> CheckSignIn([FromRoute, Required] long pinId) => await AsAdmin(async () =>
    {
        var (signedIn, expired) = await _plex.Check(pinId, HttpContext.RequestAborted).ConfigureAwait(false);
        return new { SignedIn = signedIn, Expired = expired };
    }).ConfigureAwait(false);

    /// <summary>Forgets the Plex sign-in and everything read with it, and ends it at Plex.</summary>
    [HttpPost("SignOut")]
    public async Task<ActionResult<object>> SignOutOfPlex() => await AsAdmin(async () =>
    {
        await _plex.SignOut(HttpContext.RequestAborted).ConfigureAwait(false);
        return new { SignedIn = false };
    }).ConfigureAwait(false);

    /// <summary>
    /// A Plex server's accounts that have plays, each with the person here it would go to: whoever has the same name,
    /// or nobody. Reads the server's whole history the first time, which can take a minute on a big one.
    /// </summary>
    [HttpGet("Servers/{serverId}/Accounts")]
    public async Task<ActionResult<object>> Accounts([FromRoute, Required, StringLength(100)] string serverId) => await AsAdmin(async () =>
    {
        var server = await _plex.Open(serverId, HttpContext.RequestAborted).ConfigureAwait(false);
        var counts = server.Plays.Where(p => p.Type is "movie" or "episode").GroupBy(p => p.AccountId).ToDictionary(g => g.Key, g => g.Count());
        var named = server.Accounts.ToDictionary(a => a.Id, a => a.Name);
        var withPlays = counts.Keys.Select(id => new PlexAccount(id, named.GetValueOrDefault(id) ?? string.Empty)).ToList();
        var people = _companion.Host.Everyone();
        var suggested = PlexSource.SuggestPairs(withPlays, people);
        return new
        {
            Server = server.Server.Name,
            Plays = server.Plays.Count,
            Accounts = withPlays
                .OrderByDescending(a => counts[a.Id])
                .Select(a => new
                {
                    AccountId = a.Id,
                    Name = a.Name.Length > 0 ? a.Name : "Plex account " + a.Id,
                    Plays = counts[a.Id],
                    UserId = suggested.TryGetValue(a.Id, out var person) ? person.Id : (Guid?)null,
                })
                .ToList(),
            People = people.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => new { p.Id, p.Name }).ToList(),
        };
    }).ConfigureAwait(false);

    private async Task<ActionResult<object>> AsAdmin(Func<Task<object>> action)
    {
        if (!CallerIsAdmin)
        {
            return Problem(StatusCodes.Status403Forbidden, "Only an administrator can import from Plex.");
        }

        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (ImportException e)
        {
            return Problem(StatusCodes.Status400BadRequest, e.Message);
        }
    }
}
