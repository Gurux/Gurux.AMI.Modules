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
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Resources = Gurux.AMI.ScriptManagement.Properties.ReviewResources;

namespace Gurux.AMI.ScriptManagement;

/// <summary>Pages script metadata and fetches source only for the selected revision.</summary>
public partial class ScriptManagement
{

    /// <summary>Host-relative API path used for metadata, source and review requests.</summary>
    private const string Endpoint = "api/modules/Gurux.AMI.ScriptManagement/";

    /// <summary>Cancels outstanding requests when the component is disposed.</summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>Current cancellable source, submission or review operation.</summary>
    private CancellationTokenSource? _operation;

    /// <summary>Published metadata used to choose the base version of an update.</summary>
    private IReadOnlyList<ScriptManifest> _catalog = [];

    /// <summary>Metadata table refreshed by search and review operations.</summary>
    private GXTable<ScriptProposal>? _table;

    /// <summary>Full selected source, absent until its detail request succeeds.</summary>
    private ScriptProposal? _preview;

    /// <summary>Latest row selected during an operation, loaded when that operation finishes without cancelling publication.</summary>
    private ScriptProposal? _pendingSelection;

    /// <summary>Zero-based page displayed by the metadata table.</summary>
    private int _page;

    /// <summary>Maximum metadata rows requested per table page.</summary>
    private int _pageSize = 50;

    /// <summary>Total matching metadata rows reported by the server.</summary>
    private int _totalCount;

    /// <summary>Whether a metadata page has loaded successfully.</summary>
    private bool _loaded;

    /// <summary>Defers refresh until changed paging parameters reach the table.</summary>
    private bool _refreshTable;

    /// <summary>Bounded text sent to server-side metadata search.</summary>
    private string _search = "";

    /// <summary>Selected metadata row, replaced with detail after source loading.</summary>
    private ScriptProposal? _active;

    /// <summary>Editable request for a new script or published-version update.</summary>
    private SubmitScriptRequest _submission = new();

    /// <summary>Published script selected as the base of an update.</summary>
    private string _selectedId = "";

    /// <summary>Prevents overlapping source, submission and review operations.</summary>
    private bool _busy;

    /// <summary>Recreates the table after submitting or reviewing a script.</summary>
    private int _tableVersion;

    /// <summary>Encoded localized request error shown to the user.</summary>
    private string? _error;

    /// <summary>Localized operation result shown to the user.</summary>
    private string? _message;

    /// <summary>Whether the selected source and revision are unavailable or another operation is running.</summary>
    private bool ReviewDisabled => _busy || _active == null || _active.Status != "Pending" || _preview == null || _preview.Id != _active.Id || _preview.Revision != _active.Revision;

    /// <inheritdoc/>
    protected override Task OnInitializedAsync() => RefreshAsync();

