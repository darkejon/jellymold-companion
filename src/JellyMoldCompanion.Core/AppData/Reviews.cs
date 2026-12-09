using System.Globalization;
using JellyMoldCompanion.Elsewhere;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Storage;

namespace JellyMoldCompanion.AppData;

// — A person's own ratings and short reviews (design §16 idea 17) —

/// <summary>What an app sends to rate something.</summary>
public sealed record ReviewInput
{
    /// <summary>1 to 10: half stars × 2, so 7 is three and a half stars.</summary>
    public int? Rating { get; init; }

    /// <summary>
    /// The person's words, or null: one paragraph, at most <see cref="Reviews.MaxTextCharacters"/> characters. JellyMold
    /// lets a person type 700 and shows that much; a longer review is one brought in from Letterboxd.
    /// </summary>
    public string? Text { get; init; }

    /// <summary>When the person rated it, by their device's clock. The server's time when left out.</summary>
    public DateTimeOffset? RatedAt { get; init; }
}

/// <summary>What became of a rating: written, the same as held already, or older than the one held (which stays).</summary>
public enum ReviewOutcome
{
    Saved,
    Unchanged,
    Older,
}

/// <summary>A rating of a title from anywhere, as <c>POST /Reviews</c> takes it (§7a).</summary>
public sealed record TitleReviewInput
{
    public TitleInput? Item { get; init; }
    public int? Rating { get; init; }
    public string? Text { get; init; }
    public DateTimeOffset? RatedAt { get; init; }
    /// <summary>Deletes the person's review of the title instead, as of <c>RatedAt</c>.</summary>
    public bool Deleted { get; init; }
}

/// <summary>
/// <c>Saved</c>, <c>Deleted</c>, <c>Unchanged</c>, <c>Older</c> (a newer rating or deletion is held, and stays) or
/// <c>Rejected</c> with a reason; and the item here the review is kept under.
/// </summary>
public sealed record TitleReviewOutcome(string Result, string? Reason, Guid? ItemId);

/// <summary>
/// Each person's ratings of films, episodes, seasons and series, with a few words if they like: theirs alone, kept on their
/// own server whatever device or app they use next. One review a person a title, whichever copy of it, or server, they
/// rated it on: found by the title's provider ids, and kept under this library's copy once it has one (§7a). The last
/// rating made wins, by the time the person made it rather than the order devices reach the server, so a phone that was
/// offline cannot overwrite a newer rating from the iPad. A review the person deletes leaves a marker with the rating and
/// words cleared, so their other devices hear of it.
/// </summary>
public static class Reviews
{
    public const int MaxRating = 10;

    /// <summary>
    /// The most words a review keeps, in characters as a person counts them (an emoji is one). JellyMold lets a person
    /// type 700 — about eighteen lines of its share card at twice its height (raised from 280 on 2026-11-30) — and shows
    /// no more than that; reviews brought in from Letterboxd are kept whole, however long (the maintainer, 2026-12-09),
    /// so the limit here is only a guard. <c>/Info</c> gives it as <c>Reviews.TextCharacters</c>, which an app fits what
    /// it sends to: a whole review then reaches every server that keeps one.
    /// </summary>
    public const int MaxTextCharacters = 100_000;

    /// <summary>A guard on the text's raw length, so a few hundred joined emoji cannot make one enormous character.</summary>
    private const int MaxTextUtf16 = MaxTextCharacters * 10;

    /// <summary>How far ahead of the server's clock a device's may be.</summary>
    public static readonly TimeSpan ClockSlack = TimeSpan.FromMinutes(10);

