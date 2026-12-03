using System.Globalization;
using JellyMoldCompanion.Import;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Storage;

namespace JellyMoldCompanion.Elsewhere;

/// <summary>
/// A title as an app describes it — another server's <c>ItemRef</c>, or what the app kept of one — for a review or a
/// viewing that did not happen in this library (design §7a). The id is that server's, so it is never taken for one of
/// this server's.
/// </summary>
public sealed record TitleInput
{
    public Guid? Id { get; init; }
    public string? Type { get; init; }
    public string? Name { get; init; }
    public string? OriginalTitle { get; init; }
    public int? ProductionYear { get; init; }
    public double? RuntimeSeconds { get; init; }
    public string? SeriesName { get; init; }
    public int? SeasonNumber { get; init; }
    public int? EpisodeNumber { get; init; }
    public int? EpisodeNumberEnd { get; init; }
    public string? AlbumName { get; init; }
    public IReadOnlyList<string>? Artists { get; init; }
    public IReadOnlyList<string>? AlbumArtists { get; init; }
    public IReadOnlyDictionary<string, string>? ProviderIds { get; init; }
    public IReadOnlyDictionary<string, string>? SeriesProviderIds { get; init; }
}

/// <summary>
/// Which item here a title from elsewhere is (design §7a): this library's copy when the person can see one with the
/// same provider ids; otherwise one already kept here for this person — a copy gone from the library, something an
/// import or another server named; otherwise a new one, kept with what the app said, as an import keeps media this
/// library never had (§8.1). One title, one item, whichever server it was watched or rated on.
/// </summary>
public static class Titles
{
    /// <summary>The <c>media.origin</c> of a title known only from another server, through the person's app.</summary>
    public const string Origin = "elsewhere";

    private const int MaxName = 500;
    private const int MaxIds = 20;

    /// <summary>This library's copy of a title, among what the person can see; null when it has none.</summary>
    public delegate MediaSnapshot? LibraryLookup(MediaSnapshot title);

    /// <summary>
    /// What the app said, as a snapshot with an id of its own: the same title always gets the same id, as an unmatched
    /// import's does, so two descriptions of it meet. Null, with a reason, when it says too little to be told apart.
    /// </summary>
    /// <param name="fallback">An identity for a title with no provider ids and no name to go by — another server's item
    /// id, for its history. Null where there is none.</param>
    public static MediaSnapshot? Snapshot(TitleInput? input, IReadOnlySet<MediaKind> kinds, string? fallback, out string? problem)
    {
        problem = null;
        if (input is null)
        {
            problem = "No Item.";
            return null;
        }

        if (input.Type is null || !Enum.GetNames<MediaKind>().Contains(input.Type, StringComparer.Ordinal))
        {
            problem = $"Item.Type '{input.Type}' is not one this server knows.";
            return null;
        }

        var kind = Enum.Parse<MediaKind>(input.Type);

        if (!kinds.Contains(kind))
        {
            problem = $"A {kind} cannot be kept here this way.";
            return null;
        }

        var name = Clean(input.Name);
        if (name is null && kind is not (MediaKind.Episode or MediaKind.Season))
        {
            problem = "Item.Name is missing.";
            return null;
        }

        var ids = Ids(input.ProviderIds);
        var seriesIds = Ids(input.SeriesProviderIds);
        var runtime = input.RuntimeSeconds is > 0 and < 30 * 24 * 3600 ? TimeSpan.FromSeconds(input.RuntimeSeconds.Value).Ticks : (long?)null;
        MediaSnapshot snapshot;
        switch (kind)
        {
            case MediaKind.Movie:
                snapshot = Unmatched.Film(name!, input.ProductionYear, ids);
                break;

            case MediaKind.Episode:
                var series = Clean(input.SeriesName);
                if (input.SeasonNumber is not { } season || input.EpisodeNumber is not { } episode || (series is null && seriesIds.Count == 0))
                {
                    if (ids.Count == 0)
                    {
                        problem = "An episode needs its series (a name or provider ids), season and episode number.";
                        return null;
                    }

                    // Ids of its own are enough to know it by.
                    snapshot = Unmatched.Episode(series ?? "Untitled", seriesIds, input.SeasonNumber, input.EpisodeNumber, name, ids);
                    break;
                }

                snapshot = Unmatched.Episode(series ?? "Untitled", seriesIds, season, episode, name, ids);
                break;

            case MediaKind.Series:
                var show = new MediaSnapshot { ItemId = Guid.Empty, Kind = MediaKind.Series, Name = name!, ProviderIds = ids };
                snapshot = show with { ItemId = Unmatched.SyntheticId(MediaKeys.For(show).FirstOrDefault() ?? "series:" + LibraryIndex.Normalise(name!)) };
                break;

            case MediaKind.Season:
                // Known by its series (a name or provider ids) and its number, or by ids of its own. Its own ids are a
                // season's (a TVDB season id), never taken for the series'.
                var ofSeries = Clean(input.SeriesName);
                if ((input.SeasonNumber is null || (ofSeries is null && seriesIds.Count == 0)) && ids.Count == 0)
                {
                    problem = "A season needs its series (a name or provider ids) and its number.";
                    return null;
                }

                // The series' made-up id as a kept episode of it has (Unmatched.Episode), so the two agree.
                var showKey = MediaKeys.For(new MediaSnapshot { ItemId = Guid.Empty, Kind = MediaKind.Movie, Name = ofSeries ?? string.Empty, ProviderIds = seriesIds })
                    .FirstOrDefault() ?? "series:" + LibraryIndex.Normalise(ofSeries ?? "Untitled");
                var wholeSeason = new MediaSnapshot
                {
                    ItemId = Guid.Empty,
                    Kind = MediaKind.Season,
                    Name = name ?? (input.SeasonNumber is 0 ? "Specials" : string.Create(CultureInfo.InvariantCulture, $"Season {input.SeasonNumber}")),
                    SeriesId = Unmatched.SyntheticId(showKey),
                    SeriesName = ofSeries ?? "Untitled",
                    SeasonNumber = input.SeasonNumber,
                    ProviderIds = ids,
                    SeriesProviderIds = seriesIds,
                };
                snapshot = wholeSeason with
                {
                    ItemId = Unmatched.SyntheticId(MediaKeys.For(wholeSeason).FirstOrDefault()
                                                   ?? string.Create(CultureInfo.InvariantCulture, $"{showKey}|s{input.SeasonNumber}")),
                };
                break;

            default:
                // Other videos, music and audiobooks: their provider ids or tags where they have them, else the other
                // server's own id for the item.
                var other = new MediaSnapshot
                {
                    ItemId = Guid.Empty,
                    Kind = kind,
                    Name = name!,
                    ProviderIds = ids,
                    AlbumName = Clean(input.AlbumName),
                    Artists = Names(input.Artists),
                    AlbumArtists = Names(input.AlbumArtists),
                };
                var key = MediaKeys.For(other).FirstOrDefault() ?? fallback;
                if (key is null)
                {
                    problem = "Nothing to know this item by: no provider ids, and no other server's id for it.";
                    return null;
                }

                var albumKey = other.AlbumName is { } album
                    ? "album:" + LibraryIndex.Normalise((other.AlbumArtists.FirstOrDefault() ?? other.Artists.FirstOrDefault() ?? string.Empty) + "|" + album)
                    : null;
                snapshot = other with { ItemId = Unmatched.SyntheticId(key), AlbumId = albumKey is null ? null : Unmatched.SyntheticId(albumKey) };
                break;
        }

        return snapshot with
        {
            OriginalTitle = Clean(input.OriginalTitle),
            ProductionYear = input.ProductionYear is > 1800 and < 3000 ? input.ProductionYear : null,
            RuntimeTicks = runtime,
            EpisodeNumberEnd = kind == MediaKind.Episode ? input.EpisodeNumberEnd : null,
        };
    }

