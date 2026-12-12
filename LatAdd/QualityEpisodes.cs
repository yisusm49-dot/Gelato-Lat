namespace Gelato.LatAdd;

/// <summary>
/// One target series, limited to the missing episodes from a single library's plan.
/// A metadata response can include episodes in other qualities or with no file.
/// </summary>
public sealed class QualityEpisodes
{
    private readonly Dictionary<(int Season, int Episode), string> _paths = new();

    private QualityEpisodes(QualityLibraries libraries, Guid library, string id)
    {
        Library = library;
        Id = id;
        SeriesPath = QualityPath.ForSeries(libraries, library, id);
    }

    public Guid Library { get; }
    public string Id { get; }
    public string SeriesPath { get; }

    /// <summary>Visit the snapshot once even for catalogs with thousands of series.</summary>
    public static IEnumerable<QualityEpisodes> Group(QualityLibraries libraries, QualityPlan plan)
    {
        libraries.Validate();
        foreach (var group in plan.Add.Where(s => s.Season.HasValue).GroupBy(s => (s.Library, s.Id)))
        {
            var tree = new QualityEpisodes(libraries, group.Key.Library, group.Key.Id);
            foreach (var slot in group)
            {
                var path = QualityPath.For(libraries, slot);
                tree._paths.Add((slot.Season!.Value, slot.Episode!.Value), path);
            }
            yield return tree;
        }
    }

    public string? PathFor(int season, int episode) =>
        _paths.GetValueOrDefault((season, episode));

    public IEnumerable<StremioMeta> SelectMissing(IEnumerable<StremioMeta> videos) =>
        videos
            .Where(e =>
                e.Season is int season
                && (e.Episode ?? e.Number) is int number
                && e.Id == FormattableString.Invariant($"{Id}:{season}:{number}")
                && _paths.ContainsKey((season, number))
            )
            .DistinctBy(e => (e.Season, e.Episode ?? e.Number));
}
