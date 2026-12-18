using System.Net;
using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

public sealed class CatalogTests
{
    [Fact]
    public async Task CancellationBeforeDefaultCommitKeepsBothCacheAndDurableSelection()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var original = fixture.Catalog.Find("TII")!;
        var stored = fixture.Settings.Json;
        var sparse = fixture.Catalog.GetView().Entries.Single(e => e.FlagId == "TII").Manufacturers.Single(e => e.Name == "Sparse Ltd");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Settings.BeforeCommit = () => { entered.TrySetResult(); return release.Task; };
        using var cancellation = new CancellationTokenSource();
        var update = fixture.Catalog.SetDefaultAsync(fixture.Settings, "TII", sparse.Id, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => update);
        Assert.Equal(original, fixture.Catalog.Find("TII"));
        Assert.Equal(stored, fixture.Settings.Json);
    }
    [Fact]
    public async Task SelectsCompleteDefaultAndNeverReadsDatabaseDuringLookups()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var reads = fixture.Settings.Reads;
        for (var index = 0; index < 100; index++)
        {
            Assert.Equal("Complete Ltd", fixture.Catalog.Find(" tii ")!.Name);
            Assert.Equal("Estonia", fixture.Catalog.Find("NAS")!.Country);
            Assert.Null(fixture.Catalog.Find("ZZZ"));
        }
        Assert.Equal(reads, fixture.Settings.Reads);
        var group = fixture.Catalog.GetView().Entries.Single(entry => entry.FlagId == "NAS");
        Assert.Single(group.Manufacturers);
        Assert.False(group.AdministratorSelected);
    }

    [Fact]
    public async Task AdministratorDefaultSurvivesRestartSourceReorderingAndAddressChange()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var sparse = fixture.Catalog.GetView().Entries.Single(entry => entry.FlagId == "TII")
            .Manufacturers.Single(item => item.Name == "Sparse Ltd");
        await fixture.Catalog.SetDefaultAsync(fixture.Settings, "TII", sparse.Id, default);
        Assert.Equal("Sparse Ltd", fixture.Catalog.Find("TII")!.Name);
        using var restarted = new FlagCatalog(new FlagDirectoryClient(fixture.Http));
        await restarted.LoadAsync(fixture.Settings, default);
        Assert.Equal("Sparse Ltd", restarted.Find("TII")!.Name);
        fixture.Feed = """{"Items":[{"FlagID":"TII","Company":"Complete Ltd","City":"Updated"},{"FlagID":"TII","Company":"SPARSE LTD","City":"Moved"},{"FlagID":"NEW","Company":"New Ltd"}]}""";
        await restarted.RefreshAsync(fixture.Settings, default);
        Assert.Equal(sparse.Id, restarted.Find("TII")!.Id);
        Assert.Equal("Moved", restarted.Find("TII")!.City);
        Assert.Equal("Historical Ltd", restarted.Find("ABC")!.Name);
        Assert.Equal("New Ltd", restarted.Find("NEW")!.Name);
        Assert.True(restarted.GetView().Entries.Single(entry => entry.FlagId == "TII").AdministratorSelected);
    }

    [Fact]
    public async Task CanRestoreAutomaticDefaultAndRejectUnknownCandidateWithoutChanges()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var group = fixture.Catalog.GetView().Entries.Single(entry => entry.FlagId == "TII");
        var sparse = group.Manufacturers.Single(item => item.Name == "Sparse Ltd");
        await fixture.Catalog.SetDefaultAsync(fixture.Settings, "TII", sparse.Id, default);
        var stored = fixture.Settings.Json;
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Catalog.SetDefaultAsync(fixture.Settings, "TII", "missing", default));
        Assert.Equal(stored, fixture.Settings.Json);
        await fixture.Catalog.SetDefaultAsync(fixture.Settings, "TII", null, default);
        Assert.Equal("Complete Ltd", fixture.Catalog.Find("TII")!.Name);
        Assert.False(fixture.Catalog.GetView().Entries.Single(entry => entry.FlagId == "TII").AdministratorSelected);
    }

    [Fact]
    public async Task EqualCompletenessUsesStableTieBreakInsteadOfSourceOrder()
    {
        using var fixture = new CatalogFixture();
        await fixture.Catalog.LoadAsync(fixture.Settings, default);
        fixture.Feed = """{"Items":[{"FlagID":"TII","Company":"Alpha"},{"FlagID":"TII","Company":"Beta"}]}""";
        await fixture.Catalog.RefreshAsync(fixture.Settings, default);
        var selected = fixture.Catalog.Find("TII")!.Id;
        fixture.Feed = """{"Items":[{"FlagID":"TII","Company":"Beta"},{"FlagID":"TII","Company":"Alpha"}]}""";
        await fixture.Catalog.RefreshAsync(fixture.Settings, default);
        Assert.Equal(selected, fixture.Catalog.Find("TII")!.Id);
    }

    [Fact]
    public async Task FailedDownloadAndCommitKeepPreviousLookupsAndSuccessTime()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var previous = fixture.Catalog.Find("TII");
        var success = fixture.Catalog.GetView().LastSuccess;
        fixture.Status = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Catalog.RefreshAsync(fixture.Settings, default));
        Assert.Equal(previous, fixture.Catalog.Find("TII"));
        Assert.Equal(success, fixture.Catalog.GetView().LastSuccess);
        Assert.NotNull(fixture.Catalog.GetView().LastError);
        fixture.Status = HttpStatusCode.OK;
        fixture.Settings.FailWrites = true;
        fixture.Feed = """{"Items":[{"FlagID":"TII","Company":"Replacement Ltd"}]}""";
        await Assert.ThrowsAsync<IOException>(() => fixture.Catalog.RefreshAsync(fixture.Settings, default));
        Assert.Equal(previous, fixture.Catalog.Find("TII"));
        Assert.Equal(success, fixture.Catalog.GetView().LastSuccess);
        using var restarted = new FlagCatalog(new FlagDirectoryClient(fixture.Http));
        await restarted.LoadAsync(fixture.Settings, default);
        Assert.Equal(previous, restarted.Find("TII"));
    }

    [Fact]
    public async Task ReadersSeeOldDefaultUntilCommitAndDefaultChangeWaitsForRefresh()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var sparse = fixture.Catalog.GetView().Entries.Single(entry => entry.FlagId == "TII")
            .Manufacturers.Single(item => item.Name == "Sparse Ltd");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Settings.BeforeCommit = () => { entered.TrySetResult(); return release.Task; };
        fixture.Feed = """{"Items":[{"FlagID":"TII","Company":"Complete Ltd","City":"Changed","Address1":"New Street","ZIP":"111111","Country":"India"}]}""";
        var refresh = fixture.Catalog.RefreshAsync(fixture.Settings, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("New Delhi", fixture.Catalog.Find("TII")!.City);
        var select = fixture.Catalog.SetDefaultAsync(fixture.Settings, "TII", sparse.Id, default);
        Assert.False(select.IsCompleted);
        release.SetResult();
        await Task.WhenAll(refresh, select).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Sparse Ltd", fixture.Catalog.Find("TII")!.Name);
        using var restarted = new FlagCatalog(new FlagDirectoryClient(fixture.Http));
        await restarted.LoadAsync(fixture.Settings, default);
        Assert.Equal(sparse.Id, restarted.Find("TII")!.Id);
    }

    [Fact]
    public async Task FailedDefaultCommitAndCancellationDoNotChangeVisibleDefault()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var before = fixture.Catalog.Find("TII");
        var sparse = fixture.Catalog.GetView().Entries.Single(entry => entry.FlagId == "TII")
            .Manufacturers.Single(item => item.Name == "Sparse Ltd");
        fixture.Settings.FailWrites = true;
        await Assert.ThrowsAsync<IOException>(() => fixture.Catalog.SetDefaultAsync(fixture.Settings, "TII", sparse.Id, default));
        Assert.Equal(before, fixture.Catalog.Find("TII"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Catalog.RefreshAsync(fixture.Settings, cancelled.Token));
        Assert.Equal(before, fixture.Catalog.Find("TII"));
    }
}
