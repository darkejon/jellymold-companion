using System.Collections;

namespace JellyMoldCompanion.Model;

/// <summary>
/// Whether a person has linked their Trakt account to Jellyfin's Trakt plugin, read from that plugin's settings
/// object (design §16 idea 17). The plugin is never referenced: its settings are read by the names it has used since
/// version 26, for Jellyfin 10.10, through version 33, for 12.1 — <c>TraktUsers</c>, each with <c>LinkedMbUserId</c>
/// and <c>AccessToken</c> — so any version, or none, can be installed. Linked is the Trakt plugin's own test before it
/// sends a rating (<c>UserHelper.GetTraktUser(…, authorized: true)</c>): an entry for the person with an access token.
///
/// The token is only tested for being there: never kept, copied, logged or returned. Nothing read is put into the
/// reason given for not knowing.
/// </summary>
public static class TraktSettings
{
    /// <summary>True or false; null, with the reason in <paramref name="unknown"/>, for settings of a shape this does not know.</summary>
    public static bool? IsLinked(object? settings, Guid userId, out string? unknown)
    {
        unknown = null;
        try
        {
            if (settings?.GetType().GetProperty("TraktUsers")?.GetValue(settings) is not IEnumerable entries)
            {
                unknown = "no TraktUsers in its settings";
                return null;
            }

            foreach (var entry in entries)
            {
                if (entry is null)
                {
                    continue;
                }

                var type = entry.GetType();
                var tokenProperty = type.GetProperty("AccessToken");
                var linkedTo = type.GetProperty("LinkedMbUserId")?.GetValue(entry) switch
                {
                    Guid guid => guid,
                    string text when Guid.TryParse(text, out var parsed) => parsed,
                    _ => (Guid?)null,
                };
                if (linkedTo is null || tokenProperty is null)
                {
                    unknown = "an entry without LinkedMbUserId or AccessToken";
                    return null;
                }

                if (linkedTo == userId && userId != Guid.Empty)
                {
                    return tokenProperty.GetValue(entry) is string token && !string.IsNullOrWhiteSpace(token);
                }
            }

            return false;
        }
        catch (Exception e)
        {
            // The kind of failure only.
            unknown = e.GetType().Name;
            return null;
        }
    }
}
