using Gelato.LatAdd;
using Xunit;

namespace Gelato.Tests;

public sealed class QualityPathFacts
{
    [Fact]
    public void JellyfinIdentitiesAreSeparateAndStableAcrossLibraries()
    {
        var targets = new QualityLibraries(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var regular = new LibrarySlot(targets.Series, "tmdb:42", 1, 2);
        var fourK = regular with { Library = targets.Series4K };
        var path = QualityPath.For(targets, fourK);
        Assert.NotEqual(QualityPath.For(targets, regular), path);
        Assert.NotEqual(QualityPath.For(targets, fourK with { Episode = 3 }), path);
        Assert.Equal(path, QualityPath.For(targets, fourK));
        Assert.True(QualityPath.TryRead(path, out var id, out var tier));
        Assert.Equal(targets.Series4K, id);
        Assert.True(tier);
        Assert.False(QualityPath.TryRead("gelato://stub/tt001", out _, out _));
        Assert.Throws<ArgumentException>(() =>
            QualityPath.For(targets, regular with { Library = targets.Movies })
        );
    }

    [Theory]
    [InlineData("LAT-ADD\n4K", null, false, true)]
    [InlineData("🔀 LAT-ADD\n2160p", "4K", false, true)]
    [InlineData("LAT-ADD\n1080p", null, true, false)]
    [InlineData("⚡ LAT-ADD\n720p", "HD", true, false)]
    [InlineData("LAT-ADD\nMKV", null, false, false)]
    [InlineData("LAT-ADD\n1080p", "4K", false, false)]
    [InlineData("⛔ LAT-ADD\n4K", null, false, false)]
    [InlineData("Other addon\n4K", null, false, false)]
    public void NoCrossTierPlayback(string name, string? quality, bool hd, bool uhd)
    {
        var stream = new StremioStream { Name = name, Quality = quality };
        Assert.Equal(hd, LatAddStreams.MatchesTier(stream, false));
        Assert.Equal(uhd, LatAddStreams.MatchesTier(stream, true));
    }
}
