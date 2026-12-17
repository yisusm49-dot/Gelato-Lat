using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;

namespace Gelato.LatAdd;

internal static class MissingEpisode
{
    // The caller has already matched the library, series, episode number and tier.
    // Keep Jellyfin's row id, provider ids, metadata and user data. Never replace a file.
    internal static bool TryFill(Episode row, Guid series, Guid season, string path, string id)
    {
        if (!row.IsVirtualItem || row.IsLocked || !string.IsNullOrEmpty(row.Path)
            || row.HasStremioId() || row.IsStreamRow() || row.PrimaryVersionId is not null
            || row.SeriesId != series || row.SeasonId != season || row.ParentId != season
            || row.IndexNumberEnd is int end && end != row.IndexNumber
            || !QualityPath.IsScoped(path) || string.IsNullOrWhiteSpace(id))
            return false;

        row.Path = path;
        row.SetProviderId("Stremio", id);
        row.IsVirtualItem = false;
        return true;
    }
}
