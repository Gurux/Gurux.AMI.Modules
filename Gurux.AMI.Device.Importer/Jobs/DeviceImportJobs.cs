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

using Gurux.AMI.Device.Importer.Import;
using Gurux.AMI.Device.Importer.Jobs;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Gurux.DLMS.AMI.Services;
using Gurux.DLMS.AMI.Shared.DTOs.Module;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
namespace Gurux.AMI.Device.Importer;

/// <summary>Persists and executes owner-authorized imports without depending on an HTTP request lifetime.</summary>
/// <remarks>Queue metadata uses a reserved server owner so startup can discover every account's jobs. Every public read and mutation verifies the actual owner stored in that metadata.</remarks>
public sealed class DeviceImportJobs
{

    /// <summary>Identifies importer-owned host storage.</summary>
    private const string ModuleId = "Gurux.AMI.Device.Importer";

    /// <summary>Separates durable jobs from interactive preview operations.</summary>
    private const string JobKind = "import-job";

    /// <summary>Separates secret-free device outcomes from job progress.</summary>
    private const string ReportKind = "import-job-report";

    /// <summary>Enables cross-owner discovery only inside trusted server code.</summary>
    private const string QueueOwner = "$device-import-queue";

    /// <summary>Bounds each encrypted property below the host's one-MiB JSON limit even with escaping.</summary>
    private const int ChunkCharacters = 128 * 1024;

    /// <summary>Supplies independent host scopes and current-user execution.</summary>
    private readonly IServiceProvider _host;

    /// <summary>Supplies instants for claim recovery and execution deadlines.</summary>
    private readonly TimeProvider _clock;

