using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace Gelato.LatAdd;

/// <summary>
/// Reads a stream's embedded text subtitles from the addon, which serves each one by its index
/// under the video's own signature, instead of out of the whole remote video (#27).
/// </summary>
public static class EmbeddedSubtitles
{
    /// <summary>Set while Jellyfin's subtitle encoder resolves the subtitle it is about to serve.</summary>
    internal static readonly AsyncLocal<bool> Serving = new();

    /// <summary>
    /// The source with its embedded text subtitles as external ones at the addon, or the source
    /// itself when it is not the addon's. A copy: playback requests share the sources.
    /// </summary>
    public static MediaSourceInfo FromAddon(MediaSourceInfo source)
    {
        if (!IsSignedMedia(source.Path) || source.MediaStreams is not { } streams)
            return source;

        return new MediaSourceInfo
        {
            Id = source.Id,
            Path = source.Path,
            Protocol = source.Protocol,
            MediaStreams = streams.Select(s => FromAddon(source.Path, s)).ToList(),
        };
    }

    private static MediaStream FromAddon(string url, MediaStream stream)
    {
        if (stream.Type != MediaStreamType.Subtitle || stream.IsExternal || Extension(stream.Codec) is not { } ext)
            return stream;

        return new MediaStream
        {
            Type = stream.Type,
            Index = stream.Index,
            Codec = ext,
            Language = stream.Language,
            IsExternal = true,
            // Last in the query: Jellyfin takes the format from the end of the path.
            Path = $"{url}&sub={stream.Index}.{ext}",
        };
    }

    private static bool IsSignedMedia(string? url) =>
        StreamKeys.Expiry(url) is not null
        && new Uri(url!) is var uri
        && uri.AbsolutePath.Contains("/media/", StringComparison.Ordinal)
        && uri.Query.Contains("sig=", StringComparison.Ordinal);

    // The addon's own table (subtitles.js): the text codecs it extracts and the format it serves.
    private static string? Extension(string? codec) =>
        codec?.ToLowerInvariant() switch
        {
            "subrip" or "srt" or "webvtt" or "mov_text" or "text" => "srt",
            "ass" or "ssa" => "ass",
            _ => null,
        };
}
