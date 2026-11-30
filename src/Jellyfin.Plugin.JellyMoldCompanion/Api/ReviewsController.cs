using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using JellyMoldCompanion.Api;
using JellyMoldCompanion.AppData;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyMoldCompanion.Api;

/// <summary>
/// Each person's own ratings and short reviews of films, episodes and series (design §16 idea 17): theirs alone, kept
/// on their own server whatever device or app they use next. Only the person writes their reviews; an admin may read
/// anyone's with <c>UserId</c>, as with the rest of their data. Listed in <c>/Info</c>'s features as <c>reviews</c>.
///
/// Not "Ratings": <c>/Items/{itemId}/Ratings</c> is other sites' ratings, from MDBList (idea 13).
/// </summary>
[ApiController]
[Authorize]
[Route("JellyMold/v1")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class ReviewsController : CompanionControllerBase
{
    private const int MaxPage = 500;

    private readonly CompanionService _companion;

    public ReviewsController(CompanionService companion) => _companion = companion;

    /// <param name="Rating">1 to 10: half stars × 2, so 7 is three and a half stars.</param>
    /// <param name="Text">A few words, or null: one paragraph (line breaks become spaces), at most 700 characters.</param>
    /// <param name="RatedAt">When the person rated it, by their device's clock, in UTC. Now when left out.</param>
    public sealed record ReviewRequest(int? Rating, string? Text, DateTime? RatedAt);

    /// <summary>The person's review of an item. 404 when there is none. Works for items gone from the library.</summary>
    [HttpGet("Items/{itemId}/Review")]
    public ActionResult<Review> Get([FromRoute, Required] Guid itemId, [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        return _companion.Queries.Review(user, itemId) is { Deleted: false } review
            ? review
            : Problem(StatusCodes.Status404NotFound, "No review of this.");
    }

    /// <summary>
    /// Rates an item, or rates it again: the rating and words replace the review whole. The answer is the review as the
    /// server now holds it — this one, or a newer rating (or deletion) already here, which wins by <c>RatedAt</c>.
    /// </summary>
    [HttpPut("Items/{itemId}/Review")]
    [Consumes(MediaTypeNames.Application.Json)]
    [RequestSizeLimit(64 * 1024)]
    public async Task<ActionResult<Review>> Put([FromRoute, Required] Guid itemId, [FromBody, Required] ReviewRequest request)
    {
        if (CallerId is not { } user)
        {
            return Problem(StatusCodes.Status400BadRequest, "A review is a person's; an API key has none.");
        }

        var (item, notRateable) = _companion.Host.ReviewSubject(itemId, user);
        if (notRateable is not null)
        {
            return Problem(StatusCodes.Status400BadRequest, notRateable);
        }

        var input = new ReviewInput { Rating = request.Rating, Text = request.Text, RatedAt = Utc(request.RatedAt) };
        return await Answer(user, itemId, s =>
        {
            Reviews.Put(s, user, itemId, item, input, DateTimeOffset.UtcNow);
            return true;
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes the person's review of an item, unless they rated it again after <c>RatedAt</c> (when they deleted it, by
    /// their device's clock; now when left out). A marker stays, so their other devices hear of it. The answer is the
    /// review as the server now holds it: deleted, or a newer rating. 404 when there was never one.
    /// </summary>
    [HttpDelete("Items/{itemId}/Review")]
    public async Task<ActionResult<Review>> Delete([FromRoute, Required] Guid itemId, [FromQuery] DateTime? ratedAt = null)
    {
        if (CallerId is not { } user)
        {
            return Problem(StatusCodes.Status400BadRequest, "A review is a person's; an API key has none.");
        }

        var at = Utc(ratedAt);
        return await Answer(user, itemId, s => Reviews.Delete(s, user, itemId, at, DateTimeOffset.UtcNow)).ConfigureAwait(false);
    }

    /// <summary>
    /// The person's reviews changed since a token, deletions included (<c>Deleted: true</c>) — all of them, in pages, with
    /// no token. As <c>/Store/Changes</c>: call again at once while <c>More</c>; <c>Resync</c> means start again.
    /// </summary>
    [HttpGet("Reviews")]
    public ActionResult<ReviewFeed> Changes([FromQuery] string? since, [FromQuery, Range(1, MaxPage)] int limit = MaxPage,
        [FromQuery] Guid? userId = null)
    {
        if (!TryResolve(userId, out var user, out var refusal))
        {
            return refusal!;
        }

        if (since is { Length: > 200 })
        {
            return Problem(StatusCodes.Status400BadRequest, "That is not a change token.");
        }

        return _companion.Queries.Reviews(user, since, limit);
    }

    /// <summary>A write on the recorder's thread, then the review as it stands. 404 when the write found nothing to act on.</summary>
    private async Task<ActionResult<Review>> Answer(Guid user, Guid itemId, Func<global::JellyMoldCompanion.Storage.HistoryStore, bool> write)
    {
        try
        {
            if (!await _companion.Recording.Write(write).ConfigureAwait(false))
            {
                return Problem(StatusCodes.Status404NotFound, "No review of this to delete.");
            }
        }
        catch (AppDataException e)
        {
            return Problem(e.NotFound ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest, e.Message);
        }
        catch (global::JellyMoldCompanion.Import.ImportException)
        {
            return Problem(StatusCodes.Status503ServiceUnavailable,
                "The plugin's database is not open for writing, so nothing can be saved. Its settings page says why.");
        }

        return _companion.Queries.Review(user, itemId) is { } review
            ? review
            : Problem(StatusCodes.Status404NotFound, "No review of this.");
    }

    private static DateTimeOffset? Utc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Unspecified } v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)),
        { } v => new DateTimeOffset(v.ToUniversalTime()),
    };
}