    public static readonly DateTimeOffset Earliest = new(1990, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>What can be rated: films, episodes, seasons and series as a whole. Not music or home videos.</summary>
    public static readonly IReadOnlySet<MediaKind> Kinds = new HashSet<MediaKind> { MediaKind.Movie, MediaKind.Episode, MediaKind.Season, MediaKind.Series };

    /// <summary>
    /// Rates an item, or rates it again: the rating and words replace the review's whole. Ignored when the person's
    /// review of it (or their deletion of it) is newer than this one.
    /// </summary>
    /// <param name="item">What the item is now, from the library; null when it is not in the library (or not one the
    /// person can see), in which case only an item the person has already reviewed or watched can be rated, from what
    /// was kept of it.</param>
    public static ReviewOutcome Put(HistoryStore s, Guid userId, Guid itemId, MediaSnapshot? item, ReviewInput input, DateTimeOffset now)
    {
        if (input.Rating is not { } rating || rating is < 1 or > MaxRating)
        {
            throw new AppDataException("A rating is 1 to 10: half stars × 2, so 7 is three and a half stars.");
        }

        var text = Text(input.Text);
        var at = When(input.RatedAt, now);

        if (item is not null)
        {
            if (item.ItemId != itemId || !Kinds.Contains(item.Kind))
            {
                throw new AppDataException("Films, episodes, seasons and series can be rated, and nothing else.");
            }

            s.UpsertMedia(item, now);
        }
        else if (!Known(s, userId, itemId))
        {
            throw new AppDataException("There is no such film, episode, season or series here.", notFound: true);
        }

        return Save(s, userId, itemId, rating, text, at, now, importId: null);
    }

    /// <summary>
    /// A rating an import brings in (§8.5), for an item already in <c>media</c>: written as the person's own would be —
    /// the latest wins — and marked as the import's, so undoing the import takes it back.
    /// </summary>
    public static ReviewOutcome Import(HistoryStore s, Guid userId, Guid itemId, int rating, string? text, DateTimeOffset at,
        Guid importId, DateTimeOffset now)
    {
        if (rating is < 1 or > MaxRating)
        {
            throw new AppDataException("A rating is 1 to 10: half stars × 2, so 7 is three and a half stars.");
        }

        return Save(s, userId, itemId, rating, Cut(text).Text, at, now, importId);
    }

    /// <summary>
    /// Takes back the reviews an import wrote that are still as it left them — not ones the person has since rated or
    /// deleted themselves. Each leaves a deletion marker, so the person's devices hear of it, still marked as the
    /// import's, so importing the same file again brings it back. How many were taken back.
    /// </summary>
    public static int UndoImport(HistoryStore s, Guid importId, DateTimeOffset now)
    {
        var at = When(null, now);
        return s.Execute(
            """
            UPDATE reviews SET rating = NULL, text = NULL, deleted = 1, rated_at = $at, updated_at = $now, updated_seq = $seq
            WHERE import_id = $import AND deleted = 0;
            """,
            ("$import", importId.ToString("N")), ("$at", at.ToUnixTimeMilliseconds()), ("$now", now.ToUnixTimeMilliseconds()),
            ("$seq", s.CurrentSeq));
    }

    /// <summary>
    /// Writes a checked rating of an item already in <c>media</c>. One review a person a title: a review of the same
    /// title under another item — one kept from another server, a copy since replaced in the library — is this one, and
    /// moves to this item (§7a).
    /// </summary>
    /// <param name="importId">The import writing it; null when it is the person's own, which makes the review theirs
    /// rather than an import's.</param>
    private static ReviewOutcome Save(HistoryStore s, Guid userId, Guid itemId, int rating, string? text, DateTimeOffset at,
        DateTimeOffset now, Guid? importId)
    {
        if (Latest(s, userId, itemId) is { } held)
        {
            // An undo's marker does not stand in an import's way: importing the file again brings its reviews back.
            var undone = held.Deleted && held.ImportId is not null && importId is not null;
            if (at < held.At && !undone)
            {
                return ReviewOutcome.Older;
            }

            // The words cut short by JellyMold, sent back: the whole words stay (see KeepsWholeWords).
            if (!held.Deleted && KeepsWholeWords(held.Text, held.Rating, held.At, rating, text, at))
            {
                text = held.Text;
            }

            if (!held.Deleted && held.Rating == rating && held.Text == text && at == held.At && held.ItemId == itemId)
            {
                return ReviewOutcome.Unchanged; // the same review sent again: nothing for other devices to hear
            }

            if (held.ItemId != itemId && !Has(s, userId, itemId))
            {
                s.Execute(
                    "UPDATE reviews SET item_id = $to WHERE user_id = $user AND item_id = $from;",
                    ("$user", userId.ToString("N")), ("$from", held.ItemId.ToString("N")), ("$to", itemId.ToString("N")));
            }
        }

        s.Execute(
            """
            INSERT INTO reviews (user_id, item_id, rating, text, rated_at, deleted, updated_at, updated_seq, import_id)
            VALUES ($user, $item, $rating, $text, $at, 0, $now, $seq, $import)
            ON CONFLICT (user_id, item_id) DO UPDATE SET rating = excluded.rating, text = excluded.text,
                rated_at = excluded.rated_at, deleted = 0, updated_at = excluded.updated_at, updated_seq = excluded.updated_seq,
                import_id = excluded.import_id;
            """,
            ("$user", userId.ToString("N")), ("$item", itemId.ToString("N")), ("$rating", rating), ("$text", text),
            ("$at", at.ToUnixTimeMilliseconds()), ("$now", now.ToUnixTimeMilliseconds()), ("$seq", s.CurrentSeq),
            ("$import", importId?.ToString("N")));
        return ReviewOutcome.Saved;
    }

    /// <summary>
    /// Whether a review sent with words cut short is the held one's words, which then stay whole. JellyMold shows and
    /// lets a person type <see cref="ShownTextCharacters"/>, and a device may hold no more than that of a longer review
    /// (its iCloud copy is cut to fit), so its words come back cut:
    /// <list type="bullet">
    /// <item><b>The same review sent again</b> — the same stars and <c>RatedAt</c> — cut anywhere, with or without an ellipsis.</item>
    /// <item><b>New stars on a long review</b> — a newer <c>RatedAt</c> — from a device that holds only its start: the new
    /// stars and time are taken, and the words stay whole, when the words held are longer than JellyMold shows and the
    /// words sent are their start ending in "…" (JellyMold's cut, at a space), or exactly the first
    /// <see cref="ShownTextCharacters"/> characters (what a build before 0.15.0 kept). A person cannot type either: the
    /// editor does not show a long review's words to cut.</item>
    /// </list>
    /// </summary>
    public static bool KeepsWholeWords(string? held, int? heldRating, DateTimeOffset heldAt, int rating, string? sent, DateTimeOffset at)
    {
        if (!IsCutCopy(held, sent))
        {
            return false;
        }

        if (at == heldAt)
        {
            return heldRating == rating;
        }

        return at > heldAt && Characters(held!) > ShownTextCharacters
               && (sent!.EndsWith('…') || sent == FirstCharacters(held!, ShownTextCharacters).TrimEnd());
    }

    /// <summary>What JellyMold shows of a review's words, and lets a person type.</summary>
    public const int ShownTextCharacters = 700;

    private static int Characters(string text) => new StringInfo(text).LengthInTextElements;

    private static string FirstCharacters(string text, int count)
    {
        var characters = StringInfo.GetTextElementEnumerator(text);
        var kept = new System.Text.StringBuilder();
        for (var n = 0; n < count && characters.MoveNext(); n++)
        {
            kept.Append(characters.GetTextElement());
        }

        return kept.ToString();
    }

    /// <summary>
    /// Whether <paramref name="sent"/> is <paramref name="held"/> cut short: its start, perhaps ending in an ellipsis.
    /// </summary>
    public static bool IsCutCopy(string? held, string? sent)
    {
        if (held is null || string.IsNullOrEmpty(sent) || sent.Length >= held.Length)
        {
            return false;
        }

        var start = sent.EndsWith('…') ? sent[..^1] : sent.EndsWith("...", StringComparison.Ordinal) ? sent[..^3] : sent;
        start = start.TrimEnd();
        return start.Length > 0 && held.StartsWith(start, StringComparison.Ordinal);
    }

    /// <summary>
    /// Rates a title from anywhere (§7a): this library's copy where the person can see one, else the title as kept
    /// here, else kept now from what the app says. With <c>Deleted</c>, deletes the person's review of it, if any.
    /// </summary>
    public static TitleReviewOutcome PutTitle(HistoryStore s, Guid userId, TitleReviewInput input, Titles.LibraryLookup? library, DateTimeOffset now)
    {
        TitleReviewOutcome Reject(string reason) => new("Rejected", reason, null);

        if (Titles.Snapshot(input.Item, Kinds, fallback: null, out _) is not { } title)
        {
            return input.Item?.Type is "Audio" or "AudioBook" or "Video" or "MusicAlbum" or "BoxSet"
                ? Reject("notRateable")
                : Reject("badItem");
        }

        DateTimeOffset at;
        try
        {
            at = When(input.RatedAt, now);
        }
        catch (AppDataException)
        {
            return Reject(input.RatedAt > now ? "inTheFuture" : "tooOld");
        }

        if (input.Deleted)
        {
            var keys = MediaKeys.For(title);
            var found = keys.Count > 0 ? Owned(s, userId, keys) : null;
            found ??= Has(s, userId, title.ItemId) ? title.ItemId : null;
            if (found is not { } itemId)
            {
                return new TitleReviewOutcome("Unchanged", null, null);
            }

            return new TitleReviewOutcome(Erase(s, userId, itemId, at, now) ? "Deleted" : "Unchanged", null, itemId);
        }

        if (input.Rating is not { } rating || rating is < 1 or > MaxRating)
        {
            return Reject("badRating");
        }

        string? text;
        try
        {
            text = Text(input.Text);
        }
        catch (AppDataException)
        {
            return Reject("tooLong");
        }

        var resolved = Titles.Resolve(s, userId, title, library, now);
        return new TitleReviewOutcome(Save(s, userId, resolved, rating, text, at, now, importId: null).ToString(), null, resolved);
    }

    /// <summary>
    /// Deletes the person's review of an item, unless a newer rating is already here. A marker stays, the rating and
    /// words cleared, so the person's other devices hear of it. False when there was never a review to delete.
    /// </summary>
    /// <param name="deletedAt">When the person deleted it, by their device's clock; the server's time when null.</param>
    public static bool Delete(HistoryStore s, Guid userId, Guid itemId, DateTimeOffset? deletedAt, DateTimeOffset now)
    {
        var at = When(deletedAt, now);
        if (Latest(s, userId, itemId) is null)
        {
            return false;
        }

        Erase(s, userId, itemId, at, now);
        return true;
    }

    /// <summary>
    /// Clears the person's review of the title — under this item, or any other the title is kept under — unless they
    /// rated it again after <paramref name="at"/>. True when something was cleared.
    /// </summary>
    private static bool Erase(HistoryStore s, Guid userId, Guid itemId, DateTimeOffset at, DateTimeOffset now)
    {
        if (Latest(s, userId, itemId) is not { } held || held.Deleted || at < held.At)
        {
            return false;
        }

        // The person's own deletion: the review is no longer an import's to take back or bring back.
        s.Execute(
            $"""
            UPDATE reviews SET rating = NULL, text = NULL, deleted = 1, rated_at = $at, updated_at = $now, updated_seq = $seq,
                import_id = NULL
            WHERE user_id = $user AND deleted = 0 AND rated_at <= $at AND ({SameTitle});
            """,
            ("$user", userId.ToString("N")), ("$item", itemId.ToString("N")), ("$at", at.ToUnixTimeMilliseconds()),
            ("$now", now.ToUnixTimeMilliseconds()), ("$seq", s.CurrentSeq));
        return true;
    }

    /// <summary>The words as kept: one paragraph, trimmed, null for none, refused when too long.</summary>
    public static string? Text(string? text)
    {
        var trimmed = text is null ? null : OneParagraph(text).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > MaxTextUtf16 || new StringInfo(trimmed).LengthInTextElements > MaxTextCharacters)
        {
            throw new AppDataException($"A review's words are at most {MaxTextCharacters} characters.");
        }

        return trimmed;
    }

