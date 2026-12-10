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

using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Gurux.AMI.Device.Importer;

/// <summary>Provides secret-free report downloads and portable recovery for the importer view.</summary>
public partial class DeviceImporterExtension
{

    /// <summary>Stores outcome rows independently of previews so completion does not discard the report.</summary>
    private List<DeviceImportReportRow> _report = [];

    /// <summary>Gets or sets browser interoperability used by the Client's existing file download helper.</summary>
    [Inject]
    private IJSRuntime JSRuntime { get; set; } = default!;

    /// <summary>Gets whether current preview tokens can be saved without an uncertain or newly requested group.</summary>
    private bool CanSaveCheckpoint => _batches.Count > 0 && _previewInput == CurrentInput() &&
        !_groupCreationUncertain && string.IsNullOrWhiteSpace(Settings.BatchName);

    /// <summary>Initializes pending outcomes from the current preview, retaining no device settings.</summary>
    private void ResetReport()
    {
        _report = _preview.Select(row => new DeviceImportReportRow
        {
            Name = row.Name, Id = row.Id, Update = row.Update
        }).ToList();
    }

    /// <summary>Downloads the current pending, confirmed, and uncertain device outcomes.</summary>
    /// <returns>A task completing after the browser receives the CSV report or an error is reported.</returns>
    private async Task DownloadReport()
    {
        try
        {
            await DownloadAsync("device-import-report.csv", DeviceImportReport.ToCsv(_report));
        }
        catch (Exception error)
        {
            ReportError(error, NotificationKey);
        }
    }

    /// <summary>Downloads original tokens and hashes so the user can supply the original device input after a restart.</summary>
    /// <returns>A task completing after checkpoint download or a reported error.</returns>
    private async Task DownloadCheckpoint()
    {
        try
        {
            if (!CanSaveCheckpoint)
            {
                throw new ArgumentException(Properties.Resources.CheckpointRequiresExistingGroup);
            }
            var checkpoint = DeviceImportRecovery.Capture(_batches, _preview, Settings, _serialNumber, _autoConnect, _updateExisting);
            string content = JsonSerializer.Serialize(checkpoint, JsonSerializerOptions.Web);
            if (Encoding.UTF8.GetByteCount(content) > 10 * 1024 * 1024)
            {
                throw new ArgumentException(Properties.Resources.CheckpointTooLarge);
            }
            await DownloadAsync("device-import-checkpoint.json", content);
        }
        catch (Exception error)
        {
            ReportError(error, NotificationKey);
        }
    }

    /// <summary>Uses Client's existing Blob downloader instead of building a large browser data URL.</summary>
    /// <param name="fileName">The fixed report or checkpoint filename.</param>
    /// <param name="content">Secret-free UTF-8 file content.</param>
    /// <returns>A task completing after the browser download is initiated.</returns>
    private async Task DownloadAsync(string fileName, string content)
    {
        await using var module = await JSRuntime.InvokeAsync<IJSObjectReference>("import", "./download.js");
        await module.InvokeVoidAsync("loadFile", fileName, Encoding.UTF8.GetBytes(content));
    }

    /// <summary>Restores tokens only after reparsing the original input and verifying all checkpoint fingerprints.</summary>
    /// <param name="file">Checkpoint bytes and name, already limited to 10 MiB by the selector.</param>
    /// <returns>A task completing after restoration or a reported error.</returns>
    /// <remarks>Every restored batch is retried against the host; saved client metadata never skips or confirms writes.</remarks>
    private async Task RestoreCheckpoint((byte[]? Value, string FileName) file)
    {
        if (_importing || _loading || _lifetime.IsCancellationRequested || file.Value == null)
        {
            return;
        }
        _loading = true;
        try
        {
            await using var stream = new MemoryStream(file.Value, writable: false);
            var checkpoint = await JsonSerializer.DeserializeAsync<DeviceImportCheckpoint>(stream, JsonSerializerOptions.Web, _lifetime.Token)
                ?? throw new ArgumentException(Properties.Resources.InvalidCheckpoint);
            var template = _templates.SingleOrDefault(value => value.Id == checkpoint.Settings?.DefaultDeviceTemplate)
                ?? throw new ArgumentException(Properties.Resources.SelectADeviceTemplate);
            var devices = await DeviceImportParser.ParseAsync(Text, template, checkpoint.SerialNumber, checkpoint.AutoConnect, _lifetime.Token);
            var batches = DeviceImportRecovery.Restore(checkpoint, devices);
            Settings.DefaultDeviceTemplate = checkpoint.Settings.DefaultDeviceTemplate;
            Settings.BatchSize = checkpoint.Settings.BatchSize;
            Settings.BatchName = null;
            Settings.ExistingDeviceGroup = checkpoint.Settings.ExistingDeviceGroup;
            _serialNumber = checkpoint.SerialNumber;
            _autoConnect = checkpoint.AutoConnect;
            _updateExisting = checkpoint.UpdateExisting;
            var input = CurrentInput();
            await SettingsChanged.InvokeAsync(Settings);
            if (input != CurrentInput())
            {
                throw new ArgumentException(Properties.Resources.ImportSettingsChangedPreviewAgain);
            }
            InvalidatePreview();
            _batches = batches.ToList();
            _preview = checkpoint.Batches.SelectMany(batch => batch.Rows).ToList();
            _previewDevices = devices;
            _previewInput = input;
            _hasAttemptedImport = true;
            _groupCreationUncertain = false;
            ResetReport();
            _status = Properties.Resources.CheckpointLoaded;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ReportError(error, NotificationKey);
        }
        finally
        {
            _loading = false;
        }
    }
}
