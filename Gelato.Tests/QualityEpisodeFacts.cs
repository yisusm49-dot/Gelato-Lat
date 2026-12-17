using Gelato.LatAdd;
using Xunit;

namespace Gelato.Tests;

public sealed class QualityEpisodeFacts
{
    private static readonly QualityLibraries Libraries =
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    [Fact]
    public void AFullMetadataResponseCannotFillUnavailableEpisodes()
    {
        var plan = QualityPlan.Create(
            Libraries,
            [
                new("tt001", true, true, 1, 1),
                new("tt001", true, true, 1, 2),
                new("tt001", true, false, 1, 3),
                new("tt001", false, true, 2, 1),
                new("tt002", true, false),
            ],
            [new(Libraries.Series, "tt001", 1, 1)],
            []
        );
        var trees = QualityEpisodes.Group(Libraries, plan).ToDictionary(t => t.Library);
        Assert.Equal(2, trees.Count);
        var regular = trees[Libraries.Series];
        var fourK = trees[Libraries.Series4K];
        StremioMeta[] videos =
        [
            new() { Id = "tt001:1:1", Season = 1, Episode = 1 },
            new() { Id = "tt001:1:2", Season = 1, Number = 2 },
            new() { Id = "tt001:1:2", Season = 1, Episode = 2 },
            new() { Id = "tt001:1:3", Season = 1, Episode = 3 },
            new() { Id = "tt001:2:1", Season = 2, Episode = 1 },
            new() { Id = "tt001:3:1", Season = 3, Episode = 1 },
            new() { Id = "tt001:1:4" },
        ];
        Assert.Equal(["tt001:1:2", "tt001:1:3"], regular.SelectMissing(videos).Select(v => v.Id));
        Assert.Equal(
            ["tt001:1:1", "tt001:1:2", "tt001:2:1"],
            fourK.SelectMissing(videos).Select(v => v.Id)
        );
        Assert.Null(regular.PathFor(1, 1));
        Assert.Null(fourK.PathFor(1, 3));
        Assert.NotEqual(regular.SeriesPath, fourK.SeriesPath);
        Assert.NotEqual(regular.PathFor(1, 2), fourK.PathFor(1, 2));
    }

    [Fact]
    public void PlansKeepDifferentSeriesSeparateInOneLibrary()
    {
        var plan = QualityPlan.Create(
            Libraries,
            [new("tmdb:12", true, false, 0, 1), new("tt001", true, false, 1, 1)],
            [],
            []
        );
        var shows = QualityEpisodes.Group(Libraries, plan).ToDictionary(t => t.Id);
        Assert.Equal(2, shows.Count);
        Assert.NotNull(shows["tmdb:12"].PathFor(0, 1));
        Assert.Null(shows["tmdb:12"].PathFor(1, 1));
        Assert.Null(shows["tt001"].PathFor(0, 1));
        Assert.True(QualityPath.IsScoped(shows["tmdb:12"].PathFor(0, 1)));
        Assert.False(QualityPath.IsScoped("gelato://stub/tt001"));
    }

    [Theory]
    [InlineData("-1/2")]
    [InlineData("1/")]
    [InlineData("1/garbage")]
    [InlineData("2/2147483648")]
    public void InvalidEpisodePathsAreRejected(string suffix)
    {
        var series = QualityPath.ForSeries(Libraries, Libraries.Series, "tt001");
        Assert.False(QualityPath.TryRead($"{series}/{suffix}", out _, out _));
    }

    [Fact]
    public void MovieLibraryCannotHostSeries()
    {
        Assert.Throws<ArgumentException>(() =>
            QualityPath.ForSeries(Libraries, Libraries.Movies, "tt001")
        );
    }
}
