using System.Net;
using Gelato.Decorators;
using Gelato.LatAdd;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Gelato.Tests;

/// <summary>Embedded subtitles read from the addon instead of out of the whole video (#27).</summary>
public sealed class EmbeddedSubtitleFacts
{
    private const string Signed =
        "https://relay.example/node.example/media/ngepisode_x/video.mkv?sig=a&exp=1798094229&uid=u";

    private static MediaSourceInfo Source(string path, params MediaStream[] streams) =>
        new() { Id = "source", Path = path, MediaStreams = streams };

    private static MediaStream Subtitle(int index, string codec) =>
        new() { Type = MediaStreamType.Subtitle, Index = index, Codec = codec, Language = "spa" };

    [Theory]
    [InlineData("subrip", "srt")]
    [InlineData("mov_text", "srt")]
    [InlineData("ass", "ass")]
    public void TextTrack_IsReadFromTheAddonByItsIndex(string codec, string ext)
    {
        var source = Source(Signed, Subtitle(5, codec));
        var track = Assert.Single(EmbeddedSubtitles.FromAddon(source).MediaStreams);

        Assert.True(track.IsExternal);
        Assert.Equal(5, track.Index);
        Assert.Equal($"{Signed}&sub=5.{ext}", track.Path);
        Assert.Equal("." + ext, Path.GetExtension(track.Path));
        // Playback requests share the source: it must not change.
        Assert.False(source.MediaStreams[0].IsExternal);
    }

    [Fact]
    public void ImageAudioAndSavedTracks_StayAsTheyAre()
    {
        var saved = Subtitle(9, "srt");
        saved.IsExternal = true;
        saved.Path = "/metadata/x.es.srt";
        MediaStream[] streams =
        [
            new() { Type = MediaStreamType.Audio, Index = 1, Codec = "eac3" },
            Subtitle(3, "PGSSUB"),
            saved,
        ];

        Assert.Equal(streams, EmbeddedSubtitles.FromAddon(Source(Signed, streams)).MediaStreams);
    }

    [Theory]
    [InlineData("/mnt/storage/Series/x.mkv")]
    [InlineData("gelato://stub/series/x")]
    [InlineData("https://debrid.example/media/x.mkv")]
    [InlineData("https://other.example/file.mkv?sig=a&exp=1798094229")]
    public void SourceThatIsNotTheAddons_IsReturnedAsIs(string path)
    {
        var source = Source(path, Subtitle(2, "subrip"));
        Assert.Same(source, EmbeddedSubtitles.FromAddon(source));
    }

    [Fact]
    public async Task AddonFailure_FallsBackToExtracting()
    {
        var encoder = new FakeEncoder(serving =>
            serving ? throw new HttpRequestException("no", null, HttpStatusCode.ServiceUnavailable) : Stream.Null
        );

        Assert.Same(Stream.Null, await Read(encoder));
        Assert.Equal([true, false], encoder.Reads);
        Assert.False(EmbeddedSubtitles.Serving.Value);
    }

    [Fact]
    public async Task AnotherFailure_IsNotTriedAgain()
    {
        var encoder = new FakeEncoder(_ => throw new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() => Read(encoder));
        Assert.Equal([true], encoder.Reads);
    }

    private static Task<Stream> Read(ISubtitleEncoder encoder) =>
        new SubtitleEncoderDecorator(encoder, NullLogger<SubtitleEncoderDecorator>.Instance).GetSubtitles(
            null!, "source", 5, "vtt", 0, 0, false, CancellationToken.None
        );

    private sealed class FakeEncoder(Func<bool, Stream> read) : ISubtitleEncoder
    {
        public List<bool> Reads { get; } = [];

        public async Task<Stream> GetSubtitles(
            BaseItem item, string mediaSourceId, int subtitleStreamIndex, string outputFormat,
            long startTimeTicks, long endTimeTicks, bool preserveOriginalTimestamps,
            CancellationToken cancellationToken
        )
        {
            await Task.Yield();
            Reads.Add(EmbeddedSubtitles.Serving.Value);
            return read(EmbeddedSubtitles.Serving.Value);
        }

        public Task<string> GetSubtitleFileCharacterSet(
            MediaStream subtitleStream, string language, MediaSourceInfo mediaSource,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public Task<string> GetSubtitleFilePath(
            MediaStream subtitleStream, MediaSourceInfo mediaSource, CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public Task ExtractAllExtractableSubtitles(
            MediaSourceInfo mediaSource, CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }
}
