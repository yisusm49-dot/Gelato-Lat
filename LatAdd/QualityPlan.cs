using System.Text.Json.Serialization;

namespace Gelato.LatAdd;

/// <summary>The four libraries the administrator selected. No other library participates.</summary>
public sealed record QualityLibraries(Guid Movies, Guid Movies4K, Guid Series, Guid Series4K)
{
    public void Validate()
    {
        Guid[] ids = [Movies, Movies4K, Series, Series4K];
        if (ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Select four distinct libraries.");
    }

    public Guid Target(bool series, bool fourK) => (series, fourK) switch
    {
        (false, false) => Movies,
        (false, true) => Movies4K,
        (true, false) => Series,
        (true, true) => Series4K,
    };
}

/// <summary>
/// A playable movie or a single episode. Use the series provider id for an episode.
/// Availability is explicit for both tiers. An absent tier never implies the other one.
/// </summary>
public sealed record Availability(
    string Id,
    [property: JsonRequired] bool Regular,
    [property: JsonRequired] bool FourK,
    int? Season = null,
    int? Episode = null,
    string? ImdbId = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] long? TmdbId = null
);

public readonly record struct LibrarySlot(
    Guid Library,
    string Id,
    int? Season = null,
    int? Episode = null
);

/// <summary>
/// Only the virtual items created by this import can be retired. A snapshot missing a title
/// (e.g. while a peer is offline) is never a reason to remove it.
/// </summary>
public sealed record QualityPlan(
    IReadOnlySet<LibrarySlot> Add,
    IReadOnlySet<LibrarySlot> Replaced
)
{
    public static QualityPlan Create(
        QualityLibraries libraries,
        IEnumerable<Availability> available,
        IEnumerable<LibrarySlot> readableLocalFiles,
        IEnumerable<LibrarySlot> managedItems
    )
    {
        libraries.Validate();
        var local = readableLocalFiles.ToHashSet();
        var managed = managedItems.ToHashSet();
        var add = new HashSet<LibrarySlot>();
        var replaced = new HashSet<LibrarySlot>();
        foreach (var item in available)
        {
            if (
                string.IsNullOrWhiteSpace(item.Id)
                || item.Season.HasValue != item.Episode.HasValue
                || item.Season < 0
                || item.Episode < 0
            )
                throw new InvalidDataException("Invalid movie or episode in availability data.");

            if (item.Regular)
                Include(item, false);
            if (item.FourK)
                Include(item, true);
        }

        // Local replacement also works during an addon outage, independently of hourly imports.
        foreach (var slot in managed)
        {
            if (
                slot.Season.HasValue == slot.Episode.HasValue
                && (slot.Library == libraries.Target(slot.Season.HasValue, false)
                    || slot.Library == libraries.Target(slot.Season.HasValue, true))
                && local.Contains(slot)
            )
                replaced.Add(slot);
        }
        return new QualityPlan(add, replaced);

        void Include(Availability item, bool fourK)
        {
            var library = libraries.Target(item.Season.HasValue, fourK);
            var slot = new LibrarySlot(library, item.Id, item.Season, item.Episode);
            bool Present(LibrarySlot candidate) =>
                local.Contains(candidate) || managed.Contains(candidate);
            if (Present(slot)
                || (item.ImdbId is { Length: > 0 } imdb && Present(slot with { Id = imdb }))
                || (item.TmdbId is > 0 && Present(slot with { Id = $"tmdb:{item.TmdbId}" })))
                return;
            add.Add(slot);
        }
    }
}
