using System.Globalization;
using System.Text.Json.Serialization;

namespace JellyMoldCompanion.Lookup;

/// <summary>The two kinds of title a search finds.</summary>
public enum TitleKind
{
    Movie,
    Series,
}

/// <summary>
/// One title as the server's TMDb provider found it, before it is checked and put in order. Made by the plugin's
/// Jellyfin adapter from Jellyfin's own search result, so this assembly holds no Jellyfin type.
/// </summary>
public sealed record TitleCandidate(
    TitleKind Kind,
    string? Name,
    int? ProductionYear,
    DateTime? PremiereDate,
    IReadOnlyDictionary<string, string?>? ProviderIds,
    string? ImageUrl,
    string? Overview);

/// <summary>One title in the answer to <c>GET /Titles/Search</c>. Null fields are left out.</summary>
public sealed record TitleResult
{
    /// <summary><c>Movie</c> or <c>Series</c>.</summary>
    public required string Type { get; init; }

    public required string Name { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ProductionYear { get; init; }

    /// <summary>The release or first-air date: a day, at midnight UTC.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? PremiereDate { get; init; }

    /// <summary>Always holds <c>Tmdb</c>.</summary>
    public required IReadOnlyDictionary<string, string> ProviderIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageUrl { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Overview { get; init; }
}

/// <summary>A season of a show as TMDB lists it.</summary>
public sealed record TitleSeason
{
    public required int SeasonNumber { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    /// <summary>The day it first aired, at midnight UTC.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? PremiereDate { get; init; }

    /// <summary>How many episodes TMDB lists for it; left out when TMDB gives none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? EpisodeCount { get; init; }
}

/// <summary>A search as asked for, once checked.</summary>
public sealed record TitleQuery(string Term, IReadOnlyList<TitleKind> Kinds, int Limit);

/// <summary>
/// Where titles come from: the server's own TMDb provider, through Jellyfin (the plugin's <c>TitleLookup</c>). Both calls
/// throw <see cref="TitleSourceUnavailableException"/> when TMDB could not be asked or did not answer.
/// </summary>
public interface ITitleSource
{
    /// <summary>Titles of one kind matching the term, in TMDB's own order (its relevance).</summary>
    Task<IReadOnlyList<TitleCandidate>> SearchAsync(TitleKind kind, string term, CancellationToken token);

    /// <summary>A show's seasons as TMDB lists them, specials too; null when TMDB has no show by that id.</summary>
    Task<IReadOnlyList<TitleSeason>?> SeasonsAsync(int tmdbId, CancellationToken token);
}

/// <summary>TMDB could not be asked, or did not answer: the server's provider failed, was too slow, or is not there.</summary>
public sealed class TitleSourceUnavailableException(string reason, Exception? inner = null) : Exception(reason, inner);

/// <summary>
/// Finding titles outside the library, for rating something watched elsewhere (decided 2026-12-08, design §19): a search
/// through the server's own TMDb metadata provider — the one Jellyfin's "Identify" uses — so an app needs no Seerr and no
/// TMDB key of its own. The rules here are the ones that do not need a server: what a search may ask, and how the
/// answers are checked and put in order.
/// </summary>
public static class TitleSearch
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 50;
    public const int MinTermLength = 2;
    public const int MaxTermLength = 200;

    /// <summary>Seasons beyond this are not listed: no show has so many, and a bad answer is not followed further.</summary>
    public const int MaxSeasons = 200;

    /// <summary>The provider id every result has.</summary>
    public const string Tmdb = "Tmdb";

    /// <summary>
    /// Checks a search. <paramref name="term"/> is trimmed, and must then be 2 to 200 characters as a person counts them;
    /// <paramref name="types"/> is <c>Movie</c>, <c>Series</c> or both, comma-separated, either when left out;
    /// <paramref name="limit"/> is 20 when left out and held to 1 to 50. Null, with <paramref name="problem"/> saying
    /// why, for a search that cannot be made.
    /// </summary>
    public static TitleQuery? Parse(string? term, string? types, int? limit, out string? problem)
    {
        problem = null;
        var text = term?.Trim() ?? string.Empty;
        var length = new StringInfo(text).LengthInTextElements;
        if (length < MinTermLength)
        {
            problem = $"Term is what to search for: at least {MinTermLength} characters.";
            return null;
        }

        if (length > MaxTermLength)
        {
            problem = $"Term is at most {MaxTermLength} characters.";
            return null;
        }

        var kinds = new List<TitleKind>();
        foreach (var part in (types ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Enum.TryParse<TitleKind>(part, ignoreCase: true, out var kind) || !Enum.IsDefined(kind) || int.TryParse(part, out _))
            {
                problem = "Types is Movie, Series, or both, separated by a comma.";
                return null;
            }

            if (!kinds.Contains(kind))
            {
                kinds.Add(kind);
            }
        }

        if (kinds.Count == 0)
        {
            kinds = [TitleKind.Movie, TitleKind.Series];
        }

        // Films first when both are asked for, whatever order they were named in: the order of the answer is the rule's.
        kinds.Sort();
        return new TitleQuery(text, kinds, Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit));
    }

    /// <summary>
    /// Runs a search: each kind asked of the source at the same time, then <see cref="Arrange"/>. Throws
    /// <see cref="TitleSourceUnavailableException"/> when any kind could not be searched, so an answer is never
    /// silently half of one.
    /// </summary>
    public static async Task<IReadOnlyList<TitleResult>> SearchAsync(ITitleSource source, TitleQuery query, CancellationToken token)
    {
        // Ask turns every failure but the caller's own cancellation into TitleSourceUnavailableException.
        var found = await Task.WhenAll(query.Kinds.Select(kind => Ask(source, kind, query.Term, token))).ConfigureAwait(false);
        return Arrange(query.Term, query.Limit, found);
    }

    /// <summary>
    /// A show's seasons, put in order by <see cref="Seasons(IEnumerable{TitleSeason}?)"/>; null when TMDB has no show by
    /// that id. Throws <see cref="TitleSourceUnavailableException"/> when TMDB could not be asked.
    /// </summary>
    public static async Task<IReadOnlyList<TitleSeason>?> SeasonsAsync(ITitleSource source, int tmdbId, CancellationToken token)
    {
        try
        {
            return await source.SeasonsAsync(tmdbId, token).ConfigureAwait(false) is { } seasons ? Seasons(seasons) : null;
        }
        catch (Exception e) when (e is not TitleSourceUnavailableException && !token.IsCancellationRequested)
        {
            throw new TitleSourceUnavailableException(e is OperationCanceledException ? "TMDB took too long" : e.GetType().Name, e);
        }
    }

    /// <summary>A show's TMDb id from the address: a whole number from 1; null for anything else.</summary>
    public static int? TmdbId(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static async Task<IReadOnlyList<TitleCandidate>> Ask(ITitleSource source, TitleKind kind, string term, CancellationToken token)
    {
        try
        {
            return await source.SearchAsync(kind, term, token).ConfigureAwait(false) ?? [];
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (TitleSourceUnavailableException)
        {
            throw;
        }
        catch (Exception e)
        {
            // TMDB unreachable, too slow (a timeout is a cancellation the caller did not ask for), or the provider changed.
            throw new TitleSourceUnavailableException(e is OperationCanceledException ? "TMDB took too long" : e.GetType().Name, e);
        }
    }

    /// <summary>
    /// The answer, from each kind's results in TMDB's own order. Only titles with a name and a TMDb id; each title once.
    /// The lists are interleaved rank by rank — each kind's first, then each kind's second — films before series at the
    /// same rank; then any title whose name is the term itself (ignoring case, accents and punctuation) is brought to the
    /// front, keeping that order among them. Then the first <paramref name="limit"/>.
    /// </summary>
    public static IReadOnlyList<TitleResult> Arrange(string term, int limit, params IReadOnlyList<TitleCandidate>[] lists)
    {
        var seen = new HashSet<(string Type, string Tmdb)>();
        var cleaned = lists.Select(list => (list ?? []).Select(Shape).OfType<TitleResult>()
            .Where(r => seen.Add((r.Type, r.ProviderIds[Tmdb]))).ToList()).ToList();

        var interleaved = new List<TitleResult>();
        for (var rank = 0; cleaned.Any(list => rank < list.Count); rank++)
        {
            interleaved.AddRange(cleaned.Where(list => rank < list.Count).Select(list => list[rank]));
        }

        var exact = interleaved.Where(r => SameName(r.Name, term)).ToList();
        return exact.Concat(interleaved.Where(r => !SameName(r.Name, term))).Take(Math.Max(0, limit)).ToList();
    }

    /// <summary>A result as the API gives it; null for one with no name or no TMDb id.</summary>
    public static TitleResult? Shape(TitleCandidate candidate)
    {
        var ids = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in candidate.ProviderIds ?? new Dictionary<string, string?>())
        {
            if (!string.IsNullOrWhiteSpace(key) && value?.Trim() is { Length: > 0 } id)
            {
                ids[key.Trim()] = id;
            }
        }

        if (candidate.Name?.Trim() is not { Length: > 0 } name || !ids.TryGetValue(Tmdb, out var tmdb))
        {
            return null;
        }

        // Jellyfin's own spelling of the key, whatever case it came in.
        ids.Remove(Tmdb);
        var providerIds = new Dictionary<string, string> { [Tmdb] = tmdb };
        foreach (var (key, value) in ids)
        {
            providerIds[key] = value;
        }

        var premiere = candidate.PremiereDate is { } date ? Day(date) : (DateTime?)null;
        return new TitleResult
        {
            Type = candidate.Kind.ToString(),
            Name = name,
            ProductionYear = premiere?.Year ?? (candidate.ProductionYear is > 0 and < 10000 ? candidate.ProductionYear : null),
            PremiereDate = premiere,
            ProviderIds = providerIds,
            ImageUrl = candidate.ImageUrl?.Trim() is { Length: > 0 } url ? url : null,
            Overview = candidate.Overview?.Trim() is { Length: > 0 } overview ? overview : null,
        };
    }

    /// <summary>
    /// A date from Jellyfin's TMDb provider as the day TMDB gave, at midnight UTC. TMDB gives a bare day; the provider
    /// reads it as local midnight and converts it to UTC, so on a server east of Greenwich a film released on 1 January
    /// came back as 31 December of the year before. Turned back into the server's own time, it is the day again.
    /// A date at midnight UTC already is that day (a server on UTC, or a date that was never converted).
    /// </summary>
    public static DateTime Day(DateTime value, TimeZoneInfo? local = null)
    {
        var day = value.Kind == DateTimeKind.Utc && value.TimeOfDay != TimeSpan.Zero
            ? TimeZoneInfo.ConvertTimeFromUtc(value, local ?? TimeZoneInfo.Local).Date
            : value.Date;
        return DateTime.SpecifyKind(day, DateTimeKind.Utc);
    }

    /// <summary>
    /// A show's seasons as the API gives them: numbered from 1 (specials, season 0, left out), each once, in order.
    /// Names and dates as TMDB has them; an episode count of none is left out.
    /// </summary>
    public static IReadOnlyList<TitleSeason> Seasons(IEnumerable<TitleSeason>? seasons) =>
        (seasons ?? [])
            .Where(s => s is not null && s.SeasonNumber is > 0 and <= MaxSeasons)
            .GroupBy(s => s.SeasonNumber)
            .Select(g => g.First())
            .OrderBy(s => s.SeasonNumber)
            .Select(s => s with
            {
                Name = s.Name?.Trim() is { Length: > 0 } name ? name : null,
                PremiereDate = s.PremiereDate is { } date ? DateTime.SpecifyKind(date.Date, DateTimeKind.Utc) : null,
                EpisodeCount = s.EpisodeCount is > 0 ? s.EpisodeCount : null,
            })
            .ToList();

    /// <summary>Whether a title's name is the term itself, ignoring case, accents, spaces and punctuation.</summary>
    public static bool SameName(string name, string term)
    {
        const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreSymbols
            | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth;
        return CultureInfo.InvariantCulture.CompareInfo.Compare(name.Trim(), term.Trim(), loose) == 0;
    }
}
