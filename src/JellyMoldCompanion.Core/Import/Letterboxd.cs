using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using JellyMoldCompanion.Lookup;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Recording;

namespace JellyMoldCompanion.Import;

/// <summary>Which of Letterboxd's export files a CSV is, told by its columns.</summary>
public enum LetterboxdFile
{
    /// <summary><c>diary.csv</c>: Date, Name, Year, Letterboxd URI, Rating, Rewatch, Tags, Watched Date — each viewing logged.</summary>
    Diary,

    /// <summary><c>watched.csv</c>: Date, Name, Year, Letterboxd URI — every film marked watched.</summary>
    Watched,

    /// <summary><c>ratings.csv</c>: Date, Name, Year, Letterboxd URI, Rating — each film's current rating, dated when rated.</summary>
    Ratings,

    /// <summary><c>reviews.csv</c>: as the diary, with the Review's words.</summary>
    Reviews,
}

/// <summary>
/// A Letterboxd export as read (§8.5): the zip from letterboxd.com › Settings › Data › Export, or one of its CSV files.
/// Each file's rows, header first. The zip's other files — likes, lists, the watchlist, deleted entries — are not read.
/// </summary>
public sealed class LetterboxdExport
{
    /// <summary>The most any one file in the zip may be, unpacked.</summary>
    public const long MaxEntryBytes = 64L * 1024 * 1024;

    public Dictionary<LetterboxdFile, List<List<string>>> Files { get; } = [];

    /// <summary>The zip, or one CSV, told apart by the zip's opening bytes.</summary>
    public static LetterboxdExport Read(Stream file)
    {
        var start = new byte[4];
        var read = file.Read(start, 0, 4);
        if (file.CanSeek)
        {
            file.Position = 0;
        }
        else
        {
            file = new ConcatenatedStream(start.AsMemory(0, read), file);
        }

        return read == 4 && start[0] == 'P' && start[1] == 'K' && start[2] == 3 && start[3] == 4
            ? FromZip(file)
            : FromCsv(new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true));
    }

    public static LetterboxdExport FromCsv(TextReader csv)
    {
        var export = new LetterboxdExport();
        var rows = Csv.Read(csv);
        if (rows.Count == 0)
        {
            return export;
        }

        export.Files[Kind(Csv.Header(rows[0]))
            ?? throw new FormatException("This does not look like one of Letterboxd's files: diary.csv, watched.csv, ratings.csv or reviews.csv.")] = rows;
        return export;
    }

    public static LetterboxdExport FromZip(Stream zip)
    {
        var export = new LetterboxdExport();
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            // Only the files at the top: "deleted/reviews.csv" and the like are not the person's current record.
            if (entry.FullName.Contains('/', StringComparison.Ordinal) || entry.FullName.Contains('\\', StringComparison.Ordinal))
            {
                continue;
            }

            LetterboxdFile? named = entry.Name.ToLowerInvariant() switch
            {
                "diary.csv" => LetterboxdFile.Diary,
                "watched.csv" => LetterboxdFile.Watched,
                "ratings.csv" => LetterboxdFile.Ratings,
                "reviews.csv" => LetterboxdFile.Reviews,
                _ => null,
            };
            if (named is not { } kind)
            {
                continue;
            }

            if (entry.Length > MaxEntryBytes)
            {
                throw new FormatException($"{entry.Name} in the zip is larger than {MaxEntryBytes / 1024 / 1024} MB.");
            }

            using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var rows = Csv.Read(reader);
            if (rows.Count > 0)
            {
                export.Files[kind] = rows;
            }
        }

        if (export.Files.Count == 0)
        {
            throw new FormatException("This zip has none of Letterboxd's files: diary.csv, watched.csv, ratings.csv or reviews.csv.");
        }

        return export;
    }

    /// <summary>Which file a header is, by its columns; null when it is none of them.</summary>
    public static LetterboxdFile? Kind(IReadOnlyDictionary<string, int> header)
    {
        if (!header.ContainsKey("name") || !(header.ContainsKey("date") || header.ContainsKey("watched date")))
        {
            return null;
        }

        return header.ContainsKey("review") ? LetterboxdFile.Reviews
            : header.ContainsKey("watched date") ? LetterboxdFile.Diary
            : header.ContainsKey("rating") ? LetterboxdFile.Ratings
            : LetterboxdFile.Watched;
    }

    /// <summary>Every film the export names, once each: title and year, as Letterboxd gives them.</summary>
    public IReadOnlyList<(string Title, int? Year)> Films()
    {
        var films = new Dictionary<string, (string, int?)>();
        foreach (var rows in Files.Values)
        {
            var header = Csv.Header(rows[0]);
            foreach (var row in rows.Skip(1))
            {
                if (Csv.Field(row, header, "name") is { } title)
                {
                    var year = LetterboxdSource.Year(Csv.Field(row, header, "year"));
                    films.TryAdd(LetterboxdSource.FilmKey(title, year), (title, year));
                }
            }
        }

        return films.Values.ToList();
    }

    /// <summary>A stream that gives back the bytes already read from an unseekable one, then the rest of it.</summary>
    private sealed class ConcatenatedStream(ReadOnlyMemory<byte> head, Stream tail) : Stream
    {
        private ReadOnlyMemory<byte> _head = head;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_head.Length > 0)
            {
                var n = Math.Min(count, _head.Length);
                _head[..n].CopyTo(buffer.AsMemory(offset, n));
                _head = _head[n..];
                return n;
            }

            return tail.Read(buffer, offset, count);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// Letterboxd's export (§8.5): history from the diary — and from the watched list, for films never logged in it — and
