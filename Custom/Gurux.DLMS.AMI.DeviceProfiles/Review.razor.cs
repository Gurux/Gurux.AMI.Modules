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
using Resources = Gurux.DLMS.AMI.DeviceProfiles.Properties.ReviewResources;

namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Pages submission metadata and loads source only for an explicitly selected review.</summary>
public partial class Review
{

    /// <summary>Host-relative endpoint shared by metadata, review and publication requests.</summary>
    private const string Api = "api/modules/" + GXDeviceProfilesModule.ModuleIdentifier + "/submissions";

    /// <summary>Cancels HTTP requests when the reviewer leaves the component.</summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>Table refreshed after decisions or search changes.</summary>
    private GXTable<ProfileSubmission>? _table;

    /// <summary>Selected submission including its sanitized GXC source.</summary>
    private ProfileSubmission? _selected;

    /// <summary>Reviewer note, required when rejecting a submission.</summary>
    private string _note = "";

    /// <summary>Bounded search text sent to server metadata search.</summary>
    private string _search = "";

    /// <summary>Localized failure displayed after an unsuccessful request.</summary>
    private string? _error;

    /// <summary>Prevents overlapping review, selection and publication operations.</summary>
    private bool _busy;

    /// <summary>Zero-based page selected in GXTable.</summary>
    private int _page;

    /// <summary>Metadata rows per request, capped by the API limit.</summary>
    private int _pageSize = 50;

    /// <summary>Total metadata matches reported by the server.</summary>
    private int _totalCount;

    /// <summary>Whether a metadata request has successfully completed.</summary>
    private bool _loaded;

    /// <summary>Defers search refresh until updated parameters reach GXTable.</summary>
    private bool _refreshTable;

    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_refreshTable && _table != null)
        {
            _refreshTable = false;
            await _table.RefreshDataAsync(true);
        }
    }

    /// <summary>Requests one metadata page and reads its total count without downloading other sources.</summary>
    /// <param name="request">Page offset, row count and cancellation supplied by GXTable.</param>
    /// <returns>Requested metadata rows and the total matching row count.</returns>
    private async ValueTask<ItemsProviderResult<ProfileSubmission>> GetItemsAsync(GXItemsProviderRequest request)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken, _lifetime.Token);
        try
        {
            var limit = Math.Clamp(request.Count, 1, 200);
            var search = _search.Trim();
            if (search.Length > 256)
            {
                search = search[..256];
            }
            var url = Api + "?offset=" + Math.Max(0, request.StartIndex).ToString(CultureInfo.InvariantCulture)
                + "&limit=" + limit.ToString(CultureInfo.InvariantCulture) + "&search=" + Uri.EscapeDataString(search);
            using var response = await Http.GetAsync(url, cancellation.Token);
            response.EnsureSuccessStatusCode();
            var rows = await response.Content.ReadFromJsonAsync<List<ProfileSubmission>>(cancellation.Token)
                ?? throw new System.Text.Json.JsonException();
            if (!response.Headers.TryGetValues("X-Total-Count", out var totals)
                || !int.TryParse(totals.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var total)
                || total < 0)
            {
                throw new System.Text.Json.JsonException();
            }
            cancellation.Token.ThrowIfCancellationRequested();
            _totalCount = total;
            _loaded = true;
            _error = null;
            return new ItemsProviderResult<ProfileSubmission>(rows, total);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new ItemsProviderResult<ProfileSubmission>([], _totalCount);
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            _error = Resources.RequestFailed;
            await InvokeAsync(StateHasChanged);
            return new ItemsProviderResult<ProfileSubmission>([], 0);
        }
    }

    /// <summary>Resets metadata paging when the reviewer changes the search text.</summary>
    private void ApplySearch()
    {
        _page = 0;
        _refreshTable = true;
    }

    /// <summary>Keeps the table page size within the server request bounds.</summary>
    /// <param name="value">Requested number of rows per page.</param>
    private void SetPageSize(int value)
    {
        _pageSize = Math.Clamp(value, 1, 200);
        _page = 0;
    }

    /// <summary>Reloads the visible metadata page without fetching GXC sources.</summary>
    /// <returns>A task completing after the current table page refreshes.</returns>
    private Task RefreshAsync() => _table?.RefreshDataAsync(true) ?? Task.CompletedTask;

    /// <summary>Loads source only for the submission explicitly selected for review.</summary>
    /// <param name="id">Submission to open.</param>
    /// <returns>A task completing after the detail or a localized error is displayed.</returns>
    private Task SelectAsync(Guid id) => RunAsync(async () =>
    {
        _selected = await Http.GetFromJsonAsync<ProfileSubmission>(Api + "/" + id, _lifetime.Token);
        _note = "";
    });

    /// <summary>Commits the reviewer decision and refreshes the current metadata page.</summary>
    /// <param name="approve">Whether to approve instead of reject the selected source.</param>
    /// <returns>A task completing after the decision or a localized error is displayed.</returns>
    private Task DecideAsync(bool approve) => RunAsync(async () =>
    {
        using var response = await Http.PostAsJsonAsync(Api + "/" + _selected!.Id + "/review", new ProfileReviewRequest(approve, _note), _lifetime.Token);
        response.EnsureSuccessStatusCode();
        _selected = await response.Content.ReadFromJsonAsync<ProfileSubmission>(_lifetime.Token);
        await RefreshAsync();
    });

    /// <summary>Explicitly requests a GitHub pull request and preserves retryable publication failures.</summary>
    /// <returns>A task completing after the publication result or a localized request error is displayed.</returns>
    private Task PublishAsync() => RunAsync(async () =>
    {
        using var response = await Http.PostAsJsonAsync(Api + "/" + _selected!.Id + "/publish", new { }, _lifetime.Token);
        if (response.StatusCode != System.Net.HttpStatusCode.BadGateway)
        {
            response.EnsureSuccessStatusCode();
        }
        _selected = await response.Content.ReadFromJsonAsync<ProfileSubmission>(_lifetime.Token);
        await RefreshAsync();
    });

    /// <summary>Serializes review operations and presents localized request failures.</summary>
    /// <param name="operation">Selected-source request or explicit reviewer action.</param>
    /// <returns>A task completing when the operation finishes or its error is displayed.</returns>
    private async Task RunAsync(Func<Task> operation)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        _error = null;
        try
        {
            await operation();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            _error = Resources.RequestFailed;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Returns a localized label for each persisted review and publication state.</summary>
    /// <param name="state">Persisted submission state.</param>
    /// <returns>The localized state label.</returns>
    private static string Status(ProfileSubmissionState state) => state switch
    {
        ProfileSubmissionState.Pending => Resources.Pending,
        ProfileSubmissionState.Approved => Resources.Approved,
        ProfileSubmissionState.Rejected => Resources.Rejected,
        ProfileSubmissionState.Published => Resources.PullRequestCreated,
        _ => Resources.UnknownStatus
    };

    /// <inheritdoc/>
    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
