using System.Globalization;
using JellyMoldCompanion.Model;
using JellyMoldCompanion.Storage;

namespace JellyMoldCompanion.AppData;

// — A person's own ratings and short reviews (design §16 idea 17) —

/// <summary>What an app sends to rate something.</summary>
public sealed record ReviewInput
{
    /// <summary>1 to 10: half stars × 2, so 7 is three and a half stars.</summary>
    public int? Rating { get; init; }

    /// <summary>A few words of the person's own, or null: one paragraph, at most 700 characters.</summary>
    public string? Text { get; init; }

    /// <summary>When the person rated it, by their device's clock. The server's time when left out.</summary>
    public DateTimeOffset? RatedAt { get; init; }
}

/// <summary>
/// Each person's ratings of films, episodes and series, with a few words if they like: theirs alone, kept on their
/// own server whatever device or app they use next. One review a person an item. The last rating made wins, by the time
/// the person made it rather than the order devices reach the server, so a phone that was offline cannot overwrite a
/// newer rating from the iPad. A review the person deletes leaves a marker with the rating and words cleared, so their
/// other devices hear of it.
/// </summary>
public static class Reviews
{
    public const int MaxRating = 10;

    /// <summary>
    /// Characters as a person counts them (an emoji is one), as JellyMold caps it: about eighteen lines of its share
    /// card at twice its height (raised from 280 on 2026-11-30, the maintainer's decision).
    /// </summary>
    public const int MaxTextCharacters = 700;

    /// <summary>A guard on the text's raw length, so a few hundred joined emoji cannot make one enormous character.</summary>
    private const int MaxTextUtf16 = MaxTextCharacters * 10;

    /// <summary>How far ahead of the server's clock a device's may be.</summary>
    public static readonly TimeSpan ClockSlack = TimeSpan.FromMinutes(10);

    public static readonly DateTimeOffset Earliest = new(1990, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>What can be rated: films, episodes and series as a whole. Not seasons, music or home videos.</summary>
    public static readonly IReadOnlySet<MediaKind> Kinds = new HashSet<MediaKind> { MediaKind.Movie, MediaKind.Episode, MediaKind.Series };

    /// <summary>
    /// Rates an item, or rates it again: the rating and words replace the review's whole. Ignored when the person's
    /// review of it (or their deletion of it) is newer than this one.
    /// </summary>
    /// <param name="item">What the item is now, from the library; null when it is not in the library (or not one the
    /// person can see), in which case only an item the person has already reviewed or watched can be rated, from what
    /// was kept of it.</param>
    public static void Put(HistoryStore s, Guid userId, Guid itemId, MediaSnapshot? item, ReviewInput input, DateTimeOffset now)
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
                throw new AppDataException("Films, episodes and series can be rated. Seasons cannot: rate the series, or an episode.");
            }

            s.UpsertMedia(item, now);
        }
        else if (!Known(s, userId, itemId))
        {
            throw new AppDataException("There is no such film, episode or series here.", notFound: true);
        }

        if (Held(s, userId, itemId) is { } held)
        {
            if (at < held.At)
            {
                return;
            }

            if (!held.Deleted && held.Rating == rating && held.Text == text && at == held.At)
            {
                return; // the same review sent again: nothing for other devices to hear
            }
        }

        s.Execute(
            """
            INSERT INTO reviews (user_id, item_id, rating, text, rated_at, deleted, updated_at, updated_seq)
            VALUES ($user, $item, $rating, $text, $at, 0, $now, $seq)
            ON CONFLICT (user_id, item_id) DO UPDATE SET rating = excluded.rating, text = excluded.text,
                rated_at = excluded.rated_at, deleted = 0, updated_at = excluded.updated_at, updated_seq = excluded.updated_seq;
            """,
            ("$user", userId.ToString("N")), ("$item", itemId.ToString("N")), ("$rating", rating), ("$text", text),
            ("$at", at.ToUnixTimeMilliseconds()), ("$now", now.ToUnixTimeMilliseconds()), ("$seq", s.CurrentSeq));
    }

    /// <summary>
    /// Deletes the person's review of an item, unless a newer rating is already here. A marker stays, the rating and
    /// words cleared, so the person's other devices hear of it. False when there was never a review to delete.
    /// </summary>
    /// <param name="deletedAt">When the person deleted it, by their device's clock; the server's time when null.</param>
    public static bool Delete(HistoryStore s, Guid userId, Guid itemId, DateTimeOffset? deletedAt, DateTimeOffset now)
    {
        var at = When(deletedAt, now);
        if (Held(s, userId, itemId) is not { } held)
        {
            return false;
        }

        if (held.Deleted || at < held.At)
        {
            return true;
        }

        s.Execute(
            """
            UPDATE reviews SET rating = NULL, text = NULL, deleted = 1, rated_at = $at, updated_at = $now, updated_seq = $seq
            WHERE user_id = $user AND item_id = $item;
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

    /// <summary>When it was rated: the device's time, if it is a believable one; the server's when none was given.</summary>
    public static DateTimeOffset When(DateTimeOffset? given, DateTimeOffset now)
    {
        if (given is not { } at)
        {
            return now;
        }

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

    private sealed record HeldReview(int? Rating, string? Text, DateTimeOffset At, bool Deleted);

    private static HeldReview? Held(HistoryStore s, Guid userId, Guid itemId)
    {
        using var command = s.Command(
            "SELECT rating, text, rated_at, deleted FROM reviews WHERE user_id = $user AND item_id = $item;",
            ("$user", userId.ToString("N")), ("$item", itemId.ToString("N")));
        using var r = command.ExecuteReader();
        return r.Read()
            ? new HeldReview(r.IsDBNull(0) ? null : r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)), r.GetInt64(3) != 0)
            : null;
    }

    /// <summary>
    /// An item gone from the library (or hidden from the person now) that can still be rated from what was kept of it:
    /// a film, episode or series this person has already reviewed or watched.
    /// </summary>
    private static bool Known(HistoryStore s, Guid userId, Guid itemId) => s.Scalar(
        """
        SELECT 1 FROM media m
        WHERE m.item_id = $item AND m.kind IN ('Movie', 'Episode', 'Series')
          AND (EXISTS (SELECT 1 FROM reviews r WHERE r.user_id = $user AND r.item_id = m.item_id)
               OR EXISTS (SELECT 1 FROM viewings v WHERE v.user_id = $user AND v.item_id = m.item_id));
        """,
        ("$user", userId.ToString("N")), ("$item", itemId.ToString("N"))) is not null;
}
