using System.Collections;
using System.Reflection;

namespace JellyMoldCompanion.Notifications;

/// <summary>
/// A series' season lengths from TMDB, asked of Jellyfin's own TMDb client (<c>TmdbClientManager</c>, in
/// <c>MediaBrowser.Providers</c>), the one Jellyfin fetches the series' metadata with. So the plugin holds no TMDB key
/// and ships nothing: the server's own key is used (Jellyfin's, or the admin's in the TMDb plugin's settings), and a
/// series Jellyfin has just refreshed is answered from its hour-long cache without asking TMDB at all.
///
/// <c>MediaBrowser.Providers</c> is not one of the packages a plugin builds against, so the client is reached by
/// reflection, by the names it has had from Jellyfin 10.10 to 12.1: <c>GetSeriesAsync(int tmdbId, string? language,
/// string? imageLanguages, [string? countryCode,] CancellationToken)</c>, answering TMDbLib's <c>TvShow</c>, whose
/// <c>Seasons</c> each have a <c>SeasonNumber</c> and an <c>EpisodeCount</c>. A client of any other shape gives no
/// lengths, and says why.
/// </summary>
public static class TmdbSeries
{
    /// <summary>The client's type, as Jellyfin registers it.</summary>
    public const string ClientType = "MediaBrowser.Providers.Plugins.Tmdb.TmdbClientManager";

    /// <summary>
    /// Each season's episode count, by season number, specials (season 0) left out. Empty when TMDB does not know the
    /// series; <paramref name="unknown"/> says why when the client is not of a shape this knows.
    /// </summary>
    public static async Task<(IReadOnlyDictionary<int, int> Lengths, string? Unknown)> LengthsAsync(
        object client, int tmdbId, string? language, string? countryCode, CancellationToken token)
    {
        var (show, unknown) = await ShowAsync(client, tmdbId, language, countryCode, token).ConfigureAwait(false);
        return unknown is not null ? (Empty, unknown) : show is null ? (Empty, null) : Read(show);
    }

    /// <summary>
    /// The series as the client gives it (TMDbLib's <c>TvShow</c>); null when TMDB does not know it.
    /// <paramref name="Unknown"/> says why when the client is not of a shape this knows. A failure to reach TMDB is thrown.
    /// </summary>
    public static async Task<(object? Show, string? Unknown)> ShowAsync(
        object client, int tmdbId, string? language, string? countryCode, CancellationToken token)
    {
        var images = ImageLanguages(client.GetType(), language, countryCode);
        var method = client.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == "GetSeriesAsync" && typeof(Task).IsAssignableFrom(m.ReturnType))
            .Select(m => (Method: m, Arguments: Arguments(m.GetParameters(), tmdbId, language, images, countryCode, token)))
            .FirstOrDefault(m => m.Arguments is not null);
        if (method.Method is null)
        {
            return (null, "no GetSeriesAsync it knows how to call");
        }

        if (method.Method.Invoke(client, method.Arguments) is not Task task)
        {
            return (null, "GetSeriesAsync answered no task");
        }

