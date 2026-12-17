using System.Text.Json.Nodes;

namespace JellyMoldCompanion.Storage;

/// <summary>What was removed for one person whose Jellyfin account was deleted.</summary>
public sealed record PersonRemoved(int Viewings, int Sessions, int Reviews, int Imports, int Documents, int QuizScores, int Titles);

/// <summary>
/// Removing what is kept for a person whose Jellyfin account was deleted, on a server whose admin has turned that on
/// (design §19, decision 5). It is off by default: a deleted account's history is then kept, marked deleted.
///
/// Everything that is the person's goes: their history, plays, events, Jellyfin's watched state as last seen, imports,
/// ratings and reviews, quiz scores, the app's documents, and the person. So do titles that only their history named
/// (an import's or another server's), and their rows in an import made for everyone, so committing it later cannot
/// bring them back. What they sent for everyone stays without their name on it: skip segments, black-bar reports and
/// household documents. Runs inside the caller's transaction.
/// </summary>
public static class DeletedAccounts
{
    /// <summary>People Jellyfin has deleted whose history is still kept here.</summary>
    public static IReadOnlyList<Guid> Kept(HistoryStore s) =>
        Strings(s, "SELECT user_id FROM users WHERE deleted_at IS NOT NULL ORDER BY deleted_at;").Select(Guid.Parse).ToList();

    public static PersonRemoved Remove(HistoryStore s, Guid userId)
    {
        var u = ("$u", (object?)HistoryStore.Id(userId));

        // Read before their rows go: the titles and other servers only their history may have named.
        var titles = Strings(s, """
            SELECT item_id FROM viewings WHERE user_id = $u
            UNION SELECT item_id FROM sessions WHERE user_id = $u
            UNION SELECT item_id FROM reviews WHERE user_id = $u;
            """, u);
        var servers = Strings(s, """
            SELECT DISTINCT substr(source_key, 1, 32) FROM viewings
            WHERE user_id = $u AND source = 'other-server' AND source_key IS NOT NULL;
            """, u);

        s.Execute("DELETE FROM progress_samples WHERE session_id IN (SELECT session_id FROM sessions WHERE user_id = $u);", u);
        var sessions = s.Execute("DELETE FROM sessions WHERE user_id = $u;", u);
        var viewings = s.Execute("DELETE FROM viewings WHERE user_id = $u;", u);
        s.Execute("DELETE FROM events WHERE user_id = $u;", u);
        s.Execute("DELETE FROM user_item_state WHERE user_id = $u;", u);
        var reviews = s.Execute("DELETE FROM reviews WHERE user_id = $u;", u);
        var quizScores = s.Execute("DELETE FROM quiz_scores WHERE user_id = $u;", u);
        s.Execute("DELETE FROM quiz_sharing WHERE user_id = $u;", u);
        var documents = s.Execute("DELETE FROM documents WHERE owner = $u;", u);
        var imports = s.Execute("DELETE FROM imports WHERE user_id = $u;", u);

        // Kept for everyone, without their name.
        s.Execute("UPDATE documents SET updated_by = NULL WHERE updated_by = $u;", u);
        s.Execute("UPDATE segments SET updated_by = NULL WHERE updated_by = $u;", u);
        s.Execute("UPDATE picture_crops SET reported_by = NULL WHERE reported_by = $u;", u);

        LeaveOutOfServerImports(s, userId);
        var removedTitles = RemoveUnusedTitles(s, titles);
        foreach (var server in servers)
        {
            s.Execute("""
                DELETE FROM other_servers WHERE server_id = $id AND NOT EXISTS
                    (SELECT 1 FROM viewings WHERE source = 'other-server' AND substr(source_key, 1, 32) = $id);
                """, ("$id", server));
        }

        s.Execute("DELETE FROM users WHERE user_id = $u;", u);
        return new PersonRemoved(viewings, sessions, reviews, imports, documents, quizScores, removedTitles);
    }

