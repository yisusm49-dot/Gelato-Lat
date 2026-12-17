using Gelato.LatAdd;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Gelato.Tests;

public sealed class MissingEpisodeFacts
{
    private readonly Guid _series = Guid.NewGuid();
    private readonly Guid _season = Guid.NewGuid();
    private readonly string _path = $"{QualityPath.Prefix}{Guid.NewGuid():N}/regular/tt123/1/2";

    private Episode Missing() => new()
    {
        Id = Guid.NewGuid(), SeriesId = _series, SeasonId = _season, ParentId = _season,
        IsVirtualItem = true, ParentIndexNumber = 1, IndexNumber = 2,
    };

    [Fact]
    public void FillsOnceAndKeepsJellyfinIdentity()
    {
        var row = Missing();
        var id = row.Id;
        row.SetProviderId("Tvdb", "1234");
        Assert.True(MissingEpisode.TryFill(row, _series, _season, _path, "tt123:1:2"));
        Assert.Equal(id, row.Id);
        Assert.Equal("1234", row.GetProviderId("Tvdb"));
        Assert.Equal("tt123:1:2", row.GetProviderId("Stremio"));
        Assert.Equal(_path, row.Path);
        Assert.False(row.IsVirtualItem);
        Assert.False(MissingEpisode.TryFill(row, _series, _season, _path, "tt123:1:2"));
    }

    [Fact]
    public void ProtectsExistingMediaAndUnrelatedRows()
    {
        Action<Episode>[] edits = [
            e => e.IsLocked = true, e => e.IsVirtualItem = false,
            e => e.Path = "existing.mkv", e => e.Path = "existing.strm",
            e => e.IndexNumberEnd = 3, e => e.ParentId = Guid.NewGuid(),
            e => e.SeasonId = Guid.NewGuid(), e => e.SeriesId = Guid.NewGuid(),
            e => e.SetProviderId("Stremio", "old")
        ];
        foreach (var edit in edits)
        {
            var row = Missing();
            edit(row);
            var before = (row.Path, row.IsVirtualItem, row.GetProviderId("Stremio"));
            Assert.False(MissingEpisode.TryFill(row, _series, _season, _path, "tt123:1:2"));
            Assert.Equal(before, (row.Path, row.IsVirtualItem, row.GetProviderId("Stremio")));
        }
    }
}