    /// <summary>Requests only the visible page of metadata and its server-side total.</summary>
    /// <param name="request">Visible table offset, row count and cancellation token.</param>
    /// <returns>The requested metadata page and total server-side match count.</returns>
    private async ValueTask<ItemsProviderResult<ScriptProposal>> GetItems(GXItemsProviderRequest request)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken, _lifetime.Token);
        try
        {
            var limit = request.Count <= 0 ? 50 : Math.Clamp(request.Count, 1, 200);
            var search = _search.Trim();
            if (search.Length > 256)
            {
                search = search[..256];
            }
            var url = Endpoint + "submissions?offset=" + Math.Max(0, request.StartIndex).ToString(CultureInfo.InvariantCulture)
                + "&limit=" + limit.ToString(CultureInfo.InvariantCulture) + "&search=" + Uri.EscapeDataString(search);
            using var response = await Http.GetAsync(url, cancellation.Token);
            await CheckResponseAsync(response, cancellation.Token);
            var rows = await response.Content.ReadFromJsonAsync<List<ScriptProposal>>(cancellation.Token)
                ?? throw new System.Text.Json.JsonException();
            if (!response.Headers.TryGetValues("X-Total-Count", out var totals)
                || !int.TryParse(totals.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var total) || total < 0)
            {
                throw new System.Text.Json.JsonException();
            }
            cancellation.Token.ThrowIfCancellationRequested();
            _totalCount = total;
            _loaded = true;
            return new ItemsProviderResult<ScriptProposal>(rows, total);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new ItemsProviderResult<ScriptProposal>([], _totalCount);
        }
        catch (ResponseException error)
        {
            _error = error.Message;
            await InvokeAsync(StateHasChanged);
            return new ItemsProviderResult<ScriptProposal>([], 0);
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            _error = Resources.RequestFailed;
            await InvokeAsync(StateHasChanged);
            return new ItemsProviderResult<ScriptProposal>([], 0);
        }
    }

    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_refreshTable && _table != null)
        {
            _refreshTable = false;
            await _table.RefreshDataAsync(true);
        }
    }

    /// <summary>Resets selection and paging before reloading matching metadata.</summary>
    private void ApplySearch()
    {
        _active = null;
        _preview = null;
        _pendingSelection = null;
        _page = 0;
        _refreshTable = true;
    }

    /// <summary>Clamps the selected page size to the server bounds.</summary>
    /// <param name="value">Requested metadata rows per page.</param>
    private void SetPageSize(int value)
    {
        _pageSize = Math.Clamp(value, 1, 200);
        _page = 0;
    }

    /// <summary>Queues the latest selection during an operation or loads its source immediately when idle.</summary>
    /// <returns>A task completing when selected source has loaded or its error is shown.</returns>
    private Task SelectActiveAsync()
    {
        _preview = null;
        _pendingSelection = null;
        if (_busy)
        {
            _pendingSelection = _active;
            return Task.CompletedTask;
        }
        if (_active == null)
        {
            return Task.CompletedTask;
        }
        var selected = _active;
        return RunAsync(async token =>
        {
            using var response = await Http.GetAsync(Endpoint + "submissions/" + selected.Id, token);
            await CheckResponseAsync(response, token);
            var detail = await response.Content.ReadFromJsonAsync<ScriptProposal>(token);
            if (_active?.Id == selected.Id && detail?.Id == selected.Id)
            {
                _active = detail;
                _preview = detail;
            }
        });
    }

    /// <summary>Returns the localized label for a new script or update.</summary>
    /// <param name="kind">Persisted new-script or update identifier.</param>
    /// <returns>The localized new-script or update label.</returns>
    private static string KindLabel(string kind) => kind == "Update" ? Resources.UpdateKind : Resources.NewKind;

    /// <summary>Returns the localized label for a persisted review state.</summary>
    /// <param name="status">Persisted submission state.</param>
    /// <returns>The localized review state label.</returns>
    private static string StatusLabel(string status) => status switch
    {
        "Pending" => Resources.Pending,
        "Approved" => Resources.Approved,
        "Rejected" => Resources.Rejected,
        "Publishing" => Resources.Publishing,
        "Published" => Resources.Published,
        _ => Resources.Unknown
    };

    /// <summary>Copies published metadata and its version into an update submission.</summary>
    /// <param name="args">Selected published script identifier.</param>
    private void SelectPublished(ChangeEventArgs args)
    {
        _selectedId = args.Value?.ToString() ?? "";
        var manifest = _catalog.FirstOrDefault(item => item.Id == _selectedId);
        _submission = manifest == null ? new SubmitScriptRequest() : new SubmitScriptRequest
        {
            ScriptId = manifest.Id,
            FileName = manifest.FileName,
            Description = manifest.Description,
            Author = manifest.Author,
            License = manifest.License,
            AmiVersionRange = manifest.AmiVersionRange,
            BaseVersion = manifest.Version
        };
    }

    /// <summary>Refreshes metadata and published versions, clearing the source selection.</summary>
    /// <returns>A task completing when the published catalog has refreshed.</returns>
    private Task RefreshAsync() => RunAsync(async token =>
    {
        await LoadAsync(token);
    });

    /// <summary>Invalidates selected source and reloads the published catalog metadata.</summary>
    /// <param name="token">Cancellation token for the current operation.</param>
    /// <returns>A task completing when published metadata has loaded or its outage is shown.</returns>
    private async Task LoadAsync(CancellationToken token)
    {
        _active = null;
        _preview = null;
        ++_tableVersion;
        try
        {
            _catalog = await Http.GetFromJsonAsync<List<ScriptManifest>>(Endpoint + "catalog", token) ?? [];
        }
        catch (HttpRequestException)
        {
            _error = Resources.CatalogUnavailable;
        }
    }

    /// <summary>Submits source for administrator review and refreshes the metadata table.</summary>
    /// <returns>A task completing when submission succeeds or its error is shown.</returns>
    private Task SubmitAsync() => RunAsync(async token =>
    {
        using var response = await Http.PostAsJsonAsync(Endpoint + "submissions", _submission, token);
        await CheckResponseAsync(response, token);
        _submission = new();
        _selectedId = "";
        _message = Resources.SubmittedMessage;
        await LoadAsync(token);
    });

    /// <summary>Approves and immediately publishes the selected loaded revision.</summary>
    /// <returns>A task completing when approval and publication succeeds or its error is shown.</returns>
    private Task ApproveAsync() => ReviewAsync(true);

    /// <summary>Rejects the selected loaded revision without publishing it.</summary>
    /// <returns>A task completing when rejection succeeds or its error is shown.</returns>
    private Task RejectAsync() => ReviewAsync(false);

    /// <summary>Sends a decision only for the revision whose source has been loaded.</summary>
    /// <param name="approve">Whether to approve and publish instead of rejecting.</param>
    /// <returns>A task completing when the selected revision decision finishes.</returns>
    private Task ReviewAsync(bool approve)
    {
        if (ReviewDisabled)
        {
            return Task.CompletedTask;
        }
        var request = new ReviewScriptRequest(_preview!.Id, _preview.Revision);
        return RunAsync(async token =>
        {
            using var response = await Http.PostAsJsonAsync(Endpoint + (approve ? "approve" : "reject"), request, token);
            await CheckResponseAsync(response, token);
            _message = approve ? Resources.ApprovedMessage : Resources.RejectedMessage;
            await LoadAsync(token);
        });
    }

    /// <summary>Converts an unsuccessful response into a bounded problem message.</summary>
    /// <param name="response">HTTP response whose status and bounded problem detail are checked.</param>
    /// <param name="token">Cancellation token for the current operation.</param>
    /// <returns>A task completing for successful responses; unsuccessful responses throw.</returns>
    private static async Task CheckResponseAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        string message = string.Format(CultureInfo.CurrentCulture, Resources.StatusFailure, (int)response.StatusCode);
        // Read a bounded problem document, and render its detail as ordinary encoded text.
        // Runtime modules cannot rely on typed header members surviving the host's browser trimming.
        var contentType = response.Content.Headers.TryGetValues("Content-Type", out var values) ? values.FirstOrDefault() : null;
        var mediaType = contentType?.Split(';')[0].Trim();
        if (string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = await response.Content.ReadAsStreamAsync(token);
            var buffer = new byte[4097];
            int length = 0;
            while (length < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(length), token);
                if (read == 0)
                {
                    break;
                }
                length += read;
            }
            if (length <= 4096)
            {
                try
                {
                    using var problem = System.Text.Json.JsonDocument.Parse(buffer.AsMemory(0, length));
                    if (problem.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                        problem.RootElement.TryGetProperty("detail", out var detail) &&
                        detail.ValueKind == System.Text.Json.JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(detail.GetString()))
                    {
                        message = string.Format(CultureInfo.CurrentCulture, Resources.ProblemFailure, (int)response.StatusCode, detail.GetString());
                    }
                }
                catch (System.Text.Json.JsonException)
                {
                    // Keep the status-based fallback for invalid response bodies.
                }
            }
        }
        throw new ResponseException(message);
    }

    /// <summary>Identifies a bounded HTTP response message that is safe to display as encoded text.</summary>
    /// <param name="message">Status-based fallback or bounded server problem detail.</param>
    private sealed class ResponseException(string message) : HttpRequestException(message);

    /// <summary>Serializes operations and reports localized cancellation and failure messages.</summary>
    /// <param name="action">Cancellable operation to execute.</param>
    /// <returns>A task completing after the operation or its localized failure is displayed.</returns>
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        _error = null;
        _message = null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = cancellation;
        try
        {
            await action(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _message = Resources.CancelledMessage;
        }
        catch (HttpRequestException ex)
        {
            _error = ex.Message;
        }
        catch (Exception)
        {
            _error = Resources.RequestFailed;
        }
        finally
        {
            _operation = null;
            _busy = false;
            if (_pendingSelection != null && !_lifetime.IsCancellationRequested)
            {
                _active = _pendingSelection;
                await SelectActiveAsync();
            }
        }
    }

    /// <summary>Requests cancellation of the current explicit operation.</summary>
    private void Cancel()
    {
        _pendingSelection = null;
        _operation?.Cancel();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _pendingSelection = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
