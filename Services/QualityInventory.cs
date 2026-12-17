using Gelato.LatAdd;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Gelato.Services;

internal sealed class QualityInventory
{
    public Dictionary<Guid, Folder> Roots { get; } = [];
    public HashSet<LibrarySlot> Local { get; } = [];
    public HashSet<LibrarySlot> Managed { get; } = [];
    public HashSet<(Guid Library, string Id, Series Show)> Shows { get; } = [];
    public List<(LibrarySlot Slot, Video Video)> Placeholders { get; } = [];
    public List<(LibrarySlot Slot, Video Video)> Files { get; } = [];

    public QualityInventory(ILibraryManager library, QualityLibraries selection, CancellationToken ct)
    {
        selection.Validate();
        var local = Local;
        var managed = Managed;
        var roots = new HashSet<Guid>();
        var folders = library.GetVirtualFolders();
        foreach (var series in new[] { false, true })
            foreach (var fourK in new[] { false, true })
            {
                ct.ThrowIfCancellationRequested();
                var target = selection.Target(series, fourK);
                var folder = folders.SingleOrDefault(f =>
                    Guid.TryParse(f.ItemId, out var id) && id == target
                );
                if (
                    folder?.CollectionType?.ToString() != (series ? "tvshows" : "movies")
                    || library.GetItemById(target) is not CollectionFolder collection
                )
                    throw new ArgumentException("Select two movie libraries and two show libraries.");
                if (!collection.PhysicalFolderIds.Any())
                    throw new ArgumentException(
                        $"Jellyfin has no indexed folders for {folder.Name}. Check for an empty or unscanned library."
                    );
                if (collection.PhysicalFolderIds.Any(id => !roots.Add(id)))
                    throw new ArgumentException("Selected libraries cannot share a folder.");

                if (folder.Name.Contains("remux", StringComparison.OrdinalIgnoreCase)
                    || folder.Locations.Any(p => p.Contains("remux", StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Choose non-Remux libraries.");
                var root = collection.PhysicalFolderIds.First();
                Roots.Add(target, library.GetItemById(root) as Folder
                    ?? throw new ArgumentException("Missing library root."));
                var items = library.GetItemList(new InternalItemsQuery
                {
                    AncestorIds = collection.PhysicalFolderIds.ToArray(),
                    IncludeItemTypes = series
                        ? [BaseItemKind.Series, BaseItemKind.Episode]
                        : [BaseItemKind.Movie],
                    Recursive = true,
                });
                var shows = items.OfType<Series>().ToDictionary(s => s.Id);
                foreach (var show in shows.Values)
                    foreach (var id in QualityPath.ProviderIds(show.ProviderIds))
                        Shows.Add((target, id, show));
                foreach (var video in items.OfType<Video>())
                {
                    ct.ThrowIfCancellationRequested();
                    if (!video.IsPrimaryVersion())
                        continue;
                    var owned = QualityPath.TryRead(video.Path, out var owner, out var tier)
                        && owner == target
                        && tier == fourK;
                    if (
                        !owned
                        && (
                            !video.IsFileProtocol
                            || string.IsNullOrEmpty(video.Path)
                            || video.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)
                        )
                    )
                        continue;

                    void Record(LibrarySlot slot)
                    {
                        (owned ? managed : local).Add(slot);
                        if (owned)
                            Placeholders.Add((slot, video));
                        else
                            Files.Add((slot, video));
                    }
                    if (video is Movie movie)
                    {
                        foreach (var id in QualityPath.ProviderIds(movie.ProviderIds))
                            Record(new LibrarySlot(target, id));
                    }
                    else if (
                        video is Episode ep
                        && ep.ParentIndexNumber is int season
                        && ep.IndexNumber is int number
                        && number >= 0
                        && shows.TryGetValue(ep.SeriesId, out var show)
                    )
                    {
                        foreach (var id in QualityPath.ProviderIds(show.ProviderIds))
                        {
                            Record(new LibrarySlot(target, id, season, number));
                            // A single file can contain more than one episode.
                            if (ep.IndexNumberEnd is int end && end > number && end - number <= 1000)
                                for (var extra = number; extra < end; extra++)
                                    Record(new LibrarySlot(target, id, season, extra + 1));
                        }
                    }
                }
            }
    }
}
