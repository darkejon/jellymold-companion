using MediaBrowser.Controller.Library;
#if JELLYFIN_12
using MediaBrowser.Controller.Chapters;
#else
using MediaBrowser.Controller.Persistence;
#endif

namespace Jellyfin.Plugin.JellyMoldCompanion.Jellyfin;

/// <summary>
/// Where an item's chapters start, for judging an app's learned intro or credits (<c>SegmentRules</c>). Jellyfin 10.10
/// keeps chapters with the item; 12 has a chapter manager of its own.
/// </summary>
public sealed class ChapterLookup
{
    private readonly ILibraryManager _library;
#if JELLYFIN_12
    private readonly IChapterManager _chapters;

    public ChapterLookup(ILibraryManager library, IChapterManager chapters)
    {
        _library = library;
        _chapters = chapters;
    }
#else
    private readonly IItemRepository _items;

    public ChapterLookup(ILibraryManager library, IItemRepository items)
    {
        _library = library;
        _items = items;
    }
#endif

    /// <summary>Each chapter's start in seconds, in order; null when the item is not in the library.</summary>
    public IReadOnlyList<double>? Starts(Guid itemId)
    {
        if (_library.GetItemById(itemId) is not { } item)
        {
            return null;
        }

#if JELLYFIN_12
        var chapters = _chapters.GetChapters(item.Id);
#else
        var chapters = _items.GetChapters(item);
#endif
        return chapters.Select(c => TimeSpan.FromTicks(c.StartPositionTicks).TotalSeconds).Order().ToList();
    }
}