/// each film's rating and review, as the person's own reviews here. Films only, and <b>no provider ids</b>: matched by
/// title and year, then by the ids TMDB gives for that title and year (looked up beforehand, <see cref="LetterboxdTitles"/>),
/// so fewer land unmatched, and the preview says which.
/// </summary>
public static partial class LetterboxdSource
{
    /// <summary>History from one of Letterboxd's CSV files, as the import read it before ratings were brought in.</summary>
    public static IReadOnlyList<ImportCandidate> Read(TextReader csv, Guid userId, string userName, LibraryIndex library, CountingRules rules) =>
        Build(LetterboxdExport.FromCsv(csv), userId, userName, library, NoIds, rules, unstarredAsHalfStar: false, DateTimeOffset.MaxValue).Viewings;

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> NoIds =
        new Dictionary<string, IReadOnlyDictionary<string, string>>();

    /// <summary>One film as Letterboxd names it, whichever file names it.</summary>
    public static string FilmKey(string title, int? year) =>
        LibraryIndex.Normalise(title) + "|" + year?.ToString(CultureInfo.InvariantCulture);

    public static int? Year(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : null;

    /// <summary>Letterboxd's stars (0.5 to 5, in halves) as a rating here (1 to 10: half stars × 2); null for none.</summary>
    public static int? Rating(string? text) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var stars) && stars > 0
            ? (int)Math.Clamp(Math.Round(stars * 2, MidpointRounding.AwayFromZero), 1, 10)
            : null;

