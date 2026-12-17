using Gelato.LatAdd;
using Gelato.Services;
using Xunit;

namespace Gelato.Tests;

public sealed class QualityCatchUpFacts
{
    private static readonly QualityLibraries Targets = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    private static QualityPlan Plan(int count) => QualityPlan.Create(Targets,
        Enumerable.Range(0, count).Select(i => new Availability($"tt{i:D4}", true, true)), [], []);

    [Fact]
    public void OnePassDespitePersistentFailuresAndNewArrivals()
    {
        var pass = new QualityCatchUp();
        Assert.True(pass.First);
        var first = pass.Take(Plan(37));
        Assert.Equal(30, first.Length);
        Assert.All(first, g => Assert.Equal(2, g.Count()));
        Assert.True(pass.More);
        Assert.False(pass.First);
        var second = pass.Take(Plan(50));
        Assert.Equal(7, second.Length);
        Assert.Empty(first.Select(g => g.Key).Intersect(second.Select(g => g.Key)));
        Assert.False(pass.More);
        Assert.Empty(pass.Take(Plan(50)));
    }

    [Fact]
    public void NewLocalFilesDropOutAndOnlyMissingQualityRemains()
    {
        var pass = new QualityCatchUp();
        pass.Take(Plan(32));
        var plan = QualityPlan.Create(Targets, [new("tt0031", true, true)],
            [new LibrarySlot(Targets.Movies, "tt0031")], []);
        Assert.Equal(Targets.Movies4K, Assert.Single(Assert.Single(pass.Take(plan))).Library);
        Assert.False(pass.More);
    }

    [Fact]
    public void SameIdMovieAndSeriesAreSeparate()
    {
        var plan = QualityPlan.Create(Targets, [new("tt1", true, true), new("tt1", true, true, 1, 1)], [], []);
        Assert.Equal(2, new QualityCatchUp().Take(plan).Length);
    }

    [Fact]
    public void BoundedForLargeCatalogs()
    {
        var pass = new QualityCatchUp();
        var plan = Plan(2000);
        for (var i = 0; i < QualityCatchUp.MaxBatches; i++)
            Assert.Equal(30, pass.Take(plan).Length);
        Assert.False(pass.More);
        Assert.Empty(pass.Take(plan));
    }

    [Fact]
    public void NeverSwitchSourceOrTargetsMidPass()
    {
        var pass = new QualityCatchUp();
        pass.CheckScope("fixture", Targets);
        Assert.Throws<ArgumentException>(() => pass.CheckScope("different", Targets));
        Assert.Throws<ArgumentException>(() => pass.CheckScope("fixture", Targets with { Movies = Guid.NewGuid() }));
    }

    [Fact]
    public void RestartDoesNotRepeatCatchUp()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Null(QualityCatchUp.Claim(dir.FullName));
            File.WriteAllText(Path.Combine(dir.FullName, "catch-up.once"), "");
            Assert.NotNull(QualityCatchUp.Claim(dir.FullName));
            Assert.Null(QualityCatchUp.Claim(dir.FullName));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void UnclaimableMarkerSkipsCatchUpButNotHourlySync()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var marker = Path.Combine(dir.FullName, "catch-up.once");
            File.WriteAllText(marker, "");
            // A non-empty directory where the claimed marker goes makes the rename fail.
            Directory.CreateDirectory(marker + ".claimed");
            File.WriteAllText(Path.Combine(marker + ".claimed", "keep"), "");
            string? reason = null;
            Assert.Null(QualityCatchUp.Claim(dir.FullName, r => reason = r));
            Assert.False(string.IsNullOrEmpty(reason));
            Assert.True(File.Exists(marker));
        }
        finally { dir.Delete(true); }
    }
}
