using Mesura.Setup.Windows;

namespace Mesura.Setup.Tests;

/// <summary>The network snapshot files (0.6): written whole, listed newest first, read back, and an id can never leave the folder.</summary>
public sealed class NetworkSnapshotStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-network-snapshots-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SetupStore Store => new(_dir, legacyRoot: null);

    [Fact]
    public void A_snapshot_is_written_listed_newest_first_and_read_back()
    {
        var store = Store;
        Assert.Empty(store.ListNetworkSnapshots());
        Assert.Null(store.ReadNetworkSnapshot("20261104T100000Z-snapshot"));
        store.WriteNetworkSnapshot("20261104T100000Z-snapshot", "{\"a\":1}");
        store.WriteNetworkSnapshot("20261104T110000Z-before-restore", "{\"a\":2}");
        Assert.Equal(["20261104T110000Z-before-restore", "20261104T100000Z-snapshot"], store.ListNetworkSnapshots());
        Assert.Equal("{\"a\":2}", store.ReadNetworkSnapshot("20261104T110000Z-before-restore"));
        Assert.DoesNotContain(Directory.EnumerateFiles(store.NetworkFolder), f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Stage 3: a restore's "before" snapshot is what takes that restore back; a second one in the same second used to write over it.</summary>
    [Fact]
    public async Task Snapshots_saved_in_the_same_second_all_stay()
    {
        var at = new DateTimeOffset(2026, 12, 24, 3, 0, 0, TimeSpan.Zero);
        var first = Store.SaveNetworkSnapshot(at, "before-restore", "{\"a\":-1}");
        Assert.Equal("20261224T030000Z-before-restore", first.Id);

        using var go = new ManualResetEventSlim();
        var saves = Enumerable.Range(0, 8).Select(i => Task.Factory.StartNew(() =>
        {
            go.Wait();
            return (Text: $"{{\"a\":{i}}}", Store.SaveNetworkSnapshot(at, "before-restore", $"{{\"a\":{i}}}").Id);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToList();
        go.Set();
        var saved = await Task.WhenAll(saves);

        Assert.Equal("{\"a\":-1}", Store.ReadNetworkSnapshot(first.Id));
        Assert.All(saved, s => Assert.Equal(s.Text, Store.ReadNetworkSnapshot(s.Id)));
        Assert.Equal(9, Store.ListNetworkSnapshots().Count);
        Assert.Equal(9, Directory.EnumerateFiles(Store.NetworkFolder).Count());
    }

    [Fact]
    public void An_id_cannot_name_a_file_outside_the_folder()
    {
        var store = Store;
        var path = store.WriteNetworkSnapshot(@"..\..\escape", "x");
        Assert.Equal(Path.GetFullPath(store.NetworkFolder), Path.GetDirectoryName(Path.GetFullPath(path)));
    }
}
