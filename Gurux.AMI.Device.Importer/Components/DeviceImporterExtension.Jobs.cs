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
namespace Gurux.AMI.Device.Importer;

/// <summary>Tracks durable server jobs independently of the view that accepted them.</summary>
public partial class DeviceImporterExtension
{

    /// <summary>Identifies the module-owned durable job endpoints.</summary>
    private const string JobUrl = "api/modules/Gurux.AMI.Device.Importer/jobs/";

    /// <summary>Retains the exact accepted input identifier and groups after an uncertain HTTP response.</summary>
    private DeviceImportJobRequest? _jobRequest;

    /// <summary>Contains recent owner-authorized server job summaries.</summary>
    private List<DeviceImportJob> _jobs = [];

    /// <summary>Tracks the lifetime-owned polling operation so failures are always observed.</summary>
    private Task? _jobMonitor;

    /// <summary>Indicates that a manual refresh or cancellation is in progress.</summary>
    private bool _refreshingJobs;

    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await RefreshJobs();
            _jobMonitor = MonitorJobsAsync();
        }
    }

    /// <summary>Refreshes persisted jobs without cancelling their server execution.</summary>
    /// <returns>Completes after updating summaries or reporting a request failure.</returns>
    private async Task RefreshJobs()
    {
        if (_refreshingJobs || _lifetime.IsCancellationRequested)
        {
            return;
        }
        _refreshingJobs = true;
        try
        {
            _jobs = (await Post<DeviceImportJob[]>(JobUrl + "list", new { }, _lifetime.Token)).ToList();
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
            _refreshingJobs = false;
            if (!_lifetime.IsCancellationRequested)
            {
                await InvokeAsync(StateHasChanged);
            }
        }
    }

    /// <summary>Polls only while retained jobs remain active; disposing the view stops observation only.</summary>
    /// <returns>Completes when the view is disposed.</returns>
    private async Task MonitorJobsAsync()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), _lifetime.Token);
                if (_jobs.Any(job => JobActive(job)))
                {
                    await RefreshJobs();
                }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!_lifetime.IsCancellationRequested)
            {
                ReportError(error, NotificationKey);
            }
        }
    }

    /// <summary>Persists an explicit cancellation rather than aborting an HTTP request.</summary>
    /// <param name="job">The caller's selected job.</param>
    /// <returns>Completes after cancellation and a summary refresh.</returns>
    private async Task CancelJob(DeviceImportJob job)
    {
        try
        {
            await Post<DeviceImportJob>(JobUrl + "cancel", new { job.JobId }, _lifetime.Token);
            await RefreshJobs();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ReportError(error, NotificationKey);
        }
    }

    /// <summary>Downloads committed server outcomes, including partial results after cancellation or failure.</summary>
    /// <param name="job">The owned job whose current report is requested.</param>
    /// <returns>Completes after the CSV download is initiated or an error is reported.</returns>
    private async Task DownloadJobReport(DeviceImportJob job)
    {
        try
        {
            var status = await Post<DeviceImportJob>(JobUrl + "status", new { job.JobId }, _lifetime.Token);
            await DownloadAsync("device-import-" + job.JobId.ToString("N") + ".csv", DeviceImportReport.ToCsv(status.Rows));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ReportError(error, NotificationKey);
        }
    }

    /// <summary>Formats localizable persisted progress using the current culture.</summary>
    /// <param name="job">The persisted server summary.</param>
    /// <returns>Localized state and committed device counts.</returns>
    private static string JobStatus(DeviceImportJob job)
        => string.Format(CultureInfo.CurrentCulture, JobText("BackgroundImportProgress"), JobText("BackgroundImportState" + job.State), job.Confirmed, job.Total);

    /// <summary>Checks whether a job can still execute another batch.</summary>
    /// <param name="job">The persisted job summary.</param>
    /// <returns>Whether queued or running work remains.</returns>
    private static bool JobActive(DeviceImportJob job) => job.State is "Queued" or "Running";

    /// <summary>Resolves module-owned job resources.</summary>
    /// <param name="key">Resource key persisted by trusted importer code.</param>
    /// <returns>The localized text.</returns>
    private static string JobText(string key) => Properties.Resources.ResourceManager.GetString(key) ?? Properties.Resources.DeviceImportFailed;
}
