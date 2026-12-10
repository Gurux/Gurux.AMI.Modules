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

using Gurux.DLMS.AMI.Shared.DTOs.Device;

namespace Gurux.AMI.Device.Importer;

/// <summary>Captures and validates portable checkpoints without treating client metadata as proof of a write.</summary>
public static class DeviceImportRecovery
{

    /// <summary>Captures original tokens and hashes for input that the user can supply again after a restart.</summary>
    /// <param name="batches">Original preview batches retained by the view.</param>
    /// <param name="rows">Proposed actions in input order.</param>
    /// <param name="settings">The current template, batch size, and existing group selection.</param>
    /// <param name="serialNumber">Whether rows include serial numbers.</param>
    /// <param name="autoConnect">Whether meters initiate connections.</param>
    /// <param name="updateExisting">Whether name matches may be updated.</param>
    /// <returns>A checkpoint containing hashes and user-bound tokens without security settings.</returns>
    /// <exception cref="ArgumentException">A new group is requested or the preview is incomplete.</exception>
    public static DeviceImportCheckpoint Capture(IReadOnlyList<DeviceImportBatch> batches, IReadOnlyList<DeviceImportPreviewRow> rows,
        DeviceImportSettings settings, bool serialNumber, bool autoConnect, bool updateExisting)
    {
        if (!string.IsNullOrWhiteSpace(settings.BatchName) || batches.Count == 0 || rows.Count != batches.Sum(batch => batch.Devices.Length))
        {
            throw new ArgumentException(Properties.Resources.CheckpointRequiresExistingGroup);
        }
        int offset = 0;
        var checkpoint = new DeviceImportCheckpoint
        {
            Settings = new DeviceImportSettings
            {
                DefaultDeviceTemplate = settings.DefaultDeviceTemplate, BatchSize = settings.BatchSize,
                ExistingDeviceGroup = settings.ExistingDeviceGroup
            },
            SerialNumber = serialNumber, AutoConnect = autoConnect, UpdateExisting = updateExisting,
            Batches = batches.Select(batch =>
            {
                var value = new DeviceImportCheckpointBatch
                {
                    Fingerprint = DeviceImportSessions.Fingerprint(batch), PreviewToken = batch.PreviewToken ?? "",
                    Rows = rows.Skip(offset).Take(batch.Devices.Length).Select(row => new DeviceImportPreviewRow
                    {
                        Name = row.Name, Id = row.Id, Update = row.Update
                    }).ToArray()
                };
                offset += batch.Devices.Length;
                return value;
            }).ToArray()
        };
        return checkpoint;
    }

    /// <summary>Rebuilds unchanged original batches while leaving all receipt confirmation to the authenticated host.</summary>
    /// <param name="checkpoint">Untrusted metadata loaded from a checkpoint file.</param>
    /// <param name="devices">Devices parsed again from the user's original input and current template.</param>
    /// <returns>Original token-bearing batches, all requiring host verification even if previously saved.</returns>
    /// <exception cref="ArgumentException">The format, settings, metadata, or original input does not match.</exception>
    public static DeviceImportBatch[] Restore(DeviceImportCheckpoint checkpoint, IReadOnlyList<GXDevice> devices)
    {
        if (checkpoint.Version != 1 || checkpoint.Settings == null || checkpoint.Settings.BatchSize is < 1 or > 1000 ||
            !string.IsNullOrWhiteSpace(checkpoint.Settings.BatchName) || checkpoint.Batches == null || checkpoint.Batches.Length == 0)
        {
            throw new ArgumentException(Properties.Resources.InvalidCheckpoint);
        }
        var chunks = devices.Chunk(checkpoint.Settings.BatchSize).ToArray();
        if (chunks.Length != checkpoint.Batches.Length)
        {
            throw new ArgumentException(Properties.Resources.InvalidCheckpoint);
        }
        var result = new List<DeviceImportBatch>();
        for (int index = 0; index != chunks.Length; ++index)
        {
            var saved = checkpoint.Batches[index];
            var batch = new DeviceImportBatch { Devices = chunks[index], UpdateExistingDevices = checkpoint.UpdateExisting };
            if (saved == null || saved.PreviewToken == null || saved.PreviewToken.Length != 64 ||
                saved.PreviewToken.Any(character => !Uri.IsHexDigit(character)) || saved.Rows == null ||
                saved.Rows.Length != batch.Devices.Length || saved.Fingerprint != DeviceImportSessions.Fingerprint(batch) ||
                saved.Rows.Where((row, i) => row == null || row.Name != batch.Devices[i].Name).Any())
            {
                throw new ArgumentException(Properties.Resources.InvalidCheckpoint);
            }
            batch.PreviewToken = saved.PreviewToken;
            result.Add(batch);
        }
        return result.ToArray();
    }
}
