using Gelato.LatAdd;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Gelato.Decorators;

/// <summary>
/// Serves the embedded subtitles of a LAT-ADD stream from the addon (<see cref="EmbeddedSubtitles"/>).
/// </summary>
/// <remarks>
/// Jellyfin extracts them with ffmpeg, which reads the whole video over HTTP: minutes at the pace
/// a node sends it, and nothing at all when it reaches Jellyfin's 30 minute limit. Only this read
/// sees them as external. Listed that way, a player that shows ASS from the container but not from
/// a file would get a transcode with the subtitle burnt in.
///
/// shortcut: a burnt-in subtitle (<see cref="GetSubtitleFilePath"/>) still reads the whole video,
/// ffmpeg needs a local file there; download it first if that turns out to matter.
/// </remarks>
public sealed class SubtitleEncoderDecorator(
    ISubtitleEncoder inner,
    ILogger<SubtitleEncoderDecorator> log
) : ISubtitleEncoder
{
    public async Task<Stream> GetSubtitles(
        BaseItem item,
        string mediaSourceId,
        int subtitleStreamIndex,
        string outputFormat,
        long startTimeTicks,
        long endTimeTicks,
        bool preserveOriginalTimestamps,
        CancellationToken cancellationToken
    )
    {
        Task<Stream> Read() =>
            inner.GetSubtitles(
                item,
                mediaSourceId,
                subtitleStreamIndex,
                outputFormat,
                startTimeTicks,
                endTimeTicks,
                preserveOriginalTimestamps,
                cancellationToken
            );

        EmbeddedSubtitles.Serving.Value = true;
        try
        {
            return await Read().ConfigureAwait(false);
        }
        // What the addon's answer fails with: an error status, or no answer in HttpClient's time.
        catch (Exception ex)
            when (ex is HttpRequestException or OperationCanceledException
                && !cancellationToken.IsCancellationRequested
            )
        {
            log.LogWarning(
                "Subtitle {Index} of {MediaSourceId} did not come from the addon ({Error}); extracting it from the video",
                subtitleStreamIndex,
                mediaSourceId,
                (ex as HttpRequestException)?.StatusCode?.ToString() ?? ex.GetType().Name
            );
        }
        finally
        {
            EmbeddedSubtitles.Serving.Value = false;
        }

        return await Read().ConfigureAwait(false);
    }

    public Task<string> GetSubtitleFileCharacterSet(
        MediaStream subtitleStream,
        string language,
        MediaSourceInfo mediaSource,
        CancellationToken cancellationToken
    ) => inner.GetSubtitleFileCharacterSet(subtitleStream, language, mediaSource, cancellationToken);

    public Task<string> GetSubtitleFilePath(
        MediaStream subtitleStream,
        MediaSourceInfo mediaSource,
        CancellationToken cancellationToken
    ) => inner.GetSubtitleFilePath(subtitleStream, mediaSource, cancellationToken);

    public Task ExtractAllExtractableSubtitles(
        MediaSourceInfo mediaSource,
        CancellationToken cancellationToken
    ) => inner.ExtractAllExtractableSubtitles(mediaSource, cancellationToken);
}
