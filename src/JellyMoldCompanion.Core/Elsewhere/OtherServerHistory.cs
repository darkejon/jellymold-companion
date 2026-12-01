using System.Security.Cryptography;
using System.Text;
using JellyMoldCompanion.Import;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;
using JellyMoldCompanion.Storage;

namespace JellyMoldCompanion.Elsewhere;

/// <summary>One entry of another server's history, as the person's app sends it: that server's <c>HistoryEntry</c>.</summary>
public sealed record OtherServerEntry
{
    /// <summary>The entry's id on that server, up to 100 characters: sending it again updates it.</summary>
    public string? Id { get; init; }
    public TitleInput? Item { get; init; }
    /// <summary><c>Played</c>, <c>Marked</c> or <c>Imported</c>.</summary>
    public string? Kind { get; init; }
    /// <summary><c>InProgress</c>, <c>Completed</c> or <c>Abandoned</c>.</summary>
    public string? Status { get; init; }
    /// <summary>Unknown when null, or before 1990: a tick with no date.</summary>
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? LastActivityAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public double FurthestSeconds { get; init; }
    public double ActualSeconds { get; init; }
    /// <summary>The actual seconds when left out.</summary>
    public double? WallSeconds { get; init; }
    public double CreditedSeconds { get; init; }
    public bool Estimated { get; init; }
}

/// <summary>What became of one entry: <c>Added</c>, <c>Updated</c>, <c>Unchanged</c>, <c>Duplicate</c> or <c>Rejected</c>.</summary>
public sealed record OtherServerOutcome(string Id, string Result, string? Reason, Guid? EntryId);

/// <summary>
/// What a person watched on other servers, sent by their app so their record is theirs rather than one server's (design
/// §7a; the maintainer's words, 2026-11-30: "it's my data we're logging"). Each entry is kept as a viewing of its own,
/// <c>source</c> <c>other-server</c>, of this library's copy where it has one and of a title kept from elsewhere where
/// not, and counts in the person's stats here like any other. Sending an entry again updates it; an entry its server
/// stopped counting is taken back, and kept.
/// <list type="bullet">
/// <item><b>Never counted twice.</b> A viewing this server already has of the same title, within 12 hours (24 against
/// Jellyfin's estimated dates), is the one that counts; the other server's account is kept, not counted. A tick with no
/// date counts only where this server has no viewing of that title at all.</item>
/// <item><b>Undated ticks</b> keep no date (stored as the epoch, read back as <c>0001-01-01</c> with <c>Undated</c>),
/// count as watched, and fall in no year or day.</item>
/// <item><b>Seconds as sent.</b> The other server, or the app, judged completion by its own rules; they are not
/// judged again here.</item>
/// </list>
/// </summary>
public static class OtherServerHistory
{
    public const string Source = "other-server";

    /// <summary>At most this many entries a request.</summary>
    public const int MaxEntries = 500;

    public const int MaxIdLength = 100;

    /// <summary>What kinds of entry are kept: everything the plugin records.</summary>
    public static readonly IReadOnlySet<MediaKind> Kinds = new HashSet<MediaKind>
    {
        MediaKind.Movie, MediaKind.Episode, MediaKind.Video, MediaKind.Audio, MediaKind.AudioBook,
    };

    /// <summary>A viewing with no date at all is stored at the epoch: a moment no real viewing has.</summary>
    public static readonly DateTimeOffset Undated = DateTimeOffset.UnixEpoch;

    private const double MaxSeconds = 30 * 24 * 3600.0;

    /// <summary>The viewing's source key: the server and its own id for the entry, so sending it twice adds nothing.</summary>
    public static string SourceKey(Guid serverId, string entryId) => serverId.ToString("N") + ":" + entryId;

