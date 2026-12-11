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

using Gurux.DLMS.AMI.Http;
using System.Text.Json;
using Gurux.DLMS.AMI.Shared.DTOs.Device;
using Gurux.DLMS.AMI.Shared.Rest;
using Gurux.UI.Components;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Gurux.UI.Components.Tab;

namespace Gurux.AMI.Device.Importer;

/// <summary>Provides device import input, preview, confirmation, resumable batches, and cancellation controls.</summary>
/// <remarks>Uses host-managed policies, notifications, progress, and device groups without module-owned database tables.</remarks>
public partial class DeviceImporterExtension : IDisposable
{

    /// <summary>Gets or sets whether this visible view contributes its contextual import help topic.</summary>
    [CascadingParameter(Name = "GXHelpActive")]
    public bool HelpActive { get; set; } = true;

    /// <summary>Gets or sets the template, batch size, and new or existing group preferences.</summary>
    [Parameter] public DeviceImportSettings Settings { get; set; } = new();

    /// <summary>Gets or sets the callback invoked before importing and after a new group becomes selected.</summary>
    [Parameter] public EventCallback<object> SettingsChanged { get; set; }

    /// <summary>Gets or sets the delimited device input.</summary>
    [Parameter] public string Text { get; set; } = "";

    /// <summary>Gets or sets the reporter used while submitting an import to the durable server queue.</summary>
    /// <remarks>Durable execution progress is shown in the server job list after acceptance.</remarks>
    [Parameter] public IGXProgress? ImportProgress { get; set; }

    /// <summary>Gets or sets the authenticated HTTP client used for host and module API calls.</summary>
    [Inject] private HttpClient Http { get; set; } = default!;

    /// <summary>Gets or sets the host reporter used for preview and default import progress.</summary>
    [Inject] private IGXProgress Progress { get; set; } = default!;

    /// <summary>Gets or sets the component service provider used to locate optional notifications.</summary>
    [Inject] private IServiceProvider Services { get; set; } = default!;

    /// <summary>Gets or sets the logger receiving import operation failures.</summary>
    [Inject] private ILogger<DeviceImporterExtension> Logger { get; set; } = default!;

    /// <summary>Gets the optional AMI notification service used to report errors.</summary>
    private IGXNotificationService? Notifications => Services.GetService<IGXNotificationService>();

    /// <summary>Groups import notifications so a new operation can replace earlier errors.</summary>
    private const string NotificationKey = "Modules/DeviceImporter/Import";

    /// <summary>Cancels outstanding component operations when the view is disposed.</summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>Tracks cancellation of the active preview or import operation.</summary>
    private CancellationTokenSource? _operation;

    /// <summary>Separates import input, optional preview and durable server jobs.</summary>
    private GXTabControl? _tabs;

    /// <summary>Maximum number of matching suggestions requested for either searchable selector.</summary>
    private const int SelectorItemLimit = 20;

    /// <summary>Caches accessible templates returned by searches and selected-template hydration.</summary>
    private List<GXDeviceTemplate> _templates = [];

    /// <summary>Contains accessible groups available for selection and newly confirmed groups.</summary>
    private List<GXDeviceGroup> _groups = [];

    /// <summary>Retains original device input associated with the successful preview.</summary>
    private List<GXDevice>? _previewDevices;

    /// <summary>Contains proposed create or update actions displayed for review.</summary>
    private List<DeviceImportPreviewRow> _preview = [];

    /// <summary>Maximum number of preview rows rendered at once.</summary>
    private const int PreviewPageSize = 50;

    /// <summary>Zero-based preview page currently visible.</summary>
    private int _previewPage;

    /// <summary>Gets the preview page count, retaining one empty page for safe navigation.</summary>
    private int PreviewPageCount => Math.Max(1, (_preview.Count + PreviewPageSize - 1) / PreviewPageSize);

    /// <summary>Gets only the current page while retaining the complete preview for confirmation and checkpoints.</summary>
    private IEnumerable<DeviceImportPreviewRow> PreviewPageRows => _preview.Skip(_previewPage * PreviewPageSize).Take(PreviewPageSize);

    /// <summary>Moves to the previous preview page when one exists.</summary>
    private void PreviousPreviewPage()
    {
        if (_previewPage > 0)
        {
            _previewPage--;
        }
    }