    /// <summary>Creates a queue backed by the existing host transaction and encrypted property services.</summary>
    /// <param name="host">Host service provider whose lifetime covers this operation.</param>
    /// <param name="clock">Optional deterministic clock for lease recovery checks.</param>
    public DeviceImportJobs(IServiceProvider host, TimeProvider? clock = null)
    {
        _host = host;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Durably accepts unchanged confirmed batches before the caller receives an acknowledgement.</summary>
    /// <param name="user">Authenticated initiating principal.</param>
    /// <param name="request">Stable client identifier and confirmed ordered batches.</param>
    /// <param name="token">Cancels acceptance before its transaction commits.</param>
    /// <returns>The accepted job or the existing outcome of an identical submission.</returns>
    /// <exception cref="ArgumentException">The job exceeds the bounded input limits.</exception>
    /// <exception cref="UnauthorizedAccessException">Ownership or current device policies deny access.</exception>
    /// <exception cref="DeviceImportConflictException">The job identifier or preview belongs to different input.</exception>
    public async Task<DeviceImportJob> EnqueueAsync(ClaimsPrincipal user, DeviceImportJobRequest request, CancellationToken token)
    {
        string owner = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub")
            ?? throw new UnauthorizedAccessException(Text("AnAuthenticatedUserIdentifierIsRequired"));
        if (request.JobId == Guid.Empty || request.Batches is not { Length: >= 1 and <= 100 }
            || request.Batches.Any(batch => batch == null) || request.Batches.Sum(batch => (long)(batch.Devices?.Length ?? 0)) > 10000)
        {
            throw new ArgumentException(Text("BackgroundImportLimits"));
        }
        foreach (var batch in request.Batches)
        {
            DeviceImportWriter.Validate(batch);
            await GXDeviceImporterServices.AuthorizeAsync(_host, user, batch, token);
        }
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(request, JsonSerializerOptions.Web);
        if (bytes.Length > DeviceImportLimits.MaxRequestBytes)
        {
            throw new ArgumentException(Text("ImportRequestTooLarge"));
        }
        string fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
        string payload = System.Text.Encoding.UTF8.GetString(bytes);
        var storage = _host.GetRequiredService<IGXAmiModuleStorage>();
        await storage.InitializeAsync(token);
        return await Atomic.RunAsync(async (local, ct) =>
        {
            var store = local.GetRequiredService<IGXAmiModuleStorage>();
            var previous = await ReadAsync(store, request.JobId, ct);
            if (previous != null)
            {
                RequireOwner(Decode(previous), owner);
                if (previous.Fingerprint != fingerprint)
                {
                    throw new DeviceImportConflictException(Text("BackgroundImportChanged"));
                }
                return Decode(previous).Status;
            }
            int active = 0;
            await foreach (var item in EnumerateAsync(store, ct))
            {
                var existing = Decode(item);
                if (existing.Owner == owner && !Terminal(existing.Status.State))
                {
                    active++;
                }
            }
            if (active >= 20)
            {
                throw new ArgumentException(Text("BackgroundImportQueueFull"));
            }
            var now = _clock.GetUtcNow();
            var job = new DeviceImportJobRecord
            {
                Owner = owner, BatchCount = request.Batches.Length, Deadline = now.AddDays(7),
                Status = new DeviceImportJob { JobId = request.JobId, Created = now, Updated = now, Total = request.Batches.Sum(batch => batch.Devices.Length) }
            };
            var sessions = new DeviceImportSessions(store, local.GetRequiredService<IGXAmiAtomicOperation>(), _clock);
            for (int index = 0; index != request.Batches.Length; ++index)
            {
                var rows = await sessions.AcceptJobAsync(owner, request.Batches[index], job.Deadline, ct);
                await store.SaveOperationAsync(new GXModuleOperation
                {
                    ModuleId = ModuleId, Kind = ReportKind, OperationId = ReportId(request.JobId, index), OwnerId = owner,
                    Fingerprint = fingerprint, State = "Pending", Data = JsonSerializer.Serialize(rows), Created = now, Expires = job.Deadline.AddDays(7)
                }, ct);
            }
            for (int offset = 0; offset < payload.Length; offset += ChunkCharacters)
            {
                await store.SavePropertyAsync(new GXModuleProperty
                {
                    Module = new GXModule(ModuleId), Name = PayloadPrefix(request.JobId) + job.Parts.ToString("D3", System.Globalization.CultureInfo.InvariantCulture),
                    Value = JsonSerializer.Serialize(payload.Substring(offset, Math.Min(ChunkCharacters, payload.Length - offset)))
                }, ct);
                job.Parts++;
            }
            var operation = new GXModuleOperation
            {
                ModuleId = ModuleId, Kind = JobKind, OperationId = request.JobId.ToString("N"), OwnerId = QueueOwner,
                Fingerprint = fingerprint, State = job.Status.State, Created = now
            };
            await SaveAsync(store, operation, job, ct);
            return job.Status;
        }, token);
    }

    /// <summary>Reads one owned job and its secret-free batch outcomes.</summary>
    /// <param name="owner">Authenticated caller identifier, never supplied by the request body.</param>
    /// <param name="id">Accepted job identifier.</param>
    /// <param name="token">Cancels the status query.</param>
    /// <returns>Consistent committed progress and report rows.</returns>
    /// <exception cref="UnauthorizedAccessException">The caller does not own the job.</exception>
    /// <exception cref="KeyNotFoundException">The job is absent or its report retention elapsed.</exception>
    public Task<DeviceImportJob> GetAsync(string owner, Guid id, CancellationToken token)
        => InitializedAsync(async (local, ct) =>
        {
            var storage = local.GetRequiredService<IGXAmiModuleStorage>();
            var operation = await ReadAsync(storage, id, ct) ?? throw new KeyNotFoundException(Text("BackgroundImportMissing"));
            var job = Decode(operation);
            RequireOwner(job, owner);
            var rows = new List<DeviceImportReportRow>();
            for (int index = 0; index < job.BatchCount; ++index)
            {
                var report = await storage.ReadOperationAsync(ModuleId, ReportKind, ReportId(id, index), owner, ct);
                if (report != null)
                {
                    rows.AddRange(JsonSerializer.Deserialize<DeviceImportReportRow[]>(report.Data) ?? []);
                }
            }
            job.Status.Rows = rows.ToArray();
            return job.Status;
        }, token);

    /// <summary>Lists at most fifty recent jobs belonging to the authenticated caller.</summary>
    /// <param name="owner">Authenticated caller identifier.</param>
    /// <param name="token">Cancels queue discovery.</param>
    /// <returns>Owned progress summaries without input or report rows.</returns>
    public async Task<DeviceImportJob[]> ListAsync(string owner, CancellationToken token)
    {
        var storage = _host.GetRequiredService<IGXAmiModuleStorage>();
        await storage.InitializeAsync(token);
        var result = new List<DeviceImportJob>();
        await foreach (var operation in EnumerateAsync(storage, token))
        {
            var job = Decode(operation);
            if (job.Owner == owner)
            {
                result.Add(job.Status);
                if (result.Count == 50)
                {
                    break;
                }
            }
        }
        return result.ToArray();
    }

    /// <summary>Persists cancellation and removes encrypted input, retaining committed device outcomes.</summary>
    /// <param name="owner">Authenticated caller identifier.</param>
    /// <param name="id">Owned job to cancel.</param>
    /// <param name="token">Cancels the cancellation transaction.</param>
    /// <returns>The persisted terminal or already completed status.</returns>
    /// <exception cref="UnauthorizedAccessException">The caller does not own the job.</exception>
    /// <exception cref="KeyNotFoundException">The job no longer exists.</exception>
    public Task<DeviceImportJob> CancelAsync(string owner, Guid id, CancellationToken token)
        => InitializedAsync(async (local, ct) =>
        {
            var storage = local.GetRequiredService<IGXAmiModuleStorage>();
            var operation = await ReadAsync(storage, id, ct) ?? throw new KeyNotFoundException(Text("BackgroundImportMissing"));
            var job = Decode(operation);
            RequireOwner(job, owner);
            if (!Terminal(job.Status.State))
            {
                job.Status.State = "Cancelled";
                await FinishAsync(storage, operation, job, ct);
            }
            return job.Status;
        }, token);

    /// <summary>Claims and executes at most one batch, recovering an abandoned claim after its lease expires.</summary>
    /// <param name="token">Cancels module-owned execution on shutdown without marking the job failed.</param>
    /// <returns>Whether a job was claimed, expired or otherwise processed.</returns>
    public async Task<bool> ProcessNextAsync(CancellationToken token)
    {
        var storage = _host.GetRequiredService<IGXAmiModuleStorage>();
        await storage.InitializeAsync(token);
        await foreach (var candidate in EnumerateAsync(storage, token))
        {
            var snapshot = Decode(candidate);
            if (Terminal(snapshot.Status.State) || snapshot.LeaseUntil > _clock.GetUtcNow())
            {
                continue;
            }
            string lease = Guid.NewGuid().ToString("N");
            var claimed = await Atomic.RunAsync(async (local, ct) =>
            {
                var store = local.GetRequiredService<IGXAmiModuleStorage>();
                var operation = await ReadAsync(store, snapshot.Status.JobId, ct);
                if (operation == null)
                {
                    return false;
                }
                var job = Decode(operation);
                if (Terminal(job.Status.State) || job.LeaseUntil > _clock.GetUtcNow())
                {
                    return false;
                }
                if (job.Deadline <= _clock.GetUtcNow())
                {
                    job.Status.State = "Failed";
                    job.Status.ErrorKey = "BackgroundImportExpired";
                    await FinishAsync(store, operation, job, ct);
                    return false;
                }
                job.Lease = lease;
                job.LeaseUntil = _clock.GetUtcNow().AddMinutes(5);
                job.Status.State = "Running";
                await SaveAsync(store, operation, job, ct);
                return true;
            }, token);
            if (!claimed)
            {
                continue;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                bool ran = await _host.GetRequiredService<IGXAmiUserExecutionScope>().RunAsync(snapshot.Owner,
                    (local, principal) => ExecuteBatchAsync(local, principal, snapshot.Status.JobId, lease, timeout.Token), timeout.Token);
                if (!ran)
                {
                    throw new UnauthorizedAccessException();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                _host.GetService<ILogger<DeviceImportJobs>>()?.LogError(error, "Device import job {JobId} failed.", snapshot.Status.JobId);
                await FailAsync(snapshot.Status.JobId, lease,
                    error is UnauthorizedAccessException ? "BackgroundImportAccessDenied" : "BackgroundImportFailed", token);
            }
            return true;
        }
        return false;
    }

    /// <summary>Initializes storage before opening a status or cancellation transaction.</summary>
    /// <typeparam name="T">The response contract.</typeparam>
    /// <param name="action">Action using the enlisted host scope.</param>
    /// <param name="token">Cancels initialization and the transaction.</param>
    /// <returns>The committed action result.</returns>
    private async Task<T> InitializedAsync<T>(Func<IServiceProvider, CancellationToken, Task<T>> action, CancellationToken token)
    {
        await _host.GetRequiredService<IGXAmiModuleStorage>().InitializeAsync(token);
        return await Atomic.RunAsync(action, token);
    }

    /// <summary>Gets the transaction service for this host scope.</summary>
    private IGXAmiAtomicOperation Atomic => _host.GetRequiredService<IGXAmiAtomicOperation>();

    /// <summary>Commits device writes, their report and the next-batch checkpoint together.</summary>
    /// <param name="services">Fresh current-user host scope.</param>
    /// <param name="user">Current principal loaded by the host.</param>
    /// <param name="id">Claimed job identifier.</param>
    /// <param name="lease">Expected worker fencing token.</param>
    /// <param name="token">Cancels the bounded batch before commit.</param>
    /// <returns>Completes after the atomic batch commits or the claim is no longer owned.</returns>
    private Task<bool> ExecuteBatchAsync(IServiceProvider services, ClaimsPrincipal user, Guid id, string lease, CancellationToken token)
        => services.GetRequiredService<IGXAmiAtomicOperation>().RunAsync(new GXAmiAtomicOperationOptions
        {
            NotificationSource = ModuleId, NotificationTypes = ["device.add", "device.edit"]
        }, async (local, ct) =>
        {
            var storage = local.GetRequiredService<IGXAmiModuleStorage>();
            var operation = await ReadAsync(storage, id, ct) ?? throw new InvalidOperationException();
            var job = Decode(operation);
            if (job.Lease != lease || job.Status.State != "Running")
            {
                return false;
            }
            if (job.Deadline <= _clock.GetUtcNow())
            {
                throw new DeviceImportConflictException(Text("BackgroundImportExpired"));
            }
            var parts = await storage.ReadPropertiesAsync(ModuleId, PayloadPrefix(id), ct);
            if (parts.Count != job.Parts)
            {
                throw new InvalidOperationException(Text("BackgroundImportFailed"));
            }
            string payload = string.Concat(parts.OrderBy(part => part.Name, StringComparer.Ordinal)
                .Select(part => JsonSerializer.Deserialize<string>(part.Value!)!));
            if (Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload))) != operation.Fingerprint)
            {
                throw new InvalidOperationException(Text("BackgroundImportFailed"));
            }
            var request = JsonSerializer.Deserialize<DeviceImportJobRequest>(payload, JsonSerializerOptions.Web)!;
            var batch = request.Batches[job.NextBatch];
            var sessions = new DeviceImportSessions(storage, local.GetRequiredService<IGXAmiAtomicOperation>(), _clock);
            var ids = (await GXDeviceImporterServices.ExecuteAsync(local, sessions, batch, user, job.Owner, ct, storageInitialized: true)).ToArray();
            var report = await storage.ReadOperationAsync(ModuleId, ReportKind, ReportId(id, job.NextBatch), job.Owner, ct)
                ?? throw new InvalidOperationException();
            var rows = JsonSerializer.Deserialize<DeviceImportReportRow[]>(report.Data)!;
            for (int index = 0; index != rows.Length; ++index)
            {
                rows[index].Id = ids[index];
                rows[index].Status = DeviceImportReportStatus.Confirmed;
            }
            report.Data = JsonSerializer.Serialize(rows);
            report.State = "Completed";
            await storage.SaveOperationAsync(report, ct);
            job.NextBatch++;
            job.Status.Confirmed += ids.Length;
            job.Lease = null;
            job.LeaseUntil = default;
            job.Status.State = job.NextBatch == job.BatchCount ? "Completed" : "Queued";
            if (Terminal(job.Status.State))
            {
                await FinishAsync(storage, operation, job, ct);
            }
            else
            {
                await SaveAsync(storage, operation, job, ct);
            }
            return true;
        }, token);

    /// <summary>Marks a still-owned failed claim without overwriting another worker or a cancellation.</summary>
    /// <param name="id">Attempted job.</param>
    /// <param name="lease">Expected claim token.</param>
    /// <param name="errorKey">Nonsecret localized failure category.</param>
    /// <param name="token">Cancels failure persistence during shutdown.</param>
    /// <returns>Completes after failure is recorded or ownership has changed.</returns>
    private Task<bool> FailAsync(Guid id, string lease, string errorKey, CancellationToken token)
        => Atomic.RunAsync(async (local, ct) =>
        {
            var storage = local.GetRequiredService<IGXAmiModuleStorage>();
            var operation = await ReadAsync(storage, id, ct);
            if (operation != null)
            {
                var job = Decode(operation);
                if (job.Lease == lease && job.Status.State == "Running")
                {
                    job.Status.State = "Failed";
                    job.Status.ErrorKey = errorKey;
                    await FinishAsync(storage, operation, job, ct);
                }
            }
            return true;
        }, token);

    /// <summary>Overwrites encrypted input before retaining a terminal secret-free report.</summary>
    /// <param name="storage">Enlisted host storage.</param>
    /// <param name="operation">Current queue operation and concurrency stamp.</param>
    /// <param name="job">Terminal progress.</param>
    /// <param name="token">Cancels cleanup before commit.</param>
    /// <returns>Completes after cleanup and terminal metadata are provisionally saved.</returns>
    private async Task FinishAsync(IGXAmiModuleStorage storage, GXModuleOperation operation, DeviceImportJobRecord job, CancellationToken token)
    {
        foreach (var part in await storage.ReadPropertiesAsync(ModuleId, PayloadPrefix(job.Status.JobId), token))
        {
            part.Value = "null";
            part.Removed = _clock.GetUtcNow();
            await storage.SavePropertyAsync(part, token);
        }
        job.Lease = null;
        job.LeaseUntil = default;
        operation.Expires = _clock.GetUtcNow().AddDays(7);
        await SaveAsync(storage, operation, job, token);
    }

    /// <summary>Stores progress with host optimistic concurrency fencing.</summary>
    /// <param name="storage">Enlisted host storage.</param>
    /// <param name="operation">Expected queue operation revision.</param>
    /// <param name="job">Nonsecret metadata to persist.</param>
    /// <param name="token">Cancels persistence.</param>
    /// <returns>Completes before the caller commits its transaction.</returns>
    private Task SaveAsync(IGXAmiModuleStorage storage, GXModuleOperation operation, DeviceImportJobRecord job, CancellationToken token)
    {
        job.Status.Updated = _clock.GetUtcNow();
        operation.Data = JsonSerializer.Serialize(job);
        operation.State = job.Status.State;
        return storage.SaveOperationAsync(operation, token);
    }

    /// <summary>Enumerates the server-owned queue in bounded storage pages.</summary>
    /// <param name="storage">Trusted host storage.</param>
    /// <param name="token">Cancels discovery.</param>
    /// <returns>Persisted jobs from all initiating accounts.</returns>
    private static async IAsyncEnumerable<GXModuleOperation> EnumerateAsync(IGXAmiModuleStorage storage,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        for (int offset = 0; ; offset += 200)
        {
            var page = await storage.ListOperationsAsync(ModuleId, JobKind, QueueOwner, offset, 200, token);
            foreach (var operation in page)
            {
                yield return operation;
            }
            if (page.Count < 200)
            {
                yield break;
            }
        }
    }

    /// <summary>Reads queue metadata under the server-only storage owner.</summary>
    /// <param name="storage">Trusted host storage.</param>
    /// <param name="id">Job identifier.</param>
    /// <param name="token">Cancels storage access.</param>
    /// <returns>The operation, or null after retention elapsed.</returns>
    private static Task<GXModuleOperation?> ReadAsync(IGXAmiModuleStorage storage, Guid id, CancellationToken token)
        => storage.ReadOperationAsync(ModuleId, JobKind, id.ToString("N"), QueueOwner, token);

    /// <summary>Deserializes versioned server-owned metadata.</summary>
    /// <param name="operation">Trusted queue operation.</param>
    /// <returns>Its supported durable job record.</returns>
    private static DeviceImportJobRecord Decode(GXModuleOperation operation)
        => operation.SchemaVersion == 1 ? JsonSerializer.Deserialize<DeviceImportJobRecord>(operation.Data)!
            : throw new InvalidOperationException(Text("BackgroundImportFailed"));

    /// <summary>Checks actual ownership before exposing or changing a queue record.</summary>
    /// <param name="job">Record with the persisted initiating account.</param>
    /// <param name="owner">Authenticated caller identifier.</param>
    /// <exception cref="UnauthorizedAccessException">The account does not own the job.</exception>
    private static void RequireOwner(DeviceImportJobRecord job, string owner)
    {
        if (string.IsNullOrWhiteSpace(owner) || job.Owner != owner)
        {
            throw new UnauthorizedAccessException(Text("BackgroundImportAccessDenied"));
        }
    }

    /// <summary>Tests whether a state can no longer execute batches.</summary>
    /// <param name="state">Persisted queue state.</param>
    /// <returns>Whether the job is completed, cancelled or failed.</returns>
    private static bool Terminal(string state) => state is "Completed" or "Cancelled" or "Failed";

    /// <summary>Builds a reserved encrypted property prefix shorter than the host name limit.</summary>
    /// <param name="id">Job identifier.</param>
    /// <returns>The namespace shared by this job's input chunks.</returns>
    private static string PayloadPrefix(Guid id) => "$data.import." + id.ToString("N") + ".";

    /// <summary>Builds a deterministic per-job batch receipt identifier.</summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="index">Zero-based batch number.</param>
    /// <returns>A unique operation identifier within the report kind.</returns>
    private static string ReportId(Guid id, int index) => id.ToString("N") + "-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Loads a localized message without exposing internal exceptions.</summary>
    /// <param name="key">Existing importer resource key.</param>
    /// <returns>The localized text.</returns>
    private static string Text(string key) => Properties.Resources.ResourceManager.GetString(key) ?? Properties.Resources.DeviceImportFailed;
}