    public static OtherServerOutcome Save(HistoryStore s, Guid userId, Guid serverId, string? serverName, OtherServerEntry entry,
        Titles.LibraryLookup? library, RecordingScope scope, DateTimeOffset now)
    {
        var id = entry.Id?.Trim() ?? string.Empty;
        OtherServerOutcome Reject(string reason) => new(id, "Rejected", reason, null);

        if (id.Length is 0 or > MaxIdLength || id.Any(char.IsControl))
        {
            return Reject("badId");
        }

        if (entry.Kind is not ("Played" or "Marked" or "Imported"))
        {
            return Reject("badKind");
        }

        if (entry.Status is not ("InProgress" or "Completed" or "Abandoned"))
        {
            return Reject("badStatus");
        }

        var fallback = entry.Item?.Id is { } otherItem ? $"other:{serverId:N}:{otherItem:N}" : null;
        if (Titles.Snapshot(entry.Item, Kinds, fallback, out _) is not { } title)
        {
            return Reject("badItem");
        }

        if (!scope.Records(title.Kind) || !scope.Records(userId))
        {
            return Reject("notRecorded");
        }

        // Dates: anything before 1990 is the app's way of saying it does not know. To the millisecond, as they are kept,
        // so the same entry sent again is seen to be the same.
        static DateTimeOffset? Known(DateTimeOffset? at) => at is { } d && d >= AppData.Reviews.Earliest
            ? DateTimeOffset.FromUnixTimeMilliseconds(d.ToUnixTimeMilliseconds())
            : null;
        var started = Known(entry.StartedAt);
        var activity = Known(entry.LastActivityAt);
        var completed = Known(entry.CompletedAt);
        if (new[] { started, activity, completed }.Any(d => d > now + AppData.Reviews.ClockSlack))
        {
            return Reject("inTheFuture");
        }

        var isCompleted = entry.Status == "Completed";
        activity ??= completed ?? started;
        started ??= activity;
        completed = isCompleted ? completed ?? activity : null;
        if (started > activity)
        {
            return Reject("badTimes");
        }

        var seconds = new[] { entry.FurthestSeconds, entry.ActualSeconds, entry.WallSeconds ?? 0, entry.CreditedSeconds };
        if (seconds.Any(x => !double.IsFinite(x) || x < 0 || x > MaxSeconds))
        {
            return Reject("implausibleSeconds");
        }

        var undated = activity is null;
        var itemId = Titles.Resolve(s, userId, title, library, now);
        var keys = MediaKeys.For(title);
        var key = SourceKey(serverId, id);
        var existing = s.ViewingBySourceKey(Source, userId, key);

        var kind = entry.Kind switch { "Marked" => ViewingKind.Marked, "Imported" => ViewingKind.Imported, _ => ViewingKind.Played };
        var viewing = new ViewingRecord
        {
            ViewingId = existing?.ViewingId ?? Guid.NewGuid(),
            UserId = userId,
            ItemId = itemId,
            MediaKind = title.Kind,
            Kind = kind,
            Source = Source,
            SourceKey = key,
            Status = entry.Status switch { "Completed" => ViewingStatus.Completed, "Abandoned" => ViewingStatus.Abandoned, _ => ViewingStatus.InProgress },
            StartedAt = started ?? Undated,
            LastActivityAt = activity ?? Undated,
            CompletedAt = isCompleted ? completed ?? Undated : null,
            CompletedBy = !isCompleted ? null : kind switch
            {
                ViewingKind.Marked => CompletedBy.Mark,
                ViewingKind.Imported => CompletedBy.Import,
                _ => CompletedBy.Position,
            },
            FurthestTicks = TimeSpan.FromSeconds(entry.FurthestSeconds).Ticks,
            RuntimeTicks = title.RuntimeTicks,
            ActualSeconds = entry.ActualSeconds,
            WallSeconds = entry.WallSeconds ?? entry.ActualSeconds,
            CreditedSeconds = entry.CreditedSeconds,
            Estimated = entry.Estimated,
            SupersededBy = existing?.SupersededBy,
        };

        string result;
        if (existing is not null)
        {
            if (Same(existing, viewing))
            {
                return new OtherServerOutcome(id, "Unchanged", null, existing.ViewingId);
            }

            result = "Updated";
        }
        else
        {
            // Already recorded here? This server's own record counts; the other server's account is kept beside it.
            var near = undated
                ? s.LatestViewing(userId, itemId, keys)
                : s.NearbyViewing(userId, itemId, keys, viewing.CompletedAt ?? viewing.LastActivityAt, TimeSpan.FromHours(24), excluding: viewing.ViewingId);
            if (near is not null && !undated &&
                ((near.CompletedAt ?? near.LastActivityAt) - (viewing.CompletedAt ?? viewing.LastActivityAt)).Duration() >
                ImportSources.DuplicateWindow(Source, near.Source))
            {
                near = null;
            }

            viewing.SupersededBy = near?.ViewingId;
            result = near is null ? "Added" : "Duplicate";
        }

        s.SaveViewing(viewing);
        s.Execute(
            "UPDATE viewings SET kind = $kind, estimated = $estimated WHERE viewing_id = $id;",
            ("$kind", StoredNames.Of(viewing.Kind)), ("$estimated", viewing.Estimated ? 1 : 0), ("$id", viewing.ViewingId.ToString("N")));
        Play(s, viewing, serverName, undated, now);
        return new OtherServerOutcome(id, result, null, viewing.ViewingId);
    }

