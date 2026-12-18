// --------------------------------------------------------------------------
// Gurux Ltd
//
// Copyright (c) Gurux Ltd.
//
// This file is part of Gurux Device Framework.
//
// Commit: $Format:%H$
// Date:   $Format:%cI$
//
// This software is available under either of the following licenses:
//
// 1. GNU General Public License, version 2 only (GPL-2.0-only).
//    See the LICENSE file included with this distribution.
//
// 2. A commercial license granted by Gurux Ltd under a separate written
//    agreement. Use under this option requires a valid commercial license
//    and is governed by the terms of that agreement.
//
// If you have not obtained a commercial license from Gurux Ltd,
// use of this software is governed by GPL-2.0-only.
//
// Commercial licensing: https://www.gurux.fi/
//
// SPDX-License-Identifier: GPL-2.0-only OR LicenseRef-Gurux-Commercial
// --------------------------------------------------------------------------

using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Checks durable administrator edits and tombstones against real directory refreshes.</summary>
public sealed class ManufacturerMutationTests
{
    /// <summary>Keeps edited details and original source identity across downloads and restarts.</summary>
    /// <returns>A task completing after the persisted override is reloaded.</returns>
    [Fact]
    public async Task EditSurvivesRefreshAndRestartWithoutDuplicatingRenamedManufacturer()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var original = fixture.Catalog.Find("TII")!;
        await fixture.Catalog.UpdateManufacturerAsync(fixture.Settings, "TII", original.Id,
            original with { Name = "Local name", City = "Local city", Id = "untrusted", FlagId = "ABC" }, default);
        await fixture.Catalog.RefreshAsync(fixture.Settings, default);
        Assert.Equal("Local name", fixture.Catalog.Find("TII")!.Name);
        Assert.Equal(original.Id, fixture.Catalog.Find("TII")!.Id);
        Assert.Equal("TII", fixture.Catalog.Find("TII")!.FlagId);
        using var restarted = new FlagCatalog(new FlagDirectoryClient(fixture.Http));
        await restarted.LoadAsync(fixture.Settings, default);
        Assert.Equal("Local city", restarted.Find("TII")!.City);
        Assert.Equal(2, restarted.GetView().Entries.Single(e => e.FlagId == "TII").Manufacturers.Count);
    }

    /// <summary>Excludes removed defaults and singleton groups after a refresh and restart.</summary>
    /// <returns>A task completing after tombstones are verified in the reloaded catalog.</returns>
    [Fact]
    public async Task RemovedManufacturersStayHiddenAndDefaultFallsBack()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var original = fixture.Catalog.Find("TII")!;
        await fixture.Catalog.SetDefaultAsync(fixture.Settings, "TII", original.Id, default);
        await fixture.Catalog.RemoveManufacturerAsync(fixture.Settings, "TII", original.Id, default);
        Assert.Equal("Sparse Ltd", fixture.Catalog.Find("TII")!.Name);
        Assert.False(fixture.Catalog.GetView().Entries.Single(e => e.FlagId == "TII").AdministratorSelected);
        var singleton = fixture.Catalog.Find("ABC")!;
        await fixture.Catalog.RemoveManufacturerAsync(fixture.Settings, "ABC", singleton.Id, default);
        await fixture.Catalog.RefreshAsync(fixture.Settings, default);
        using var restarted = new FlagCatalog(new FlagDirectoryClient(fixture.Http));
        await restarted.LoadAsync(fixture.Settings, default);
        Assert.Null(restarted.Find("ABC"));
        Assert.Equal("Sparse Ltd", restarted.Find("TII")!.Name);
        Assert.DoesNotContain(restarted.GetView().Entries.SelectMany(e => e.Manufacturers), e => e.Id == original.Id);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => restarted.UpdateManufacturerAsync(fixture.Settings,
            "TII", original.Id, original, default));
        await Assert.ThrowsAsync<ArgumentException>(() => restarted.SetDefaultAsync(fixture.Settings,
            "TII", original.Id, default));
    }

    /// <summary>Publishes neither edits nor removals when persistent storage rejects the commit.</summary>
    /// <returns>A task completing after both mutation failure paths are verified.</returns>
    [Fact]
    public async Task FailedCommitsKeepTheOriginalCatalog()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var original = fixture.Catalog.Find("TII")!;
        fixture.Settings.FailWrites = true;
        await Assert.ThrowsAsync<IOException>(() => fixture.Catalog.UpdateManufacturerAsync(fixture.Settings,
            "TII", original.Id, original with { Name = "Unsaved" }, default));
        await Assert.ThrowsAsync<IOException>(() => fixture.Catalog.RemoveManufacturerAsync(fixture.Settings,
            "TII", original.Id, default));
        Assert.Equal(original, fixture.Catalog.Find("TII"));
    }

    /// <summary>Rejects empty names, overlong fields and unknown manufacturer identities.</summary>
    /// <returns>A task completing after invalid mutations leave the catalog intact.</returns>
    [Fact]
    public async Task InvalidEditsDoNotChangeTheCatalog()
    {
        using var fixture = new CatalogFixture();
        await fixture.InitializeAsync();
        var original = fixture.Catalog.Find("TII")!;
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Catalog.UpdateManufacturerAsync(fixture.Settings,
            "TII", original.Id, original with { Name = " " }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Catalog.UpdateManufacturerAsync(fixture.Settings,
            "TII", original.Id, original with { Address1 = new string('a', 4097) }, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Catalog.RemoveManufacturerAsync(fixture.Settings,
            "TII", "unknown", default));
        Assert.Equal(original, fixture.Catalog.Find("TII"));
    }
}