    /// <summary>
    /// An import made for everyone (Playback Reporting, Jellyfin's watched state) keeps each person's rows until it is
    /// committed: the person's are taken out, from previews and committed imports alike.
    /// </summary>
    private static void LeaveOutOfServerImports(HistoryStore s, Guid userId)
    {
        var rows = new List<(string Id, string? Candidates, string? Reviews)>();
        using (var command = s.Command("SELECT import_id, candidates, review_candidates FROM imports WHERE user_id IS NULL;"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        foreach (var (id, candidates, reviews) in rows)
        {
            var keptCandidates = Without(candidates, userId);
            var keptReviews = Without(reviews, userId);
            if (keptCandidates != candidates || keptReviews != reviews)
            {
                s.Execute("UPDATE imports SET candidates = $c, review_candidates = $r WHERE import_id = $id;",
                    ("$c", keptCandidates), ("$r", keptReviews), ("$id", id));
            }
        }
    }

    /// <summary>The JSON list without the person's entries; the same string when they had none.</summary>
    private static string? Without(string? json, Guid userId)
    {
        if (string.IsNullOrEmpty(json) || JsonNode.Parse(json) is not JsonArray list)
        {
            return json;
        }

        var theirs = list.Where(entry => entry?["UserId"]?.GetValue<string>() is { } id && Guid.TryParse(id, out var guid) && guid == userId).ToList();
        if (theirs.Count == 0)
        {
            return json;
        }

        foreach (var entry in theirs)
        {
            list.Remove(entry);
        }

        return list.ToJsonString();
    }

    /// <summary>
    /// Titles this library does not hold (an import's or another server's), removed once no history names them.
    /// Library titles stay: they describe the library, not the person. Repeats until nothing more goes, so a series
    /// goes after the last of its episodes.
    /// </summary>
    private static int RemoveUnusedTitles(HistoryStore s, IReadOnlyCollection<string> titles)
    {
        var removed = 0;
        var left = new HashSet<string>(titles);
        while (true)
        {
            var round = 0;
            foreach (var id in left.ToList())
            {
                var item = ("$id", (object?)id);
                var unused = s.Scalar("""
                    SELECT 1 FROM media m WHERE m.item_id = $id AND m.origin IS NOT NULL
                    AND NOT EXISTS (SELECT 1 FROM viewings WHERE item_id = $id)
                    AND NOT EXISTS (SELECT 1 FROM sessions WHERE item_id = $id)
                    AND NOT EXISTS (SELECT 1 FROM reviews WHERE item_id = $id)
                    AND NOT EXISTS (SELECT 1 FROM quiz_scores WHERE item_id = $id OR series_id = $id)
                    AND NOT EXISTS (SELECT 1 FROM media c WHERE c.item_id <> $id AND (c.series_id = $id OR c.season_id = $id OR c.album_id = $id));
                    """, item) is not null;
                if (!unused)
                {
                    continue;
                }

                // Its series, season or album may be left unused by it too.
                left.UnionWith(Strings(s, """
                    SELECT series_id FROM media WHERE item_id = $id AND series_id IS NOT NULL
                    UNION SELECT season_id FROM media WHERE item_id = $id AND season_id IS NOT NULL
                    UNION SELECT album_id FROM media WHERE item_id = $id AND album_id IS NOT NULL;
                    """, item));
                s.Execute("DELETE FROM media_keys WHERE item_id = $id;", item);
                s.Execute("DELETE FROM title_ratings WHERE item_id = $id;", item);
                s.Execute("DELETE FROM rating_fetches WHERE item_id = $id;", item);
                s.Execute("DELETE FROM media WHERE item_id = $id;", item);
                left.Remove(id);
                round++;
            }

            removed += round;
            if (round == 0)
            {
                return removed;
            }
        }
    }

    private static List<string> Strings(HistoryStore s, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = s.Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var list = new List<string>();
        while (reader.Read())
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }
}