    /// <summary>
    /// The item here that the title is, written down if it is new (§7a): this library's copy the person can see, else
    /// one already kept for this person, else a new one kept with what the app said. Never written over a richer record.
    /// </summary>
    public static Guid Resolve(HistoryStore s, Guid userId, MediaSnapshot title, LibraryLookup? library, DateTimeOffset now)
    {
        var keys = MediaKeys.For(title);
        if (keys.Count > 0 && library?.Invoke(title) is { } here)
        {
            s.UpsertMedia(here, now);
            return here.ItemId;
        }

        if (Kept(s, userId, title.Kind, keys) is { } kept)
        {
            s.AddKeys(kept, title);
            return kept;
        }

        s.InsertMediaIfMissing(title, now, Origin);
        return title.ItemId;
    }

    /// <summary>
    /// The item already here that the title is, by any shared key, that this person may be pointed to: one kept from
    /// elsewhere, one gone from the library, or one in it they have reviewed or watched. Never a library item they
    /// have not, which might be one they cannot see.
    /// </summary>
    private static Guid? Kept(HistoryStore s, Guid userId, MediaKind kind, IReadOnlyList<string> keys)
    {
        if (keys.Count == 0)
        {
            return null;
        }

        var names = keys.Select((_, i) => "$k" + i.ToString(CultureInfo.InvariantCulture)).ToList();
        var parameters = keys.Select((k, i) => (names[i], (object?)k))
            .Append(("$user", userId.ToString("N"))).Append(("$kind", kind.ToString())).ToArray();
        return s.Scalar(
            $"""
            SELECT m.item_id FROM media m
            WHERE m.kind = $kind AND m.item_id IN (SELECT item_id FROM media_keys WHERE key IN ({string.Join(", ", names)}))
              AND (m.origin IS NOT NULL OR m.removed_at IS NOT NULL
                   OR EXISTS (SELECT 1 FROM reviews r WHERE r.user_id = $user AND r.item_id = m.item_id)
                   OR EXISTS (SELECT 1 FROM viewings v WHERE v.user_id = $user AND v.item_id = m.item_id))
            ORDER BY (EXISTS (SELECT 1 FROM reviews r WHERE r.user_id = $user AND r.item_id = m.item_id)
                      OR EXISTS (SELECT 1 FROM viewings v WHERE v.user_id = $user AND v.item_id = m.item_id)) DESC,
                     m.origin IS NULL DESC, m.updated_at DESC
            LIMIT 1;
            """,
            parameters) is string id ? Guid.Parse(id) : null;
    }

    private static string? Clean(string? text)
    {
        var trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > MaxName ? trimmed[..MaxName] : trimmed;
    }

    private static IReadOnlyList<string> Names(IReadOnlyList<string>? names) =>
        names?.Select(Clean).OfType<string>().Take(MaxIds).ToList() ?? [];

    /// <summary>Provider ids as Jellyfin names them, blank ones dropped, a sane number of sane length.</summary>
    private static Dictionary<string, string> Ids(IReadOnlyDictionary<string, string>? ids)
    {
        var clean = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (provider, id) in ids ?? new Dictionary<string, string>())
        {
            if (clean.Count < MaxIds && provider is { Length: > 0 and <= 50 } && id?.Trim() is { Length: > 0 and <= 100 } value)
            {
                clean.TryAdd(provider.Trim(), value);
            }
        }

        return clean;
    }
}
