using Gelato.LatAdd;

namespace Gelato.Services;

/// <summary>A one-time walk of the initial missing titles, never a retry loop.</summary>
internal sealed class QualityCatchUp
{
    internal const int MaxBatches = 64;
    internal static readonly TimeSpan Rest = TimeSpan.FromSeconds(15);
    private HashSet<(bool Series, string Id)>? _remaining;
    private (string Source, QualityLibraries Targets)? _scope;
    private int _batches;
    internal bool More => _remaining is { Count: > 0 } && _batches < MaxBatches;
    internal bool First => _batches == 0;

    internal static QualityCatchUp? Claim(string directory, Action<string>? skipped = null)
    {
        var marker = Path.Combine(directory, "catch-up.once");
        if (!File.Exists(marker))
            return null;
        // Consume before any remote work. A restart must not replay a bulk pass.
        try
        {
            File.Move(marker, marker + ".claimed", true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unclaimable marker skips the catch-up, never the hourly sync.
            skipped?.Invoke(ex.Message);
            return null;
        }
        return new QualityCatchUp();
    }

    internal void CheckScope(string source, QualityLibraries targets)
    {
        _scope ??= (source, targets);
        if (_scope.Value != (source, targets))
            throw new ArgumentException("LAT-ADD configuration changed.");
    }

    internal IGrouping<(bool Series, string Id), LibrarySlot>[] Take(QualityPlan plan)
    {
        if (_batches >= MaxBatches)
            return [];
        var groups = QualitySync.Batch(plan, "", int.MaxValue).ToArray();
        _remaining ??= groups.Select(g => g.Key).ToHashSet();
        _remaining.IntersectWith(groups.Select(g => g.Key));
        var batch = groups.Where(g => _remaining.Contains(g.Key)).Take(30).ToArray();
        foreach (var group in batch)
            _remaining.Remove(group.Key);
        _batches++;
        return batch;
    }
}