    /// <summary>Moves to the next preview page without exceeding the retained preview.</summary>
    private void NextPreviewPage()
    {
        if (_previewPage + 1 < PreviewPageCount)
        {
            _previewPage++;
        }
    }

    /// <summary>Retains original batches and preview tokens for confirmation and safe retries.</summary>
    private List<DeviceImportBatch> _batches = [];

    /// <summary>Stores the localized operation status displayed in the view.</summary>
    private string _status = "";

    /// <summary>Indicates whether input rows include device serial numbers.</summary>
    private bool _serialNumber;

    /// <summary>Indicates whether meters initiate connections and omit host and port input.</summary>
    private bool _autoConnect;

    /// <summary>Indicates whether accessible devices may be matched and updated by name.</summary>
    private bool _updateExisting;

    /// <summary>Disables conflicting actions while preview or import is running.</summary>
    private bool _importing;

    /// <summary>Disables conflicting actions while templates, groups, or file input are loading.</summary>
    private bool _loading;

    /// <summary>Selects the resume action once a batch write has been attempted.</summary>
    private bool _hasAttemptedImport;

    /// <summary>Requires a new preview after the host reports an import conflict.</summary>
    private bool _retryBlocked;

    /// <summary>Blocks blind group creation retries when the previous outcome is unknown.</summary>
    private bool _groupCreationUncertain;



    /// <summary>Retains the input snapshot used to detect changes after preview.</summary>
    private PreviewInput? _previewInput;

    /// <summary>Captures input and group options so changed settings cannot confirm an obsolete preview.</summary>
    private sealed record PreviewInput
    {

        /// <summary>Creates an immutable snapshot of the current import input.</summary>
        /// <param name="text">The complete delimited input.</param>
        /// <param name="template">The selected template identifier.</param>
        /// <param name="templateSettings">The template settings at preview time.</param>
        /// <param name="batchSize">The maximum number of devices per request.</param>
        /// <param name="group">The requested new group name.</param>
        /// <param name="existingGroup">The selected existing group identifier.</param>
        /// <param name="serial">Whether rows contain serial numbers.</param>
        /// <param name="autoConnect">Whether meters initiate connections.</param>
        /// <param name="update">Whether existing devices may be updated by name.</param>
        public PreviewInput(string text, Guid? template, string? templateSettings, int batchSize, string? group, Guid? existingGroup, bool serial, bool autoConnect, bool update)
        {
            Text = text;
            Template = template;
            TemplateSettings = templateSettings;
            BatchSize = batchSize;
            Group = group;
            ExistingGroup = existingGroup;
            Serial = serial;
            AutoConnect = autoConnect;
            Update = update;
        }

        /// <summary>Gets the complete delimited input.</summary>
        public string Text { get; }

        /// <summary>Gets the selected template identifier.</summary>
        public Guid? Template { get; }

        /// <summary>Gets the template settings at preview time.</summary>
        public string? TemplateSettings { get; }

        /// <summary>Gets the maximum number of devices per request.</summary>
        public int BatchSize { get; }

        /// <summary>Gets the requested new group name.</summary>
        public string? Group { get; }

        /// <summary>Gets the selected existing group identifier.</summary>
        public Guid? ExistingGroup { get; }

        /// <summary>Gets whether rows contain serial numbers.</summary>
        public bool Serial { get; }

        /// <summary>Gets whether meters initiate connections.</summary>
        public bool AutoConnect { get; }

        /// <summary>Gets whether existing devices may be updated by name.</summary>
        public bool Update { get; }
    }

    /// <summary>Captures the current device input and selected import options.</summary>
    /// <returns>A value snapshot for comparison with the successful preview.</returns>
    private PreviewInput CurrentInput() => new(Text, Settings.DefaultDeviceTemplate,
        _templates.SingleOrDefault(t => t.Id == Settings.DefaultDeviceTemplate)?.Settings,
        Settings.BatchSize, Settings.BatchName, Settings.ExistingDeviceGroup, _serialNumber, _autoConnect, _updateExisting);

