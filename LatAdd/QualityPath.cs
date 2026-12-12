using System.Globalization;

namespace Gelato.LatAdd;

/// <summary>
/// Jellyfin hashes the path for identity. The same external id in two libraries needs
/// two different paths, while its Stremio provider id stays unchanged.
/// </summary>
public static class QualityPath
{
    public const string Prefix = "gelato://stub/lat-add/";

    public static string For(QualityLibraries libraries, LibrarySlot slot)
    {
        libraries.Validate();
        var series = slot.Season.HasValue;
        var fourK = slot.Library == libraries.Target(series, true);
        if (
            slot.Library != libraries.Target(series, fourK)
            || series != slot.Episode.HasValue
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
        )
            return false;
        fourK = parts[1] == "4k";
        return true;
    }
}
