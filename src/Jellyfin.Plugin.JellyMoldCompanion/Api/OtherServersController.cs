using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using JellyMoldCompanion.Elsewhere;
using MediaBrowser.Controller;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyMoldCompanion.Api;

/// <summary>
/// What a person watched on other servers, sent by their app so their history is theirs rather than one server's
/// (design §7a). Kept as viewings of their own, counted in the person's stats here, and in <c>/Changes</c> with
/// <c>Source: other-server</c> and the server they came from. Only the person sends their own. Listed in
/// <c>/Info</c>'s features as <c>otherServerHistory</c>.
/// </summary>
[ApiController]
[Authorize]
[Route("JellyMold/v1")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class OtherServersController : CompanionControllerBase
{
    private readonly CompanionService _companion;
    private readonly IServerApplicationHost _server;

    public OtherServersController(CompanionService companion, IServerApplicationHost server)
    {
        _companion = companion;
        _server = server;
    }

    /// <param name="Id">That server's own id (its <c>/System/Info</c> <c>Id</c>).</param>
    /// <param name="Name">Its name, to say where something was watched.</param>
    public sealed record ServerRequest(Guid? Id, string? Name);

    /// <summary>One entry of that server's history: its <c>HistoryEntry</c>, or what the app kept of one.</summary>
    public sealed record EntryRequest(string? Id, TitleInput? Item, string? Kind, string? Status, DateTime? StartedAt,
        DateTime? LastActivityAt, DateTime? CompletedAt, double FurthestSeconds, double ActualSeconds, double? WallSeconds,
        double CreditedSeconds, bool Estimated);

    /// <param name="Removed">Ids of entries that server no longer counts: they stop counting here too.</param>
    public sealed record HistoryRequest(ServerRequest? Server, List<EntryRequest>? Entries, List<string>? Removed);

    /// <summary>
    /// Entries of one other server's history. Sending one again updates it. Answers, in the order sent, what became of
    /// each: <c>Added</c>, <c>Updated</c>, <c>Unchanged</c>, <c>Duplicate</c> (this server already has that viewing,
    /// which counts; this one is kept beside it) or <c>Rejected</c> with a reason. At most 500 entries and removals.
    /// </summary>
    [HttpPost("History/OtherServers")]
    [Consumes(MediaTypeNames.Application.Json)]
    [RequestSizeLimit(8 * 1024 * 1024)]
    public async Task<ActionResult<object>> Post([FromBody, Required] HistoryRequest request)
    {
        if (CallerId is not { } user)
        {
            return Problem(StatusCodes.Status400BadRequest, "A history is a person's; an API key has none.");
        }

        if (request.Server?.Id is not { } serverId || serverId == Guid.Empty)
        {
            return Problem(StatusCodes.Status400BadRequest, "Server.Id is the other server's own id.");
        }

        if (Guid.TryParse(_server.SystemId, out var here) && serverId == here)
        {
            return Problem(StatusCodes.Status400BadRequest, "That is this server: its own history is here already.");
        }

        var entries = request.Entries ?? [];
        var removed = request.Removed ?? [];
        if (entries.Count + removed.Count is 0 or > OtherServerHistory.MaxEntries)
        {
            return Problem(StatusCodes.Status400BadRequest, $"Send 1 to {OtherServerHistory.MaxEntries} entries and removals at a time.");
        }

        if (_companion.Host.Person(user) is not { } person)
        {
            return Problem(StatusCodes.Status400BadRequest, "No such person on this server.");
        }

        var name = request.Server.Name?.Trim() is { Length: > 0 } given ? given[..Math.Min(given.Length, 200)] : null;
        var inputs = entries.Select(e => new OtherServerEntry
        {
            Id = e.Id, Item = e.Item, Kind = e.Kind, Status = e.Status, StartedAt = Utc(e.StartedAt),
            LastActivityAt = Utc(e.LastActivityAt), CompletedAt = Utc(e.CompletedAt), FurthestSeconds = e.FurthestSeconds,
            ActualSeconds = e.ActualSeconds, WallSeconds = e.WallSeconds, CreditedSeconds = e.CreditedSeconds, Estimated = e.Estimated,
        }).ToList();

        // The library is asked here, before the write, so the recorder's thread is never kept waiting on it.
        var library = _companion.Host.Prefetch(user, inputs.Select(e => Titles.Snapshot(e.Item, OtherServerHistory.Kinds,
            e.Item?.Id is { } other ? $"other:{serverId:N}:{other:N}" : null, out _)));
        var scope = Jellyfin.JellyfinHost.Scope(CompanionService.Settings);

        try
        {
            var (outcomes, taken) = await _companion.Recording.Write(s =>
            {
                var now = DateTimeOffset.UtcNow;
                s.UpsertUser(person, now);
                s.NoteOtherServer(serverId, name, now);
                var outcomes = inputs.Select(e => OtherServerHistory.Save(s, user, serverId, name, e, library, scope, now)).ToList();
                var taken = removed.Count(id => !string.IsNullOrWhiteSpace(id) && OtherServerHistory.Remove(s, user, serverId, id));
                return (outcomes, taken);
            }).ConfigureAwait(false);
            return new { Results = outcomes, Removed = taken };
        }
        catch (global::JellyMoldCompanion.Import.ImportException)
        {
            return Problem(StatusCodes.Status503ServiceUnavailable,
                "The plugin's database is not open for writing, so nothing can be saved. Its settings page says why.");
        }
    }

    private static DateTimeOffset? Utc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Unspecified } v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)),
        { } v => new DateTimeOffset(v.ToUniversalTime()),
    };
}