        await task.ConfigureAwait(false);
        return (task.GetType().GetProperty("Result")?.GetValue(task), null);
    }

    /// <summary>
    /// A TMDbLib <c>TvShow</c>'s seasons for <c>GET /Titles/Series/{tmdbId}/Seasons</c>, as TMDB lists them, specials
    /// too: <c>Seasons</c>, each with <c>SeasonNumber</c>, and <c>Name</c>, <c>AirDate</c> and <c>EpisodeCount</c> where
    /// it has them. <paramref name="Unknown"/> says why when the answer is not of a shape this knows.
    /// </summary>
    public static (IReadOnlyList<global::JellyMoldCompanion.Lookup.TitleSeason> Seasons, string? Unknown) Seasons(object show)
    {
        if (show.GetType().GetProperty("Seasons") is not { } property)
        {
            return ([], "no Seasons on its answer");
        }

        if (property.GetValue(show) is not IEnumerable seasons)
        {
            return ([], null);
        }

        var list = new List<global::JellyMoldCompanion.Lookup.TitleSeason>();
        foreach (var season in seasons)
        {
            if (season is null)
            {
                continue;
            }

            var type = season.GetType();
            if (type.GetProperty("SeasonNumber")?.GetValue(season) is not int number)
            {
                return ([], "a season without SeasonNumber");
            }

            list.Add(new global::JellyMoldCompanion.Lookup.TitleSeason
            {
                SeasonNumber = number,
                Name = type.GetProperty("Name")?.GetValue(season) as string,
                PremiereDate = type.GetProperty("AirDate")?.GetValue(season) as DateTime?,
                EpisodeCount = type.GetProperty("EpisodeCount")?.GetValue(season) as int?,
            });
        }

        return (list, null);
    }

    /// <summary>
    /// The image languages Jellyfin's own series provider asks with, from <c>TmdbUtils.GetImageLanguagesParam</c> beside
    /// the client (<c>(language)</c> on 10.10, <c>(language, countryCode)</c> on 12.1); null if it cannot be found.
    /// A season's length does not depend on them, but Jellyfin keeps the answer an hour by id and language alone, so the
    /// plugin asks exactly as Jellyfin would: a series it is first to ask about is then the one Jellyfin would have had.
    /// </summary>
    public static string? ImageLanguages(Type clientType, string? language, string? countryCode)
    {
        if (string.IsNullOrEmpty(language))
        {
            return null;
        }

        try
        {
            var utils = clientType.Assembly.GetType($"{clientType.Namespace}.TmdbUtils", throwOnError: false);
            var method = utils?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "GetImageLanguagesParam" && m.ReturnType == typeof(string))
                .FirstOrDefault(m => m.GetParameters() is { Length: 1 or 2 } p && p.All(x => x.ParameterType == typeof(string)));
            return method?.Invoke(null, method.GetParameters().Length == 1 ? [language] : [language, countryCode]) as string;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The arguments for one shape of <c>GetSeriesAsync</c>, matched by name and type; null for a shape this does not know.</summary>
    public static object?[]? Arguments(ParameterInfo[] parameters, int tmdbId, string? language, string? imageLanguages, string? countryCode,
        CancellationToken token)
    {
        if (parameters.Length == 0 || parameters[0].ParameterType != typeof(int))
        {
            return null;
        }

        var arguments = new object?[parameters.Length];
        arguments[0] = tmdbId;
        for (var i = 1; i < parameters.Length; i++)
        {
            var p = parameters[i];
            if (p.ParameterType == typeof(CancellationToken))
            {
                arguments[i] = token;
            }
            else if (p.ParameterType == typeof(string) && p.Name is { } name)
            {
                arguments[i] = name switch
                {
                    _ when name.Equals("language", StringComparison.OrdinalIgnoreCase) => language,
                    _ when name.Equals("countryCode", StringComparison.OrdinalIgnoreCase) => countryCode,
                    _ when name.Equals("imageLanguages", StringComparison.OrdinalIgnoreCase) => imageLanguages,
                    _ when p.HasDefaultValue => p.DefaultValue,
                    _ => Unknown,
                };
                if (ReferenceEquals(arguments[i], Unknown))
                {
                    return null;
                }
            }
            else if (p.HasDefaultValue)
            {
                arguments[i] = p.DefaultValue;
            }
            else
            {
                return null;
            }
        }

        return arguments;
    }

    /// <summary>A TMDbLib <c>TvShow</c>'s seasons: <c>Seasons</c>, each with <c>SeasonNumber</c> and <c>EpisodeCount</c>.</summary>
    public static (IReadOnlyDictionary<int, int> Lengths, string? Unknown) Read(object show)
    {
        if (show.GetType().GetProperty("Seasons") is not { } property)
        {
            return (Empty, "no Seasons on its answer");
        }

        if (property.GetValue(show) is not IEnumerable seasons)
        {
            // A series TMDB lists no seasons for.
            return (Empty, null);
        }

        var lengths = new Dictionary<int, int>();
        foreach (var season in seasons)
        {
            if (season is null)
            {
                continue;
            }

            var type = season.GetType();
            if (type.GetProperty("SeasonNumber")?.GetValue(season) is not int number
                || type.GetProperty("EpisodeCount")?.GetValue(season) is not int count)
            {
                return (Empty, "a season without SeasonNumber or EpisodeCount");
            }

            if (number > 0 && count > 0)
            {
                lengths[number] = count;
            }
        }

        return (lengths, null);
    }

    private static readonly IReadOnlyDictionary<int, int> Empty = new Dictionary<int, int>();

    private static readonly object Unknown = new();
}
