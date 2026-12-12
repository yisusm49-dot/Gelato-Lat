using System.Globalization;

namespace Gelato.LatAdd;

/// <summary>
/// Jellyfin hashes the path for identity. The same external id in two libraries needs
/// two different paths, while its Stremio provider id stays unchanged.
/// </summary>
public static class QualityPath
{
    public const string Prefix = "gelato://stub/lat-add/";

    public static bool IsScoped(string? path) =>
        path?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    public static string ForSeries(QualityLibraries libraries, Guid library, string id)
    {
        libraries.Validate();
        if (
            string.IsNullOrWhiteSpace(id)
            || (library != libraries.Series && library != libraries.Series4K)
        )
            throw new ArgumentException("Expected a series id and series library.");
        var tier = library == libraries.Series4K ? "4k" : "regular";
        return $"{Prefix}{library:N}/{tier}/{Uri.EscapeDataString(id)}";
    }

    public static string For(QualityLibraries libraries, LibrarySlot slot)
    {
        libraries.Validate();
        var series = slot.Season.HasValue;
        var fourK = slot.Library == libraries.Target(series, true);
        if (
            slot.Library != libraries.Target(series, fourK)
            || series != slot.Episode.HasValue
            || slot.Season < 0
            || slot.Episode < 0
            || string.IsNullOrWhiteSpace(slot.Id)
        )
            throw new ArgumentException("Slot does not belong to the selected libraries.");

        var tier = fourK ? "4k" : "regular";
        var id = Uri.EscapeDataString(slot.Id);
        var suffix = series
            ? string.Create(CultureInfo.InvariantCulture, $"/{slot.Season}/{slot.Episode}")
            : "";
        return $"{Prefix}{slot.Library:N}/{tier}/{id}{suffix}";
    }

    public static bool TryRead(string? path, out Guid library, out bool fourK)
    {
        library = Guid.Empty;
        fourK = false;
        if (path?.StartsWith(Prefix, StringComparison.Ordinal) != true)
            return false;
        var parts = path[Prefix.Length..].Split('/');
        if (
            parts.Length is not (3 or 5)
            || !Guid.TryParseExact(parts[0], "N", out library)
            || library == Guid.Empty
            || parts[1] is not ("regular" or "4k")
            || parts[2].Length == 0
            || (parts.Length == 5 && (!IsIndex(parts[3]) || !IsIndex(parts[4])))
        )
            return false;
        fourK = parts[1] == "4k";
        return true;

        static bool IsIndex(string value) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private static readonly (string Name, string Prefix)[] Providers =
    [
        ("Imdb", ""),
        ("Tmdb", "tmdb:"),
        ("Tvdb", "tvdb:"),
        ("Stremio", ""),
    ];

    public static IEnumerable<string> ProviderIds(IReadOnlyDictionary<string, string> ids)
    {
        foreach (var (name, prefix) in Providers)
        {
            ids.TryGetValue(name, out var id);
            if (!string.IsNullOrWhiteSpace(id))
                yield return prefix + id;
        }
    }
}