    /// <summary>
    /// The words as kept, for an import: as <see cref="Text"/>, but cut to the limit with an ellipsis rather than
    /// refused, and saying so.
    /// </summary>
    public static (string? Text, bool Cut) Cut(string? text)
    {
        var trimmed = text is null ? null : OneParagraph(text).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return (null, false);
        }

        if (trimmed.Length <= MaxTextUtf16 && new StringInfo(trimmed).LengthInTextElements <= MaxTextCharacters)
        {
            return (trimmed, false);
        }

        var characters = StringInfo.GetTextElementEnumerator(trimmed);
        var kept = new System.Text.StringBuilder();
        var count = 0;
        while (count < MaxTextCharacters - 1 && kept.Length < MaxTextUtf16 - 16 && characters.MoveNext())
        {
            kept.Append(characters.GetTextElement());
            count++;
        }

        return (kept.ToString().TrimEnd() + "…", true);
    }

    /// <summary>
    /// Line breaks as spaces, pasted ones included: the words are one paragraph, since a blank line takes a card's room
    /// without counting against the limit. JellyMold's own rule (<c>ViewerRating.flattened</c>): each break becomes a
    /// space, unless a space is there already. A CR LF is one break, as a person sees it.
    /// </summary>
    public static string OneParagraph(string text)
    {
        if (text.IndexOfAny(['\n', '\r', '\u000B', '\u000C', '\u0085', '\u2028', '\u2029']) < 0)
        {
            return text;
        }

        var paragraph = new System.Text.StringBuilder(text.Length);
        var characters = StringInfo.GetTextElementEnumerator(text);
        while (characters.MoveNext())
        {
            var character = characters.GetTextElement();
            if (character is "\r\n" or "\n" or "\r" or "\u000B" or "\u000C" or "\u0085" or "\u2028" or "\u2029")
            {
                if (paragraph.Length == 0 || paragraph[^1] != ' ')
                {
                    paragraph.Append(' ');
                }
            }
            else
            {
                paragraph.Append(character);
            }
        }

        return paragraph.ToString();
    }

    /// <summary>
    /// When it was rated: the device's time, if it is a believable one; the server's when none was given. To the
    /// millisecond, as it is kept, so the same rating sent again is seen to be the same.
    /// </summary>
    public static DateTimeOffset When(DateTimeOffset? given, DateTimeOffset now)
    {
        if (given is not { } exact)
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        }

        var at = DateTimeOffset.FromUnixTimeMilliseconds(exact.ToUnixTimeMilliseconds());

        if (at > now + ClockSlack)
        {
            throw new AppDataException("RatedAt is in the future. Is the device's clock right?");
        }

        if (at < Earliest)
        {
            throw new AppDataException("RatedAt is before 1990.");
        }

        return at;
    }

    /// <summary>A review of this item, or of any item sharing a media key with it: the same title (§7, §7a).</summary>
    private const string SameTitle =
        "item_id = $item OR item_id IN (SELECT k2.item_id FROM media_keys k1 JOIN media_keys k2 ON k2.key = k1.key WHERE k1.item_id = $item)";

    private sealed record HeldReview(Guid ItemId, int? Rating, string? Text, DateTimeOffset At, bool Deleted, Guid? ImportId);

    /// <summary>The person's latest review of the title, deletions included, under whichever item it is kept.</summary>
    private static HeldReview? Latest(HistoryStore s, Guid userId, Guid itemId)
    {
        using var command = s.Command(
            $"""
            SELECT item_id, rating, text, rated_at, deleted, import_id FROM reviews
            WHERE user_id = $user AND ({SameTitle})
            ORDER BY rated_at DESC, item_id = $item DESC LIMIT 1;
            """,
            ("$user", userId.ToString("N")), ("$item", itemId.ToString("N")));
        using var r = command.ExecuteReader();
        return r.Read()
            ? new HeldReview(Guid.Parse(r.GetString(0)), r.IsDBNull(1) ? null : r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)), r.GetInt64(4) != 0,
                r.IsDBNull(5) ? null : Guid.Parse(r.GetString(5)))
            : null;
    }

    private static bool Has(HistoryStore s, Guid userId, Guid itemId) => s.Scalar(
        "SELECT 1 FROM reviews WHERE user_id = $user AND item_id = $item;",
        ("$user", userId.ToString("N")), ("$item", itemId.ToString("N"))) is not null;

    /// <summary>An item the person has a review of, among those answering to any of these keys.</summary>
    private static Guid? Owned(HistoryStore s, Guid userId, IReadOnlyList<string> keys)
    {
        var names = keys.Select((_, i) => "$k" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var parameters = keys.Select((k, i) => (names[i], (object?)k)).Append(("$user", userId.ToString("N"))).ToArray();
        return s.Scalar(
            $"""
            SELECT r.item_id FROM reviews r
            WHERE r.user_id = $user AND r.item_id IN (SELECT item_id FROM media_keys WHERE key IN ({string.Join(", ", names)}))
            ORDER BY r.rated_at DESC LIMIT 1;
            """,
            parameters) is string id ? Guid.Parse(id) : null;
    }

    /// <summary>
    /// An item gone from the library (or hidden from the person now) that can still be rated from what was kept of it:
    /// a film, episode, season or series this person has already reviewed or watched.
    /// </summary>
    private static bool Known(HistoryStore s, Guid userId, Guid itemId) => s.Scalar(
        """
        SELECT 1 FROM media m
        WHERE m.item_id = $item AND m.kind IN ('Movie', 'Episode', 'Season', 'Series')
          AND (EXISTS (SELECT 1 FROM reviews r WHERE r.user_id = $user AND r.item_id = m.item_id)
               OR EXISTS (SELECT 1 FROM viewings v WHERE v.user_id = $user AND v.item_id = m.item_id));
        """,
        ("$user", userId.ToString("N")), ("$item", itemId.ToString("N"))) is not null;
}
