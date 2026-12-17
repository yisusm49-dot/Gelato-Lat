using Gelato.LatAdd;
using Gelato.Services;
using Xunit;

namespace Gelato.Tests;

public sealed class QualitySyncFacts
{
    private static readonly QualityLibraries Libraries =
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    [Fact]
    public void CountTitlesOnceAcrossQualitiesAndEpisodes()
    {
        var rows = Enumerable.Range(0, 8).SelectMany(i => new Availability[]
        {
            new($"tt{i}", true, true, 1, 1),
            new($"tt{i}", true, false, 1, 2),
        });
        var plan = QualityPlan.Create(Libraries, rows, [], []);
        var batch = QualitySync.Batch(plan, "", 5).ToArray();
        Assert.Equal(5, batch.Length);
        Assert.All(batch, title => Assert.Equal(3, title.Count()));
        Assert.Equal(["tt5", "tt6", "tt7", "tt0", "tt1"],
            QualitySync.Batch(plan, "tt4", 5).Select(g => g.Key.Id));
    }

    [Fact]
    public void NeverUseAnotherTitlesEpisodeForPlayback()
    {
        var plan = QualityPlan.Create(Libraries, [new("tmdb:22", true, false, 1, 3)], [], []);
        var tree = QualityEpisodes.Group(Libraries, plan).Single();
        var selected = tree.SelectMissing([
            new() { Id = "tt123:1:3", Season = 1, Episode = 3 },
            new() { Id = "tmdb:22:1:3", Season = 1, Episode = 3 }
        ]);
        Assert.Equal("tmdb:22:1:3", Assert.Single(selected).Id);
    }
}
