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

using System.Globalization;
using System.Net.Http.Json;
using Gurux.UI.Components;
using Gurux.UI.Components.Table;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Resources = Gurux.DLMS.AMI.Flag.Properties.Resources;

namespace Gurux.DLMS.AMI.Flag;

/// <summary>Filters cached manufacturers and manages local edits, removals and default selection.</summary>
public partial class FlagAdministration
{

    /// <summary>Host-relative module endpoint used for cached administrator operations.</summary>
    private const string Endpoint = "api/modules/Gurux.DLMS.AMI.Flag/manufacturers";

    /// <summary>Cancels outstanding HTTP work when the component is disposed.</summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>Most recently received committed administrator projection.</summary>
    private FlagCatalogView? _view;

    /// <summary>Latest request failure shown to the administrator.</summary>
    private string? _error;

    /// <summary>Confirmation of the latest successful administrator operation.</summary>
    private string? _message;

    /// <summary>Whether a load, refresh or administrator mutation currently owns the UI operation slot.</summary>
    private bool _busy;

    /// <summary>Zero-based GXTable page within the current search results.</summary>
    private int _page;

    /// <summary>Group table refreshed after committed data or filter changes.</summary>
    private GXTable<FlagGroup>? _table;

    /// <summary>FLAG IDs explicitly opened by the administrator.</summary>
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);

    /// <summary>Matching groups automatically opened by the current text filters.</summary>
    private readonly HashSet<string> _filterExpanded = new(StringComparer.Ordinal);

    /// <summary>Automatically opened groups manually collapsed since the last filter change.</summary>
    private readonly HashSet<string> _filterCollapsed = new(StringComparer.Ordinal);

    /// <summary>Whether to restrict the directory to FLAG IDs with multiple alternatives.</summary>
    private bool _multipleOnly;

    /// <summary>Manufacturer selected for a context menu command.</summary>
    private FlagManufacturer? _active;

    /// <summary>Independent edit draft or immutable removal preview.</summary>
    private FlagManufacturer? _dialogItem;

    /// <summary>Whether the dialog confirms removal instead of editing details.</summary>
    private bool _removing;

    /// <summary>Requests a provider refresh after updated parameters have reached the table.</summary>
    private bool _refreshTable;

    /// <summary>Case-insensitive FLAG ID column filter.</summary>
    private string _flagFilter = "";

    /// <summary>Case-insensitive manufacturer name column filter.</summary>
    private string _nameFilter = "";

    /// <summary>Case-insensitive combined postal address column filter.</summary>
    private string _addressFilter = "";

    /// <summary>Case-insensitive country and region column filter.</summary>
    private string _countryFilter = "";

    /// <summary>Case-insensitive source status column filter.</summary>
    private string _statusFilter = "";

    /// <inheritdoc/>
    protected override Task OnInitializedAsync() => ReloadAsync();

    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_refreshTable && _table != null)
        {
            _refreshTable = false;
            await _table.RefreshDataAsync(true);
        }
    }

    /// <summary>Filters and sorts complete FLAG groups before applying GXTable paging.</summary>
    /// <param name="request">Table sorting, page bounds and cancellation.</param>
    /// <returns>The requested groups and total matching FLAG ID count.</returns>
    private ValueTask<ItemsProviderResult<FlagGroup>> GetItems(GXItemsProviderRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        var groups = _view?.Entries ?? [];
        var matches = groups.Where(MatchesGroup).ToArray();
        Func<FlagGroup, string> key = request.OrderBy switch
        {
            "Name" => group => DefaultFor(group).Name,
            _ => group => group.FlagId
        };
        var sorted = request.Descending ? matches.OrderByDescending(key, StringComparer.OrdinalIgnoreCase)
            : matches.OrderBy(key, StringComparer.OrdinalIgnoreCase);
        var rows = sorted.ThenBy(item => item.FlagId, StringComparer.Ordinal).Skip(request.StartIndex);
        if (request.Count > 0)
        {
            rows = rows.Take(request.Count);
        }
        return ValueTask.FromResult(new ItemsProviderResult<FlagGroup>(rows.ToArray(), matches.Length));
    }

    /// <summary>Matches all column filters against the same manufacturer without discarding its alternatives.</summary>
    /// <param name="group">Complete FLAG group to test.</param>
    /// <returns>Whether the group satisfies the duplicate-only selection and column filters.</returns>
    private bool MatchesGroup(FlagGroup group) => (!_multipleOnly || group.Manufacturers.Count > 1) &&
        Matches(group.FlagId, _flagFilter) && group.Manufacturers.Any(item =>
            Matches(item.Name, _nameFilter) && Matches(Address(item), _addressFilter) &&
            Matches(item.Country + " " + item.Region, _countryFilter) && Matches(item.Status, _statusFilter));

    /// <summary>Returns all alternatives in one group, sorted by its manufacturer table heading.</summary>
    /// <param name="group">Complete group on the current outer page.</param>
    /// <param name="request">Manufacturer sorting and cancellation.</param>
    /// <returns>Every alternative so that a FLAG ID is never split across pages.</returns>
    private static ValueTask<ItemsProviderResult<FlagManufacturer>> GetManufacturers(FlagGroup group, GXItemsProviderRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        Func<FlagManufacturer, string> key = request.OrderBy switch
        {
            "Name" => item => item.Name,
            "Address" => Address,
            "Country" => item => item.Country,
            "Status" => item => item.Status,
            _ => item => item.Id == group.DefaultManufacturerId ? "0" : "1"
        };
        var sorted = request.Descending ? group.Manufacturers.OrderByDescending(key, StringComparer.OrdinalIgnoreCase)
            : group.Manufacturers.OrderBy(key, StringComparer.OrdinalIgnoreCase);
        return ValueTask.FromResult(new ItemsProviderResult<FlagManufacturer>(
            sorted.ThenBy(item => item.Id, StringComparer.Ordinal).ToArray(), group.Manufacturers.Count));
    }

    /// <summary>Finds the effective client-facing default in a committed group.</summary>
    /// <param name="group">Group whose default is displayed in the summary.</param>
    /// <returns>The manufacturer selected by the catalog.</returns>
    private static FlagManufacturer DefaultFor(FlagGroup group) => group.Manufacturers.Single(item => item.Id == group.DefaultManufacturerId);

    /// <summary>Checks manual expansion and temporary filter expansion.</summary>
    /// <param name="group">Group to display.</param>
    /// <returns>Whether manufacturer rows are visible.</returns>
    private bool IsExpanded(FlagGroup group) => _expanded.Contains(group.FlagId) ||
        (_filterExpanded.Contains(group.FlagId) && !_filterCollapsed.Contains(group.FlagId));

    /// <summary>Toggles the alternatives without changing the current page or default.</summary>
    /// <param name="group">Group whose expansion button was activated.</param>
    private void ToggleGroup(FlagGroup group)
    {
        if (IsExpanded(group))
        {
            _expanded.Remove(group.FlagId);
            _filterCollapsed.Add(group.FlagId);
        }
        else
        {
            _expanded.Add(group.FlagId);
            _filterCollapsed.Remove(group.FlagId);
        }
    }

    /// <summary>Matches a column value without considering case.</summary>
    /// <param name="value">Column or combined search text.</param>
    /// <param name="filter">Administrator-entered substring.</param>
    /// <returns>Whether the trimmed filter occurs in the value.</returns>
    private static bool Matches(string value, string filter) => value.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Combines address fields for local search and sorting.</summary>
    /// <param name="item">Manufacturer whose postal address is searched.</param>
    /// <returns>Space-separated postal address fields.</returns>
    /// <remarks>An explicit array selects the array overload and avoids compiler-generated framework inline-array dependencies.</remarks>
    private static string Address(FlagManufacturer item)
        => string.Join(" ", new[] { item.Address1, item.Address2, item.PostalCode, item.City, item.CountryRegion });

    /// <summary>Loads the server's in-memory administrator projection and resets paging.</summary>
    /// <returns>A task completing after the view or an error is displayed.</returns>
    private Task ReloadAsync() => RunAsync(async () =>
    {
        _view = await Http.GetFromJsonAsync<FlagCatalogView>(Endpoint, _lifetime.Token)
            ?? throw new InvalidOperationException(Resources.EmptyResponse);
        ApplyFilters();
    });

    /// <summary>Downloads current manufacturer data and displays the committed catalog.</summary>
    /// <returns>A task completing after the refreshed view or an error is displayed.</returns>
    private Task CheckManuallyAsync() => RunAsync(async () =>
    {
        using var response = await Http.PostAsync(Endpoint + "/refresh", null, _lifetime.Token);
        response.EnsureSuccessStatusCode();
        _view = await response.Content.ReadFromJsonAsync<FlagCatalogView>(_lifetime.Token)
            ?? throw new InvalidOperationException(Resources.EmptyResponse);
        ApplyFilters();
    });

    /// <summary>Saves an override or restores automatic selection through the module API.</summary>
    /// <param name="flagId">FLAG ID owning the selected alternative.</param>
    /// <param name="manufacturerId">Manufacturer identity to select, or null for automatic selection.</param>
    /// <returns>A task completing after the committed response or an error is displayed.</returns>
    private Task SelectDefaultAsync(string flagId, string? manufacturerId) => RunAsync(async () =>
    {
        using var response = await Http.PutAsJsonAsync(Endpoint + "/" + Uri.EscapeDataString(flagId) + "/default",
            new SetDefaultRequest(manufacturerId), _lifetime.Token);
        response.EnsureSuccessStatusCode();
        _view = await response.Content.ReadFromJsonAsync<FlagCatalogView>(_lifetime.Token)
            ?? throw new InvalidOperationException(Resources.EmptyResponse);
        _message = string.Format(CultureInfo.CurrentCulture, Resources.DefaultSaved, flagId);
        ApplyFilters();
    });

    /// <summary>Opens an independent draft for the selected manufacturer.</summary>
    private void Edit() => OpenDialog(false);

    /// <summary>Shows the selected manufacturer's details before confirming removal.</summary>
    private void Remove() => OpenDialog(true);

    /// <summary>Captures the active row without changing its committed values.</summary>
    /// <param name="removing">Whether to show removal confirmation instead of editable inputs.</param>
    private void OpenDialog(bool removing)
    {
        if (_busy || _active == null || _dialogItem != null)
        {
            return;
        }
        _error = null;
        _message = null;
        _removing = removing;
        _dialogItem = _active with { };
    }

    /// <summary>Discards the draft or removal preview when no save is in progress.</summary>
    private void CloseDialog()
    {
        if (!_busy)
        {
            _dialogItem = null;
            _error = null;
        }
    }

    /// <summary>Commits the dialog operation and replaces the table with the server's committed view.</summary>
    /// <returns>A task completing after the dialog closes or displays a retryable error.</returns>
    private Task ConfirmAsync()
    {
        var item = _dialogItem;
        if (item == null)
        {
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var url = Endpoint + "/" + Uri.EscapeDataString(item.FlagId) + "/items/" + Uri.EscapeDataString(item.Id);
            using var response = _removing ? await Http.DeleteAsync(url, _lifetime.Token)
                : await Http.PutAsJsonAsync(url, item, _lifetime.Token);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(_lifetime.Token);
                throw new InvalidOperationException(error?.GetValueOrDefault("error") ?? Resources.StorageUnavailable);
            }
            _view = await response.Content.ReadFromJsonAsync<FlagCatalogView>(_lifetime.Token)
                ?? throw new InvalidOperationException(Resources.EmptyResponse);
            _message = _removing ? Resources.ManufacturerRemoved : Resources.ManufacturerSaved;
            _dialogItem = null;
            ApplyFilters();
        });
    }

    /// <summary>Serializes UI operations, reports failures and releases the busy state.</summary>
    /// <param name="action">View load, refresh or administrator mutation to execute.</param>
    /// <returns>A task completing once the action finishes or its error is captured.</returns>
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        _error = null;
        _message = null;
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _error = error.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Formats a refresh time using the administrator's current culture and time zone.</summary>
    /// <param name="value">Refresh timestamp, or null before the first run.</param>
    /// <returns>A localized local date/time, or the localized never label.</returns>
    private static string FormatTime(DateTimeOffset? value) => value?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? Resources.Never;

    /// <summary>Resets selection and paging, then refreshes GXTable after parameter rendering.</summary>
    private void ApplyFilters()
    {
        _active = null;
        _page = 0;
        _filterExpanded.Clear();
        _filterCollapsed.Clear();
        if (new[] { _flagFilter, _nameFilter, _addressFilter, _countryFilter, _statusFilter }.Any(value => !string.IsNullOrWhiteSpace(value)))
        {
            foreach (var group in (_view?.Entries ?? []).Where(MatchesGroup))
            {
                _filterExpanded.Add(group.FlagId);
            }
        }
        _refreshTable = true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
