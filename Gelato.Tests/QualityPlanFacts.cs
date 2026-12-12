using Gelato.LatAdd;
using Xunit;

namespace Gelato.Tests;

public sealed class QualityPlanFacts
{
    private static readonly QualityLibraries Libraries =
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 0)]
    public void OnlyMissingMovieVersions(bool hd, bool uhd, int count)
    {
        var regular = new LibrarySlot(Libraries.Movies, "tt001");
        var fourK = new LibrarySlot(Libraries.Movies4K, "tt001");
        var local = new List<LibrarySlot>();
        if (hd)
            local.Add(regular);
        if (uhd)
            local.Add(fourK);

        Availability[] snapshot = [new("tt001", true, true), new("tt001", true, false)];
        var plan = QualityPlan.Create(Libraries, snapshot, local, []);
        Assert.Equal(count, plan.Add.Count);
        Assert.Equal(!hd, plan.Add.Contains(regular));
        Assert.Equal(!uhd, plan.Add.Contains(fourK));
        Assert.Empty(QualityPlan.Create(Libraries, snapshot, local, plan.Add).Add);
    }

    [Fact]
    public void PartialSeasonAndMissingQualitiesAreIndependent()
    {
        Availability[] snapshot =
        [
            new("tt002", true, true, 1, 1),
            new("tt002", true, false, 1, 2),
            new("tt002", false, true, 2, 1),
            new("tt002", false, false, 2, 2),
            new("tt002", true, false, 0, 1),
        ];
        var plan = QualityPlan.Create(
            Libraries,
            snapshot,
            [new(Libraries.Series, "tt002", 1, 1)],
            [new(Libraries.Series4K, "tt002", 2, 1)]
        );
        Assert.True(plan.Add.SetEquals([
            new(Libraries.Series4K, "tt002", 1, 1),
            new(Libraries.Series, "tt002", 1, 2),
            new(Libraries.Series, "tt002", 0, 1),
        ]));
        Assert.Empty(plan.Replaced);
    }

    [Fact]
    public void LocalReplacementOnlyRetiresTheMatchingManagedSlot()
    {
        var episode = new LibrarySlot(Libraries.Series, "tt003", 1, 2);
        var other = episode with { Library = Guid.NewGuid() };
        var plan = QualityPlan.Create(
            Libraries,
            [],
            [episode, other],
            [episode, other, episode with { Library = Libraries.Series4K }]
        );
        Assert.Equal(episode, Assert.Single(plan.Replaced));
        Assert.Empty(plan.Add);
    }

    [Fact]
    public void RejectsAmbiguousLibrariesOrIncompleteEpisode()
    {
        var duplicate = Libraries with { Movies4K = Libraries.Movies };
        Assert.Throws<ArgumentException>(() => QualityPlan.Create(duplicate, [], [], []));
        Assert.Throws<InvalidDataException>(() =>
            QualityPlan.Create(Libraries, [new("tt001", true, false, 2)], [], [])
        );
    }
}