    /// <summary>
    /// A review's words as plain text: Letterboxd keeps a review's formatting as HTML (bold, italics, links, quotes,
    /// line breaks), which here would read as stray tags. Breaks become line breaks — then spaces, as every review is
    /// one paragraph — tags go, and entities are decoded.
    /// </summary>
    public static string? PlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var text = Breaks().Replace(html, "\n");
        text = Tags().Replace(text, string.Empty);
        text = WebUtility.HtmlDecode(text).Trim();
        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex(@"<br\s*/?>|</p>|</blockquote>", RegexOptions.IgnoreCase)]
    private static partial Regex Breaks();

    // Only what looks like a tag: "<3" and "a < b" are the person's words.
    [GeneratedRegex(@"</?[a-zA-Z][^<>]*>")]
    private static partial Regex Tags();

    /// <summary>
    /// The viewings and ratings an export would bring in for one person.
    /// </summary>
    /// <param name="tmdb">TMDB's ids for films not found in the library by title, by <see cref="FilmKey"/>.</param>
    /// <param name="unstarredAsHalfStar">Bring in reviews with no stars at half a star, as the person chose; else they are
    /// counted and left out.</param>
    /// <param name="now">No rating is dated later than this: a date alone is read as midday.</param>
    public static (IReadOnlyList<ImportCandidate> Viewings, IReadOnlyList<ImportReviewCandidate> Reviews) Build(
        LetterboxdExport export, Guid userId, string userName, LibraryIndex library,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> tmdb, CountingRules rules, bool unstarredAsHalfStar,
        DateTimeOffset now)
    {
        var films = new Dictionary<string, (MediaSnapshot Item, bool Matched)>();
        (MediaSnapshot Item, bool Matched) Film(string title, int? year)
        {
            var key = FilmKey(title, year);
            if (!films.TryGetValue(key, out var film))
            {
                var none = new Dictionary<string, string>();
                var ids = tmdb.GetValueOrDefault(key);
                var matched = library.Film(none, title, year) ?? (ids is null ? null : library.Film(ids, null, null));
                film = matched is not null
                    ? (matched, true)
                    : (Unmatched.Film(title, year, ids ?? none), false);
                films[key] = film;
            }

            return film;
        }

        // — History: the diary; the watched list for films the diary never logged, or alone —
        var viewings = new List<ImportCandidate>();
        var logged = new HashSet<string>();
        foreach (var kind in new[] { LetterboxdFile.Diary, LetterboxdFile.Watched })
        {
            if (!export.Files.TryGetValue(kind, out var rows))
            {
                continue;
            }

            var header = Csv.Header(rows[0]);
            foreach (var row in rows.Skip(1))
            {
                var title = Csv.Field(row, header, "name");
                var dateText = Csv.Field(row, header, "watched date") ?? Csv.Field(row, header, "date");
                if (string.IsNullOrWhiteSpace(title) || !Csv.TryDate(dateText, out var when))
                {
                    continue;
                }

                var year = Year(Csv.Field(row, header, "year"));
                var key = FilmKey(title, year);
                if (kind == LetterboxdFile.Diary)
                {
                    logged.Add(key);
                }
                else if (logged.Contains(key))
                {
                    continue;
                }

                var (item, matched) = Film(title, year);
                var uri = Csv.Field(row, header, "letterboxd uri") ?? title + "|" + year;
                viewings.Add(TraktExportSource.Watched(userId, userName, item, matched, uri + "|" + dateText, when, rules));
            }
        }

        // — Ratings and reviews: one a film, its current rating with its newest words —
        var stars = new Dictionary<string, (int? Rating, DateTimeOffset At)>();
        var words = new Dictionary<string, (string? Text, int? Rating, DateTimeOffset At)>();
        var names = new Dictionary<string, (string Title, int? Year)>();

        void Each(LetterboxdFile kind, Action<string, List<string>, Dictionary<string, int>, DateTimeOffset> take)
        {
            if (!export.Files.TryGetValue(kind, out var rows))
            {
                return;
            }

            var header = Csv.Header(rows[0]);
            foreach (var row in rows.Skip(1))
            {
                var title = Csv.Field(row, header, "name");
                if (string.IsNullOrWhiteSpace(title) || !Csv.TryDate(Csv.Field(row, header, "date"), out var at))
                {
                    continue;
                }

                var year = Year(Csv.Field(row, header, "year"));
                var key = FilmKey(title, year);
                names.TryAdd(key, (title, year));
                take(key, row, header, at < now ? at : now);
            }
        }

        if (export.Files.ContainsKey(LetterboxdFile.Ratings) || export.Files.ContainsKey(LetterboxdFile.Reviews))
        {
            Each(LetterboxdFile.Ratings, (key, row, header, at) => stars[key] = (Rating(Csv.Field(row, header, "rating")), at));
            Each(LetterboxdFile.Reviews, (key, row, header, at) =>
            {
                var text = PlainText(Csv.Field(row, header, "review"));
                // The newest review with words; a later one in the file wins a tie.
                if (text is not null && (!words.TryGetValue(key, out var held) || at >= held.At))
                {
                    words[key] = (text, Rating(Csv.Field(row, header, "rating")), at);
                }
            });
        }
        else
        {
            // A diary alone: the rating of each film's latest entry that has one.
            Each(LetterboxdFile.Diary, (key, row, header, at) =>
            {
                if (Rating(Csv.Field(row, header, "rating")) is { } rating && (!stars.TryGetValue(key, out var held) || at >= held.At))
                {
                    stars[key] = (rating, at);
                }
            });
        }

        var reviews = new List<ImportReviewCandidate>();
        foreach (var (key, (title, year)) in names)
        {
            var hasStars = stars.TryGetValue(key, out var rated);
            var hasWords = words.TryGetValue(key, out var written);
            var rating = (hasStars ? rated.Rating : null) ?? (hasWords ? written.Rating : null);
            if (rating is null && !hasWords)
            {
                continue;
            }

            var at = hasStars && hasWords ? (rated.At > written.At ? rated.At : written.At)
                : hasStars ? rated.At
                : written.At;
            var halfStar = rating is null && unstarredAsHalfStar;
            var (item, matched) = Film(title, year);
            reviews.Add(new ImportReviewCandidate
            {
                UserId = userId,
                UserName = userName,
                Item = item,
                Matched = matched,
                Rating = halfStar ? 1 : rating,
                Text = hasWords ? written.Text : null,
                RatedAt = at,
                AtHalfStar = halfStar,
            });
        }

        return (viewings, reviews);
    }
}