    /// <summary>
    /// An entry its server no longer counts (a tick taken back, an import undone there): it stops counting here too, and
    /// is kept; anything it stood in for counts again. False when it was never sent.
    /// </summary>
    public static bool Remove(HistoryStore s, Guid userId, Guid serverId, string entryId)
    {
        if (s.ViewingBySourceKey(Source, userId, SourceKey(serverId, entryId.Trim())) is not { } viewing)
        {
            return false;
        }

        if (viewing.Status is ViewingStatus.Retracted)
        {
            return true;
        }

        viewing.Status = ViewingStatus.Retracted;
        s.SaveViewing(viewing);
        s.SetSessionsCounted(viewing.ViewingId, false);
        foreach (var stoodFor in s.ViewingsSupersededBy([viewing.ViewingId])
                     .Where(v => v.Status is ViewingStatus.InProgress or ViewingStatus.Completed or ViewingStatus.Abandoned))
        {
            stoodFor.SupersededBy = null;
            s.SaveViewing(stoodFor);
            s.SetSessionsCounted(stoodFor.ViewingId, true);
        }

        return true;
    }

    /// <summary>
    /// One session standing for the time it was played there, so it counts towards streaks and each year's hours as
    /// Playback Reporting's imported plays do. None for a tick, or a viewing with no date.
    /// </summary>
    private static void Play(HistoryStore s, ViewingRecord viewing, string? serverName, bool undated, DateTimeOffset now)
    {
        var counted = viewing.SupersededBy is null && viewing.Status is not ViewingStatus.Retracted;
        if (undated || viewing.ActualSeconds <= 0)
        {
            s.SetSessionsCounted(viewing.ViewingId, false);
            return;
        }

        s.SaveSession(new SessionRecord
        {
            SessionId = new Guid(MD5.HashData(Encoding.UTF8.GetBytes("jellymold-companion:other-server:" + viewing.UserId.ToString("N") + ":" + viewing.SourceKey))),
            UserId = viewing.UserId,
            ItemId = viewing.ItemId,
            Kind = viewing.MediaKind,
            ViewingId = viewing.ViewingId,
            Source = Source,
            DeviceName = serverName,
            StartedAt = viewing.StartedAt,
            EndedAt = viewing.LastActivityAt,
            LastSeenAt = viewing.LastActivityAt,
            ReceivedAt = now,
            StartTicks = 0,
            LastTicks = viewing.FurthestTicks,
            FurthestTicks = viewing.FurthestTicks,
            RuntimeTicks = viewing.RuntimeTicks,
            ActualSeconds = viewing.ActualSeconds,
            WallSeconds = viewing.WallSeconds,
            EndReason = Source,
            Counted = counted,
        });
    }

    private static bool Same(ViewingRecord a, ViewingRecord b) =>
        a.ItemId == b.ItemId && a.Kind == b.Kind && a.Status == b.Status && a.StartedAt == b.StartedAt &&
        a.LastActivityAt == b.LastActivityAt && a.CompletedAt == b.CompletedAt && a.FurthestTicks == b.FurthestTicks &&
        a.ActualSeconds.Equals(b.ActualSeconds) && a.WallSeconds.Equals(b.WallSeconds) &&
        a.CreditedSeconds.Equals(b.CreditedSeconds) && a.Estimated == b.Estimated && a.RuntimeTicks == b.RuntimeTicks;
}
