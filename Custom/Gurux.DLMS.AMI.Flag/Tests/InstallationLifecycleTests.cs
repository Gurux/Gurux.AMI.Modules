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

using System.Text.Json;
using Gurux.DLMS.AMI.Module;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

/// <summary>Reproduces host activation before a newly installed module's database row is committed.</summary>
public sealed class InstallationLifecycleTests
{

    /// <summary>Allows first installation to initialize an empty cache before persistence exists.</summary>
    /// <returns>A task completing after the real module startup hook initializes the cache.</returns>
    [Fact]
    public async Task FirstInstallStartsBeforeModuleSettingsRecordExists()
    {
        using var fixture = new CatalogFixture();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var context = Context(new StartupSnapshot(null), services);
        await new GXFlagModule().StartAsync(context, default);
        Assert.True(fixture.Catalog.IsLoaded);
        Assert.Empty(fixture.Catalog.GetView().Entries);
        Assert.Null(fixture.Catalog.Find("TII"));
    }

    /// <summary>Loads stored manufacturer alternatives and an administrator default from the activation snapshot.</summary>
    /// <returns>A task completing after startup and cached lookup assertions.</returns>
    [Fact]
    public async Task RestartLoadsSavedDefaultFromSnapshotWithoutOpeningTheDatabase()
    {
        const string snapshot = """
            {"otherSetting":"preserve","$state":{"Entries":{"TII":{"Manufacturers":[
              {"Id":"complete","FlagId":"TII","Name":"Complete Ltd","City":"New Delhi","Country":"India"},
              {"Id":"chosen","FlagId":"TII","Name":"Admin choice"}],"DefaultManufacturerId":"chosen"}},
              "LastSuccess":"2026-11-25T06:00:00+00:00"}}
            """;
        using var fixture = new CatalogFixture();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var context = Context(new StartupSnapshot(snapshot), services);
        await new GXFlagModule().StartAsync(context, default);
        Assert.Equal("Admin choice", fixture.Catalog.Find("TII")!.Name);
        Assert.True(Assert.Single(fixture.Catalog.GetView().Entries).AdministratorSelected);
        Assert.NotNull(fixture.Catalog.GetView().LastSuccess);
    }

    /// <summary>Does not mark malformed persisted catalog state as a successful empty installation.</summary>
    /// <returns>A task completing once startup rejects invalid JSON.</returns>
    [Fact]
    public async Task InvalidSnapshotFailsStartupWithoutPublishingAnEmptyCatalog()
    {
        using var fixture = new CatalogFixture();
        using var services = new ServiceCollection().AddSingleton(fixture.Catalog).BuildServiceProvider();
        var context = Context(new StartupSnapshot("{\"$state\":"), services);
        await Assert.ThrowsAnyAsync<JsonException>(() => new GXFlagModule().StartAsync(context, default));
        Assert.False(fixture.Catalog.IsLoaded);
    }

    /// <summary>Constructs a module operation with the same supplied snapshot contract as host activation.</summary>
    /// <param name="settings">Snapshot available before the new database row is inserted.</param>
    /// <param name="services">Provider containing the real module-lifetime catalog.</param>
    /// <returns>A context suitable for invoking the real startup lifecycle hook.</returns>
    private static AmiModuleContext Context(IGXAmiModuleSettingsSnapshot settings, IServiceProvider services) => new()
    {
        ModuleId = GXFlagModule.ModuleIdentifier, Services = services, HostServices = services,
        Settings = settings, CancellationToken = default, JsonOptions = new(JsonSerializerDefaults.Web)
    };

    /// <summary>Models activation's serialized settings while rejecting premature persistent-state access.</summary>
    /// <param name="value">Settings JSON already supplied by the host, or null on a fresh install.</param>
    private sealed class StartupSnapshot(string? value) : IGXAmiModuleSettingsSnapshot
    {

        /// <inheritdoc/>
        public string? Value => value;

        /// <inheritdoc/>
        public T Read<T>() where T : new() => new();

        /// <inheritdoc/>
        public Task<T> ReadStateAsync<T>(CancellationToken cancellationToken = default) where T : class, new()
            => throw new InvalidOperationException("Module settings record is missing.");

        /// <inheritdoc/>
        public Task<T> UpdateStateAsync<T>(Action<T> update, CancellationToken cancellationToken = default) where T : class, new()
            => throw new InvalidOperationException("Module settings record is missing.");
    }
}
