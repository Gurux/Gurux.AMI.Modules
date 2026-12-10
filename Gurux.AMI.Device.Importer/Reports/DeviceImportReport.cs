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

namespace Gurux.AMI.Device.Importer;

/// <summary>Exports secret-free device outcomes with CSV quoting and spreadsheet formula protection.</summary>
public static class DeviceImportReport
{

    /// <summary>Builds a localized report preserving pending and uncertain outcomes after partial imports.</summary>
    /// <param name="rows">Device names, identifiers, proposed actions, and receipt-confirmed states.</param>
    /// <returns>UTF-8-ready CSV text with CRLF records and no device settings or security keys.</returns>
    public static string ToCsv(IEnumerable<DeviceImportReportRow> rows)
    {
        var output = new StringBuilder();
        output.AppendJoin(",", new[] { Properties.Resources.Device, Properties.Resources.ReportDeviceId,
            Properties.Resources.Action, Properties.Resources.ReportStatus }.Select(Escape)).Append("\r\n");
        foreach (var row in rows)
        {
            string status = row.Status switch
            {
                DeviceImportReportStatus.Confirmed => Properties.Resources.ReportConfirmed,
                DeviceImportReportStatus.Uncertain => Properties.Resources.ReportUncertain,
                _ => Properties.Resources.ReportPending
            };
            output.AppendJoin(",", new[] { row.Name, row.Id == Guid.Empty ? "" : row.Id.ToString(),
                row.Update ? Properties.Resources.Update : Properties.Resources.Create, status }.Select(Escape)).Append("\r\n");
        }
        return output.ToString();
    }

    /// <summary>Quotes a CSV field and prevents a device name from being interpreted as a spreadsheet formula.</summary>
    /// <param name="value">The complete localized cell value or device identifier.</param>
    /// <returns>A quoted field whose embedded quotation marks are escaped.</returns>
    private static string Escape(string value)
    {
        string trimmed = value.TrimStart();
        if (trimmed.Length > 0 && "=+-@".Contains(trimmed[0]))
        {
            value = "'" + value;
        }
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