    /// <summary>Updates the batch size using a native change event and discards the previous preview.</summary>
    /// <param name="args">The selected batch size supplied by the browser.</param>
    private void BatchSizeChanged(ChangeEventArgs args)
    {
        if (int.TryParse(args.Value?.ToString(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var batchSize))
        {
            Settings.BatchSize = batchSize;
            InvalidatePreview();
        }
    }

    /// <summary>Updates the optional new group name and discards the previous preview.</summary>
    /// <param name="args">The group name entered in the browser.</param>
    private void BatchNameChanged(ChangeEventArgs args)
    {
        Settings.BatchName = args.Value?.ToString();
        InvalidatePreview();
    }

    /// <summary>Updates the device input and discards the previous preview.</summary>
    /// <param name="args">The delimited device text entered in the browser.</param>
    private void TextChanged(ChangeEventArgs args)
    {
        Text = args.Value?.ToString() ?? "";
        InvalidatePreview();
    }

    /// <summary>Discards device previews, pending batch tokens, and confirmed counters after an input change or completion.</summary>
    private void InvalidatePreview()
    {
        _previewDevices = null;
        _preview.Clear();
        _previewPage = 0;
        _batches.Clear();
        _previewInput = null;
        _jobRequest = null;
        _hasAttemptedImport = _retryBlocked = false;
    }

    /// <summary>Chooses an existing group, clears new-group preferences, and invalidates the preview.</summary>
    private void ExistingGroupChanged()
    {
        if (Settings.ExistingDeviceGroup != null)
        {
            Settings.BatchName = null;
            _groupCreationUncertain = false;
        }
        InvalidatePreview();
    }

    /// <summary>Logs an operation failure and reports it through AMI notifications.</summary>
    /// <param name="error">The exception to report.</param>
    /// <param name="key">The notification grouping key.</param>
    private void ReportError(Exception error, string key)
    {
        Logger.LogError(error, "Device importer operation failed: {Operation}", key);
        Notifications?.ReportError(error, key);
    }

    /// <summary>Resolves existing selection identifiers without loading complete template or group catalogs.</summary>
    /// <returns>A task completing after the selected items or their errors have been handled.</returns>
    protected override async Task OnInitializedAsync()
    {
        if (Settings.DefaultDeviceTemplate is Guid templateId)
        {
            try
            {
                var response = await Post<ListDeviceTemplatesResponse>("api/DeviceTemplate/List",
                    new ListDeviceTemplates { Count = 1, Filter = new GXDeviceTemplate { Id = templateId } }, _lifetime.Token);
                foreach (var template in response.Templates ?? [])
                {
                    _templates.RemoveAll(item => item.Id == template.Id);
                    _templates.Add(template);
                }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                ReportError(error, "Modules/DeviceImporter/Templates");
            }
        }
        if (Settings.ExistingDeviceGroup is Guid groupId)
        {
            try
            {
                if (!await CanViewGroupsAsync(_lifetime.Token))
                {
                    return;
                }
                var response = await Post<ListDeviceGroupsResponse>("api/DeviceGroup/List",
                    new ListDeviceGroups { Count = 1, Filter = new GXDeviceGroup { Id = groupId } }, _lifetime.Token);
                foreach (var group in response.DeviceGroups ?? [])
                {
                    _groups.RemoveAll(item => item.Id == group.Id);
                    _groups.Add(group);
                }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                ReportError(error, "Modules/DeviceImporter/Groups");
            }
        }
    }

    /// <summary>Formats the cached selected template while retaining an unresolved identifier.</summary>
    /// <param name="id">Template identifier or the empty selection.</param>
    /// <returns>The accessible template name, its unresolved identifier, or null.</returns>
    private string? FormatTemplate(Guid? id) => _templates.FirstOrDefault(item => item.Id == id)?.Name ?? id?.ToString();

    /// <summary>Formats group suggestions with their identifiers so equal names remain distinguishable.</summary>
    /// <param name="id">Group identifier or the empty selection.</param>
    /// <returns>The group name and identifier, its unresolved identifier, or null.</returns>
    private string? FormatGroup(Guid? id)
    {
        var group = _groups.FirstOrDefault(item => item.Id == id);
        return group == null ? id?.ToString() : $"{group.Name} ({group.Id})";
    }

    /// <summary>Keeps the empty and current choices in provider results so refresh never silently selects another item.</summary>
    /// <param name="matches">Accessible identifiers returned by the bounded search.</param>
    /// <param name="selected">Current selection, which can be outside the matching page.</param>
    /// <returns>At most twenty choices, starting with the empty selection and preserving the selected identifier.</returns>
    private static ItemsProviderResult<Guid?> SelectorItems(IEnumerable<Guid> matches, Guid? selected)
    {
        var items = new List<Guid?> { null };
        if (selected is Guid id && id != Guid.Empty)
        {
            items.Add(id);
        }
        items.AddRange(matches.Where(id => id != Guid.Empty && id != selected).Distinct()
            .Take(SelectorItemLimit - items.Count).Select(id => (Guid?)id));
        return new ItemsProviderResult<Guid?>(items, items.Count);
    }

    /// <summary>Checks the optional group policy before a selector sends an automatic API request.</summary>
    /// <param name="token">Cancels waiting for the current authenticated user.</param>
    /// <returns>True when the current user may view device groups.</returns>
    private async Task<bool> CanViewGroupsAsync(CancellationToken token)
    {
        var authentication = Services.GetService<AuthenticationStateProvider>();
        var authorization = Services.GetService<IAuthorizationService>();
        if (authentication == null || authorization == null)
        {
            return false;
        }
        var state = await authentication.GetAuthenticationStateAsync().WaitAsync(token);
        var result = await authorization.AuthorizeAsync(state.User, null, "devicegroup.view");
        token.ThrowIfCancellationRequested();
        return result.Succeeded;
    }

    /// <summary>Updates the selected template and discards plans made with the previous selection.</summary>
    /// <param name="id">Selected template identifier, or null when cleared.</param>
    private void DeviceTemplateChanged(Guid? id)
    {
        if (_importing || _loading)
        {
            return;
        }
        Settings.DefaultDeviceTemplate = id == Guid.Empty ? null : id;
        InvalidatePreview();
    }

    /// <summary>Updates the existing group while preserving new-group and preview invalidation rules.</summary>
    /// <param name="id">Selected group identifier, or null when cleared.</param>
    private void DeviceGroupChanged(Guid? id)
    {
        if (_importing || _loading)
        {
            return;
        }
        Settings.ExistingDeviceGroup = id == Guid.Empty ? null : id;
        ExistingGroupChanged();
    }

    /// <summary>Posts JSON, extracts HTTP problem details on failure, and deserializes a successful response.</summary>
    /// <typeparam name="T">The expected response type.</typeparam>
    /// <param name="url">The endpoint relative to the HTTP client's base address.</param>
    /// <param name="body">The request to serialize.</param>
    /// <param name="token">The request and response-read cancellation token.</param>
    /// <returns>The deserialized response.</returns>
    /// <exception cref="HttpRequestException">The response status indicates failure.</exception>
    /// <exception cref="JsonException">The successful response cannot be deserialized.</exception>
    /// <exception cref="Exception">The server returns an empty response.</exception>
    /// <exception cref="OperationCanceledException">The operation is cancelled.</exception>
    private Task<T> Post<T>(string url, object body, CancellationToken token)
        => Http.PostAsJson<T>(url, body, token);

    /// <summary>Retrieves one bounded set of accessible template suggestions using the selector's search text.</summary>
    /// <param name="request">Search text and cancellation supplied by the selector.</param>
    /// <returns>Matching template identifiers formatted through the metadata cache.</returns>
    private async ValueTask<ItemsProviderResult<Guid?>> GetTemplates(GXItemsProviderRequest request)
    {
        if (_importing || _lifetime.IsCancellationRequested)
        {
            return new ItemsProviderResult<Guid?>([], 0);
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken, _lifetime.Token);
        Notifications?.RemoveByKey("Modules/DeviceImporter/Templates");
        try
        {
            var response = await Post<ListDeviceTemplatesResponse>("api/DeviceTemplate/List", new ListDeviceTemplates
            {
                Count = SelectorItemLimit,
                Filter = string.IsNullOrWhiteSpace(request.Filter) ? null : new GXDeviceTemplate { Name = request.Filter }
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            var previous = CurrentInput();
            var templates = response.Templates?.ToArray() ?? [];
            foreach (var template in templates)
            {
                _templates.RemoveAll(item => item.Id == template.Id);
                _templates.Add(template);
            }
            if (previous != CurrentInput())
            {
                InvalidatePreview();
                await InvokeAsync(StateHasChanged);
            }
            return SelectorItems(templates.Select(item => item.Id), Settings.DefaultDeviceTemplate);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ReportError(error, "Modules/DeviceImporter/Templates");
        }
        return new ItemsProviderResult<Guid?>([], 0);
    }

    /// <summary>Retrieves one bounded set of accessible group suggestions, including groups created after an uncertain response.</summary>
    /// <param name="request">Search text and cancellation supplied by the selector.</param>
    /// <returns>Matching group identifiers formatted through the metadata cache.</returns>
    private async ValueTask<ItemsProviderResult<Guid?>> GetGroups(GXItemsProviderRequest request)
    {
        if (_importing || _lifetime.IsCancellationRequested)
        {
            return new ItemsProviderResult<Guid?>([], 0);
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken, _lifetime.Token);
        Notifications?.RemoveByKey("Modules/DeviceImporter/Groups");
        try
        {
            if (!await CanViewGroupsAsync(cancel.Token))
            {
                return SelectorItems([], Settings.ExistingDeviceGroup);
            }
            var response = await Post<ListDeviceGroupsResponse>("api/DeviceGroup/List", new ListDeviceGroups
            {
                Count = SelectorItemLimit,
                Filter = string.IsNullOrWhiteSpace(request.Filter) ? null : new GXDeviceGroup { Name = request.Filter }
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            var groups = response.DeviceGroups?.ToArray() ?? [];
            foreach (var group in groups)
            {
                _groups.RemoveAll(item => item.Id == group.Id);
                _groups.Add(group);
            }
            return SelectorItems(groups.Select(item => item.Id), Settings.ExistingDeviceGroup);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ReportError(error, "Modules/DeviceImporter/Groups");
        }
        return new ItemsProviderResult<Guid?>([], 0);
    }

    /// <summary>Discards an obsolete preview immediately when selection or dropping of a new input file starts.</summary>
    /// <param name="fileName">Selected file name supplied by the file selector.</param>
    private void ReadFileStarted(string fileName)
    {
        if (!_importing && !_loading && !_lifetime.IsCancellationRequested)
        {
            InvalidatePreview();
        }
    }

    /// <summary>Decodes file selector bytes with BOM detection and invalidates previous previews.</summary>
    /// <param name="file">File bytes and name, already limited to 10 MiB by the selector.</param>
    /// <returns>A task completing after the file or its error has been handled.</returns>
    private async Task ReadFile((byte[]? Value, string FileName) file)
    {
        if (_importing || _loading || _lifetime.IsCancellationRequested || file.Value == null)
        {
            return;
        }
        _loading = true;
        Notifications?.RemoveByKey("Modules/DeviceImporter/File");
        InvalidatePreview();
        try
        {
            using var reader = new StreamReader(new MemoryStream(file.Value, writable: false));
            Text = await reader.ReadToEndAsync(_lifetime.Token);
            InvalidatePreview();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ReportError(error, "Modules/DeviceImporter/File");
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Validates the complete input and obtains a server plan and token for each batch without writing devices or groups.</summary>
    /// <returns>A task completing when preview succeeds, fails, or is cancelled.</returns>
    private async Task Preview()
    {
        if (_importing || _loading)
        {
            return;
        }
        _importing = true;
        Notifications?.RemoveByKey(NotificationKey);
        using var progress = Progress.ProgressStart(Properties.Resources.CheckingImport);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(progress.CancellationToken, _lifetime.Token);
        _operation = cancel;
        try
        {
            await PreparePreviewAsync(cancel.Token);
            _status = Properties.Resources.PreviewReadyReviewTheDevicesAndConfirmImport;
            if (_tabs != null)
            {
                await _tabs.ActivatePage(1);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            _status = Properties.Resources.PreviewCancelledNoDevicesWereWritten;
        }
        catch (Exception error)
        {
            _status = Properties.Resources.PreviewFailedNoDevicesWereWritten;
            ReportError(error, NotificationKey);
        }
        finally
        {
            _operation = null;
            _importing = false;
        }
    }

    /// <summary>Checks every input batch and retains a complete unchanged plan for preview or direct confirmation.</summary>
    /// <param name="token">Cancels parsing and server checks before any group or job is created.</param>
    /// <returns>Completes once every batch has a server-issued preview token.</returns>
    /// <exception cref="ArgumentException">Input, settings or the selected template are invalid or change during checking.</exception>
    /// <exception cref="InvalidOperationException">The server returns an incomplete preview.</exception>
    /// <exception cref="HttpRequestException">The server rejects a batch check.</exception>
    /// <exception cref="OperationCanceledException">Checking is cancelled.</exception>
    private async Task PreparePreviewAsync(CancellationToken token)
    {
        InvalidatePreview();
        var input = CurrentInput();
        if (Settings.BatchSize is < 1 or > 1000)
        {
            throw new ArgumentException(Properties.Resources.BatchSizeMustBeBetween1And1000);
        }
        if (Settings.ExistingDeviceGroup != null && !string.IsNullOrWhiteSpace(Settings.BatchName))
        {
            throw new ArgumentException(Properties.Resources.SelectAnExistingGroupOrEnterANewGroupName);
        }
        var template = _templates.SingleOrDefault(t => t.Id == Settings.DefaultDeviceTemplate)
            ?? throw new ArgumentException(Properties.Resources.SelectADeviceTemplate);
        var devices = await DeviceImportParser.ParseAsync(Text, template, _serialNumber, _autoConnect, token);
        var rows = new List<DeviceImportPreviewRow>();
        var batches = new List<DeviceImportBatch>();
        foreach (var devicesInBatch in devices.Chunk(Settings.BatchSize))
        {
            token.ThrowIfCancellationRequested();
            var batch = new DeviceImportBatch { Devices = devicesInBatch, UpdateExistingDevices = _updateExisting };
            var response = await Post<DeviceImportPreview>("api/modules/Gurux.AMI.Device.Importer/preview", batch, token);
            if (string.IsNullOrWhiteSpace(response.PreviewToken) || response.Devices.Length != devicesInBatch.Length)
            {
                throw new InvalidOperationException(Properties.Resources.TheServerReturnedAnIncompletePreview);
            }
            batch.PreviewToken = response.PreviewToken;
            rows.AddRange(response.Devices);
            batches.Add(batch);
        }
        token.ThrowIfCancellationRequested();
        if (input != CurrentInput())
        {
            throw new ArgumentException(Properties.Resources.ImportSettingsChangedPreviewTheImportAgain);
        }
        _preview = rows;
        _previewDevices = devices;
        _batches = batches;
        _previewInput = input;
        ResetReport();
    }

    /// <summary>Gets whether retained batch checks match the complete current input.</summary>
    private bool HasCurrentPreview => _previewDevices != null && _previewInput == CurrentInput();

    /// <summary>Enables confirmation without requiring a separate preview while retaining conflict and uncertain-group guards.</summary>
    private bool CanConfirmImport => !_importing && !_loading && !_retryBlocked && !_groupCreationUncertain &&
        Settings.DefaultDeviceTemplate != null && !string.IsNullOrWhiteSpace(Text);

    /// <summary>Uses an existing group or creates and retains a new group, blocking blind retries after an uncertain result.</summary>
    /// <param name="token">The group creation cancellation token.</param>
    /// <returns>Group ID references for the import, or null when no batch group is requested.</returns>
    /// <exception cref="InvalidOperationException">Group creation has an uncertain outcome or the returned group ID is empty.</exception>
    /// <exception cref="ArgumentException">Import settings change after group creation.</exception>
    /// <exception cref="HttpRequestException">The host rejects group creation.</exception>
    /// <exception cref="OperationCanceledException">Group creation is cancelled.</exception>
    private async Task<GXDeviceGroup[]?> ResolveGroups(CancellationToken token)
    {
        if (Settings.ExistingDeviceGroup is Guid selected)
        {
            return [new GXDeviceGroup { Id = selected }];
        }
        if (string.IsNullOrWhiteSpace(Settings.BatchName))
        {
            return null;
        }
        if (_groupCreationUncertain)
        {
            throw new InvalidOperationException(Properties.Resources.GroupCreationMayHaveCompletedLoadAndSelectTheExisting);
        }
        token.ThrowIfCancellationRequested();
        var input = CurrentInput();
        _groupCreationUncertain = true;
        var added = await Post<AddDeviceGroupResponse>("api/DeviceGroup/Add",
            new AddDeviceGroup { DeviceGroups = [new GXDeviceGroup { Name = Settings.BatchName }] }, token);
        Guid groupId = added.Ids.Single();
        if (groupId == Guid.Empty)
        {
            throw new InvalidOperationException(Properties.Resources.TheServerReturnedAnInvalidGroupID);
        }
        bool inputChanged = input != CurrentInput() || _previewInput != input;
        _groups.Add(new GXDeviceGroup { Id = groupId, Name = input.Group });
        Settings.ExistingDeviceGroup = groupId;
        Settings.BatchName = null;
        _groupCreationUncertain = false;
        if (!inputChanged)
        {
            _previewInput = CurrentInput();
        }
        await SettingsChanged.InvokeAsync(Settings);
        if (inputChanged || _previewInput != CurrentInput())
        {
            throw new ArgumentException(Properties.Resources.ImportSettingsChangedAfterGroupCreationPreviewAgain);
        }
        return [new GXDeviceGroup { Id = groupId }];
    }

    /// <summary>Checks unchanged input when needed, submits every batch once and releases the view after durable server acceptance.</summary>
    /// <returns>Completes after acceptance or a reported submission failure.</returns>
    /// <remarks>An uncertain response retains the original job identifier and group selection for an identical retry.</remarks>
    private async Task Import()
    {
        if (_importing || _loading)
        {
            return;
        }
        _importing = true;
        Notifications?.RemoveByKey(NotificationKey);
        using var progress = (ImportProgress ?? Progress).ProgressStart(JobText("BackgroundImportSubmitting"));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(progress.CancellationToken, _lifetime.Token);
        _operation = cancel;
        bool submissionAttempted = _hasAttemptedImport;
        try
        {
            if (_retryBlocked)
            {
                throw new ArgumentException(Properties.Resources.PreviewTheUnchangedImportBeforeConfirming);
            }
            if (_jobRequest != null && !HasCurrentPreview)
            {
                throw new InvalidOperationException(JobText("BackgroundImportRetryChanged"));
            }
            if (_groupCreationUncertain)
            {
                throw new InvalidOperationException(Properties.Resources.GroupCreationMayHaveCompletedLoadAndSelectTheExisting);
            }
            if (!HasCurrentPreview)
            {
                _status = Properties.Resources.CheckingImport;
                using var checking = Progress.ProgressStart(Properties.Resources.CheckingImport);
                using var registration = checking.CancellationToken.Register(cancel.Cancel);
                await PreparePreviewAsync(cancel.Token);
            }
            await SettingsChanged.InvokeAsync(Settings);
            if (_previewInput != CurrentInput())
            {
                throw new ArgumentException(Properties.Resources.ImportSettingsChangedPreviewAgain);
            }
            _status = JobText("BackgroundImportSubmitting");
            cancel.Token.ThrowIfCancellationRequested();
            if (_jobRequest == null)
            {
                var groups = await ResolveGroups(cancel.Token);
                foreach (var batch in _batches)
                {
                    batch.Groups = groups;
                }
                _jobRequest = new DeviceImportJobRequest { JobId = Guid.NewGuid(), Batches = _batches.ToArray() };
            }
            cancel.Token.ThrowIfCancellationRequested();
            _hasAttemptedImport = submissionAttempted = true;
            var job = await Post<DeviceImportJob>(JobUrl + "start", _jobRequest, cancel.Token);
            _jobs.RemoveAll(item => item.JobId == job.JobId);
            _jobs.Insert(0, job);
            InvalidatePreview();
            _report.Clear();
            _status = string.Format(System.Globalization.CultureInfo.CurrentCulture, JobText("BackgroundImportAccepted"), job.JobId);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            _status = JobText(submissionAttempted ? "BackgroundImportSubmissionUncertain" : "BackgroundImportSubmissionCancelled");
        }
        catch (Exception error)
        {
            if (error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Conflict })
            {
                _retryBlocked = true;
            }
            _status = JobText(submissionAttempted ? "BackgroundImportSubmissionUncertain" : "BackgroundImportNotSubmitted");
            ReportError(error, NotificationKey);
        }
        finally
        {
            if (_groupCreationUncertain)
            {
                _status = Properties.Resources.GroupCreationMayHaveCompletedLoadAndSelectAnExisting;
            }
            _operation = null;
            _importing = false;
        }
    }

    /// <summary>Requests cancellation of the active preview or import.</summary>
    private void Cancel() => _operation?.Cancel();

    /// <summary>Cancels active operations and releases the component lifetime token source without rolling back saved data.</summary>
    public void Dispose()
    {
        _lifetime.Cancel();
        _operation?.Cancel();
        _lifetime.Dispose();
    }
}
