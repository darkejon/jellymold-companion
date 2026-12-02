namespace JellyMoldCompanion.Notifications;

/// <summary>How many episodes a season has in all, as the notice tells the relay: not how many are in the batch.</summary>
public sealed record SeasonLength(int Season, int Episodes);

/// <summary>An episode of the season as the library holds it: a file, or a missing-episode placeholder.</summary>
public sealed record LibraryEpisode(int? Season, int? Episode, int? EpisodeEnd, bool Placeholder);

/// <summary>
/// Each season's full length, for the new-episodes notice (design §16 idea 16, decided 2026-12-01). The library knows
/// only what has arrived, so "Episodes 1 to 10 of season 1" could be all of season 1 or the start of a longer one; with
/// the length the relay can say "Season 1 is ready to watch, all 10 episodes", or "Episodes 1 to 5 of 10".
///
/// Lengths come from TMDB, through Jellyfin's own TMDb client (<see cref="TmdbSeries"/>), and failing that from
/// missing-episode placeholders, where a plugin such as TVDb's has made them. A length is only ever left out, never
/// guessed: a season whose length is unknown, or doubtful, is not sent, and the relay words it as before.
/// </summary>
public static class SeasonLengths
{
    /// <summary>The relay reads no length above this.</summary>
    public const int Longest = 1000;

    /// <summary>A file said to hold more episodes than this is taken to hold its first alone.</summary>
    public const int MostInOneFile = 10;

    /// <summary>The seasons of a batch worth a length, in order: numbered, and not specials (season 0).</summary>
    public static IReadOnlyList<int> Seasons(IEnumerable<EpisodeFacts> episodes) =>
        episodes.Where(e => e.Season > 0).Select(e => e.Season!.Value).Distinct().Order().ToList();

    /// <summary>
    /// The episode numbers one file stands for. A double episode (<c>S01E01-E02</c>) is both, so a season of nine files
    /// and ten episodes can still read as whole; anything else, its own number.
    /// </summary>
    public static IReadOnlyList<int?> Numbers(int? episode, int? end) =>
        episode is { } first && end is { } last && last > first && last - first < MostInOneFile
            ? Enumerable.Range(first, last - first + 1).Select(n => (int?)n).ToList()
            : [episode];

    /// <summary>
    /// The lengths to send, one for each season of the batch that has one: TMDB's, or else the placeholders'. A length
    /// shorter than an episode number the library or the batch already holds in that season is left out: the source
    /// numbers the season differently (a split season, another order), and a wrong "all 10 episodes" is worse than none.
    /// </summary>
    /// <param name="batch">The episodes being told about.</param>
    /// <param name="looked">Season lengths as TMDB has them; null or empty when it could not be asked.</param>
    /// <param name="library">Every episode the library holds in the batch's seasons, placeholders too.</param>
    public static IReadOnlyList<SeasonLength> Choose(
        IEnumerable<EpisodeFacts> batch, IReadOnlyDictionary<int, int>? looked, IEnumerable<LibraryEpisode>? library = null)
    {
        var episodes = batch.ToList();
        var held = (library ?? []).Where(e => e.Season > 0).ToList();

        // The highest number already here in each season, from files alone.
        var highest = new Dictionary<int, int>();
        void Note(int? season, int? number)
        {
            if (season is > 0 && number is > 0)
            {
                highest[season.Value] = Math.Max(highest.GetValueOrDefault(season.Value), number.Value);
            }
        }

        foreach (var e in episodes)
        {
            foreach (var n in Numbers(e.Episode, e.EpisodeEnd))
            {
                Note(e.Season, n);
            }
        }

        foreach (var e in held.Where(e => !e.Placeholder))
        {
            foreach (var n in Numbers(e.Episode, e.EpisodeEnd))
            {
                Note(e.Season, n);
            }
        }

        var placeholders = FromPlaceholders(held);
        var chosen = new List<SeasonLength>();
        foreach (var season in Seasons(episodes))
        {
            int?[] candidates = [looked?.GetValueOrDefault(season), placeholders.GetValueOrDefault(season)];
            if (candidates.FirstOrDefault(n => n is > 0 and <= Longest && n >= highest.GetValueOrDefault(season)) is { } length)
            {
                chosen.Add(new SeasonLength(season, length));
            }
        }

        return chosen;
    }

    /// <summary>
    /// A season's length from missing-episode placeholders: where a season has any, a provider listed the whole season,
    /// so its highest number, file or placeholder, is the last episode. A season with none says nothing: it may be
    /// complete, or nothing ever listed it.
    /// </summary>
    public static IReadOnlyDictionary<int, int> FromPlaceholders(IEnumerable<LibraryEpisode> library)
    {
        var lengths = new Dictionary<int, int>();
        foreach (var season in library.Where(e => e.Season > 0).GroupBy(e => e.Season!.Value))
        {
            if (!season.Any(e => e.Placeholder))
            {
                continue;
            }

            var last = season.SelectMany(e => Numbers(e.Episode, e.EpisodeEnd)).Max();
            if (last is > 0)
            {
                lengths[season.Key] = last.Value;
            }
        }

        return lengths;
    }
}
