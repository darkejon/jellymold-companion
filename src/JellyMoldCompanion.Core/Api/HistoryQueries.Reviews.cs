using System.Globalization;
using Microsoft.Data.Sqlite;

namespace JellyMoldCompanion.Api;

/// <summary>The reads behind a person's own ratings and short reviews (design §16 idea 17).</summary>
public sealed partial class HistoryQueries
{
    private static readonly string ReviewSelect =
        $"SELECT r.item_id, r.rating, r.text, r.rated_at, r.deleted, r.updated_at, {MediaColumns}, r.updated_seq FROM reviews r JOIN media m ON m.item_id = r.item_id";

    private const int ReviewColumnCount = 6;

    /// <summary>
    /// The person's review of a title, a deletion's marker included: of this item, or of the same title under another —
    /// kept from another server, or an earlier copy (§7a). The latest, where there are two. Null when they never
    /// reviewed it.
    /// </summary>
    /// <param name="keys">The item's media keys, for an item the plugin has not written down yet: one in the library
    /// nobody has played or rated here. Its keys are read from <c>media_keys</c> otherwise.</param>
    public Review? Review(Guid userId, Guid itemId, IReadOnlyList<string>? keys = null)
    {
        using var c = _database.Open(readOnly: true);
        var names = (keys ?? []).Select((_, i) => "$k" + i.ToString(CultureInfo.InvariantCulture)).ToList();
        var given = names.Count == 0 ? string.Empty : $" OR r.item_id IN (SELECT item_id FROM media_keys WHERE key IN ({string.Join(", ", names)}))";
        var parameters = new List<(string, object?)> { ("$u", Id(userId)), ("$i", Id(itemId)) };
        parameters.AddRange((keys ?? []).Select((k, i) => (names[i], (object?)k)));
        return ReadReviews(c, $"""
            {ReviewSelect}
            WHERE r.user_id = $u AND (r.item_id = $i
                OR r.item_id IN (SELECT k2.item_id FROM media_keys k1 JOIN media_keys k2 ON k2.key = k1.key WHERE k1.item_id = $i){given})
            ORDER BY r.rated_at DESC, r.item_id = $i DESC LIMIT 1;
            """, parameters.ToArray(), out _).FirstOrDefault();
    }

    /// <summary>
    /// The person's reviews changed since a token, deletions included — everything, in pages, when there is no token.
    /// A token from another database (a restore) starts again from the beginning, as the history's feed does (§9.4).
    /// </summary>
    public ReviewFeed Reviews(Guid userId, string? since, int limit)
    {
        using var c = _database.Open(readOnly: true);
        var databaseId = (string)ScalarOf(c, "SELECT value FROM meta WHERE key = 'db_id';")!;
        var head = long.Parse((string)ScalarOf(c, "SELECT value FROM meta WHERE key = 'change_seq';")!, CultureInfo.InvariantCulture);

        var resync = false;
        long from = 0;
        if (!string.IsNullOrEmpty(since))
        {
            if (TryParseToken(since, out var tokenDb, out var tokenSeq) && tokenDb == databaseId && tokenSeq <= head)
            {
                from = tokenSeq;
            }
            else
            {
                resync = true;
            }
        }

        var rows = ReadReviews(c, $"""
            {ReviewSelect}
            WHERE r.user_id = $u AND r.updated_seq > $from AND r.updated_seq <= $head
            ORDER BY r.updated_seq LIMIT $limit;
            """, [("$u", Id(userId)), ("$from", from), ("$head", head), ("$limit", limit + 1)], out var seqs);

        var more = rows.Count > limit;
        if (more)
        {
            rows.RemoveAt(rows.Count - 1);
            seqs.RemoveAt(seqs.Count - 1);
        }

        return new ReviewFeed
        {
            Changed = rows,
            Next = Token(databaseId, more ? seqs[^1] : head),
            More = more,
            Resync = resync,
        };
    }

    /// <summary>People with a review here, deleted ones aside: an export of everyone includes them, recorded or not.</summary>
    public IReadOnlyList<Guid> Reviewers()
    {
        using var c = _database.Open(readOnly: true);
        using var cmd = Command(c, "SELECT DISTINCT user_id FROM reviews WHERE deleted = 0;");
        using var r = cmd.ExecuteReader();
        var list = new List<Guid>();
        while (r.Read())
        {
            list.Add(Guid.Parse(r.GetString(0)));
        }

        return list;
    }

    /// <summary>A person's reviews standing now, in the order they were made: for the export.</summary>
    private static List<Review> StandingReviews(SqliteConnection c, Guid userId) =>
        ReadReviews(c, $"{ReviewSelect} WHERE r.user_id = $u AND r.deleted = 0 ORDER BY r.rated_at, r.item_id;", [("$u", Id(userId))], out _);

    private static List<Review> ReadReviews(SqliteConnection c, string sql, (string, object?)[] parameters, out List<long> seqs)
    {
        using var cmd = Command(c, sql, parameters);
        using var r = cmd.ExecuteReader();
        var list = new List<Review>();
        seqs = [];
        while (r.Read())
        {
            list.Add(new Review
            {
                ItemId = Guid.Parse(r.GetString(0)),
                Rating = r.IsDBNull(1) ? null : r.GetInt32(1),
                Text = NullableString(r, 2),
                RatedAt = Time(r.GetInt64(3)),
                Deleted = r.GetInt64(4) != 0,
                UpdatedAt = Time(r.GetInt64(5)),
                Item = ReadItem(r, ReviewColumnCount),
            });
            seqs.Add(r.GetInt64(ReviewColumnCount + MediaColumnCount));
        }

        return list;
    }

    /// <summary>A rating as stars out of five, as a person reads it: 7 is 3.5.</summary>
    private static string Stars(int rating) => (rating / 2.0).ToString("0.#", CultureInfo.InvariantCulture);
}
