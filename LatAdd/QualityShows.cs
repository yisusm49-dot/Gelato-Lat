using MediaBrowser.Controller.Entities.TV;

namespace Gelato.LatAdd;

/// <summary>
/// A series the quality import created stands in for the library's own series only until
/// that one is scanned. Then new episodes go to the local series, and the stand-in is
/// removed once its last episode has been replaced by a local file.
/// </summary>
internal static class QualityShows
{
    /// <summary>
    /// False when the target is ambiguous. True with null when no series exists yet.
    /// </summary>
    internal static bool TryPick(IEnumerable<Series> candidates, out Series? show)
    {
        var all = candidates.DistinctBy(s => s.Id).ToArray();
        var local = all.Where(s => !QualityPath.IsScoped(s.Path)).ToArray();
        show = all.Length <= 1 ? all.SingleOrDefault()
            : local.Length == 1 ? local[0]
            : null;
        return all.Length <= 1 || show is not null;
    }

    /// <summary>Only a season Gelato added is removed. The library owns its own seasons.</summary>
    internal static bool IsEmptyGelatoSeason(Season season, int remainingEpisodes) =>
        remainingEpisodes == 0 && season.HasStremioId() && !season.IsLocked;

    /// <summary>Only a series this import created is removed, never a local or locked one.</summary>
    internal static bool IsEmptyShell(Series series, int remainingEpisodes) =>
        remainingEpisodes == 0 && QualityPath.IsScoped(series.Path) && !series.IsLocked;
}
