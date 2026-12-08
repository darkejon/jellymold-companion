using System.Net.Mime;
using JellyMoldCompanion.Lookup;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyMoldCompanion.Api;

/// <summary>
/// Films and shows outside the library, found through the server's own TMDb metadata provider, so a person can rate
/// something they watched elsewhere with no Seerr and no TMDB key in their app (decided 2026-12-08, design §19). Any
/// signed-in person may search; nothing is kept. Listed in <c>/Info</c>'s features as <c>titleSearch</c>.
/// </summary>
[ApiController]
[Authorize]
[Route("JellyMold/v1")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class TitlesController : CompanionControllerBase
{
    private readonly global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.TitleLookup _titles;

    public TitlesController(global::Jellyfin.Plugin.JellyMoldCompanion.Jellyfin.TitleLookup titles) => _titles = titles;

    /// <summary>
    /// Films and shows whose names match <paramref name="term"/>, from TMDB. 400 for a term under 2 characters or over
    /// 200, or <paramref name="types"/> other than <c>Movie</c>, <c>Series</c> or both; 503 when TMDB could not be asked.
    /// </summary>
    /// <param name="term">What to search for.</param>
    /// <param name="types"><c>Movie</c>, <c>Series</c>, or both, comma-separated. Both when left out.</param>
    /// <param name="limit">At most this many, 1 to 50. 20 when left out.</param>
    [HttpGet("Titles/Search")]
    public async Task<ActionResult<object>> Search([FromQuery] string? term, [FromQuery] string? types, [FromQuery] int? limit)
    {
        if (TitleSearch.Parse(term, types, limit, out var problem) is not { } query)
        {
            return Problem(StatusCodes.Status400BadRequest, problem!);
        }

        try
        {
            return new { Items = await TitleSearch.SearchAsync(_titles, query, HttpContext.RequestAborted).ConfigureAwait(false) };
        }
        catch (TitleSourceUnavailableException)
        {
            return Unavailable();
        }
    }

    /// <summary>
    /// A show's seasons as TMDB lists them, numbered from 1, specials left out. 404 when TMDB has no show by that id;
    /// 503 when TMDB could not be asked.
    /// </summary>
    /// <param name="tmdbId">The show's TMDb id: <c>ProviderIds.Tmdb</c> of a <c>Series</c> from the search.</param>
    [HttpGet("Titles/Series/{tmdbId}/Seasons")]
    public async Task<ActionResult<object>> Seasons([FromRoute] string tmdbId)
    {
        if (TitleSearch.TmdbId(tmdbId) is not { } id)
        {
            return Problem(StatusCodes.Status400BadRequest, "A show's TMDb id is a whole number.");
        }

        try
        {
            return await TitleSearch.SeasonsAsync(_titles, id, HttpContext.RequestAborted).ConfigureAwait(false) is { } seasons
                ? new { Items = seasons }
                : Problem(StatusCodes.Status404NotFound, "TMDB has no show by that id.");
        }
        catch (TitleSourceUnavailableException)
        {
            return Unavailable();
        }
    }

    private ObjectResult Unavailable() => Problem(StatusCodes.Status503ServiceUnavailable,
        "TMDB could not be asked just now, through this server's TMDb provider. Try again in a while.");
}