/// <summary>
/// TMDB's ids for films Letterboxd names that the library did not match by title (§8.5), through the server's own TMDb
/// provider — the one <c>/Titles/Search</c> uses. A film found here may be in the library after all, under another
/// title; one that is not is kept with the id, so a rating of it meets the library's copy once there is one.
/// </summary>
public static class LetterboxdTitles
{
    /// <summary>What the lookups found, by <see cref="LetterboxdSource.FilmKey"/>, and how they went.</summary>
    public sealed record Found(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Ids, int Asked, int Unanswered, bool Unavailable, int NotAsked);

    /// <param name="budget">After this long no more films are looked up; the rest are kept with their title alone.</param>
    public static async Task<Found> IdentifyAsync(ITitleSource source, IReadOnlyList<(string Title, int? Year)> films,
        int concurrency, TimeSpan budget, CancellationToken token)
    {
        var ids = new System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyDictionary<string, string>>();
        var asked = 0;
        var unanswered = 0;
        var unavailable = false;
        var deadline = DateTimeOffset.UtcNow + budget;
        using var gate = new SemaphoreSlim(Math.Max(1, concurrency));

        async Task One((string Title, int? Year) film)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // TMDB is not there at all (no provider, or it fails every time): stop asking, rather than waiting on each.
                if (Volatile.Read(ref unavailable) || DateTimeOffset.UtcNow > deadline)
                {
                    return;
                }

                Interlocked.Increment(ref asked);
                var results = await source.SearchAsync(TitleKind.Movie, film.Title, token).ConfigureAwait(false);
                if (Pick(results, film.Title, film.Year) is { } found)
                {
                    ids[LetterboxdSource.FilmKey(film.Title, film.Year)] = found;
                }
            }
            catch (TitleSourceUnavailableException)
            {
                if (Interlocked.Increment(ref unanswered) >= 5 && ids.IsEmpty)
                {
                    Volatile.Write(ref unavailable, true);
                }
            }
            finally
            {
                gate.Release();
            }
        }

        await Task.WhenAll(films.Select(One)).ConfigureAwait(false);
        return new Found(ids, asked, unanswered, unavailable, films.Count - asked);
    }

    /// <summary>
    /// The one result that is this film: the same title — as the library compares titles — and year, or a year either
    /// side (release dates differ by country); with no year, the only one of that title. Its TMDb and IMDb ids.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? Pick(IReadOnlyList<TitleCandidate> results, string title, int? year)
    {
        var name = LibraryIndex.Normalise(title);
        var same = results.Where(r => r.Name is { } n && LibraryIndex.Normalise(n) == name && Ids(r).ContainsKey("Tmdb")).ToList();
        var pick = same.FirstOrDefault(r => year is not null && r.ProductionYear == year)
                   ?? same.FirstOrDefault(r => year is not null && r.ProductionYear is { } y && Math.Abs(y - year.Value) == 1)
                   ?? (year is null && same.Count == 1 ? same[0] : null);
        return pick is null ? null : Ids(pick);
    }

    private static Dictionary<string, string> Ids(TitleCandidate candidate) =>
        (candidate.ProviderIds ?? new Dictionary<string, string?>())
            .Where(p => p.Key is "Tmdb" or "Imdb" && !string.IsNullOrWhiteSpace(p.Value))
            .ToDictionary(p => p.Key, p => p.Value!.Trim());
}
