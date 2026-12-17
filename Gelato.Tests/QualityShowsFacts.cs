using Gelato.LatAdd;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Gelato.Tests;

public sealed class QualityShowsFacts
{
    private static Series Shell() => new()
    {
        Id = Guid.NewGuid(),
        Path = $"{QualityPath.Prefix}{Guid.NewGuid():N}/regular/tt1",
    };

    private static Series Local() => new() { Id = Guid.NewGuid(), Path = "/media/Series/Show" };

    [Fact]
    public void LocalSeriesReplacesTheStandInOnceScanned()
    {
        var local = Local();
        Assert.True(QualityShows.TryPick([Shell(), local], out var show));
        Assert.Same(local, show);
    }

    [Fact]
    public void CreatesOnlyWhenNothingExistsAndSkipsAmbiguousTargets()
    {
        Assert.True(QualityShows.TryPick([], out var none));
        Assert.Null(none);
        var shell = Shell();
        Assert.True(QualityShows.TryPick([shell, shell], out var same));
        Assert.Same(shell, same);
        Assert.False(QualityShows.TryPick([Local(), Local()], out _));
        Assert.False(QualityShows.TryPick([Shell(), Shell()], out _));
    }

    [Fact]
    public void RemovesOnlyEmptyStandIns()
    {
        Assert.True(QualityShows.IsEmptyShell(Shell(), 0));
        Assert.False(QualityShows.IsEmptyShell(Shell(), 1));
        Assert.False(QualityShows.IsEmptyShell(Local(), 0));
        var locked = Shell();
        locked.IsLocked = true;
        Assert.False(QualityShows.IsEmptyShell(locked, 0));
    }

    [Fact]
    public void KeepsSeasonsTheLibraryOwns()
    {
        var gelato = new Season();
        gelato.SetProviderId("Stremio", "tt1:1");
        Assert.True(QualityShows.IsEmptyGelatoSeason(gelato, 0));
        Assert.False(QualityShows.IsEmptyGelatoSeason(gelato, 1));
        Assert.False(QualityShows.IsEmptyGelatoSeason(new Season(), 0));
    }
}
