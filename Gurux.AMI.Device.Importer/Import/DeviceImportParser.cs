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
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using Gurux.DLMS.AMI.Shared.DTOs.Device;
namespace Gurux.AMI.Device.Importer;

/// <summary>Parses delimited meter data into device records using a selected template.</summary>
/// <remarks>Performs local input validation without accessing a repository or checking user permissions.</remarks>
public static class DeviceImportParser
{

    /// <summary>Parses and validates all input rows before returning devices ready for preview.</summary>
    /// <param name="text">CSV or text input with comma or semicolon delimiters; quoted fields may span lines.</param>
    /// <param name="template">The selected template, including its ID, DLMS settings, wait time, and resend count.</param>
    /// <param name="serialNumber">Whether each row includes a positive serial number used as the physical address.</param>
    /// <param name="autoConnect">Whether meters establish the connection, so host and port columns are omitted.</param>
    /// <param name="token">A token checked before parsing and between records.</param>
    /// <returns>Devices in input order, with template-derived settings and network media configuration.</returns>
    /// <exception cref="ArgumentException">The template ID is missing, the input is empty, a row is invalid, or device names are duplicated.</exception>
    /// <exception cref="JsonException">The template's DLMS settings contain invalid JSON.</exception>
    /// <exception cref="OperationCanceledException">Cancellation has been requested.</exception>
    /// <remarks>
    /// Blank lines and lines starting with <c>#</c> are ignored. Device names are compared ordinally and case-sensitively.
    /// The server system title is required for a pre-established secure connection.
    /// Client system title, authentication key and block cipher key are optional trailing overrides.
    /// Omitted or blank overrides retain the template values, which may themselves be absent.
    /// Supplied authentication and block cipher keys must contain 16 bytes, or 32 bytes for security suite 2.
    /// No devices are returned unless every record passes validation.
    /// </remarks>
    public static List<GXDevice> Parse(string text, GXDeviceTemplate template, bool serialNumber, bool autoConnect, CancellationToken token = default)
        => ParseRows(text, template, serialNumber, autoConnect, token).ToList();

    /// <summary>Parses all input while periodically yielding so browser cancellation and rendering remain responsive.</summary>
    /// <param name="text">Delimited input with the same format as <see cref="Parse"/>.</param>
    /// <param name="template">Selected template copied into each device.</param>
    /// <param name="serialNumber">Whether the serial-number column is enabled.</param>
    /// <param name="autoConnect">Whether host and port columns are omitted.</param>
    /// <param name="token">Cancels parsing before a partial result can be returned.</param>
    /// <returns>All validated devices in input order.</returns>
    /// <exception cref="ArgumentException">The template or an input row is invalid.</exception>
    /// <exception cref="JsonException">Template settings contain invalid JSON.</exception>
    /// <exception cref="OperationCanceledException">Parsing was cancelled.</exception>
    public static async Task<List<GXDevice>> ParseAsync(string text, GXDeviceTemplate template, bool serialNumber, bool autoConnect, CancellationToken token = default)
    {
        var devices = new List<GXDevice>();
        foreach (var device in ParseRows(text, template, serialNumber, autoConnect, token))
        {
            devices.Add(device);
            if (devices.Count % 50 == 0)
            {
                await Task.Yield();
            }
        }
        token.ThrowIfCancellationRequested();
        return devices;
    }

    /// <summary>Parses rows with one template deserialization and independent per-row property containers.</summary>
    /// <param name="text">Complete delimited input.</param>
    /// <param name="template">Selected template and defaults.</param>
    /// <param name="serialNumber">Whether each row includes a serial number.</param>
    /// <param name="autoConnect">Whether host and port columns are omitted.</param>
    /// <param name="token">Cancels work before parsing each record.</param>
    /// <returns>Validated rows consumed privately by the all-or-nothing public entry points.</returns>
    private static IEnumerable<GXDevice> ParseRows(string text, GXDeviceTemplate template, bool serialNumber, bool autoConnect, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (template == null || template.Id == Guid.Empty)
        {
            throw new ArgumentException(Properties.Resources.SelectADeviceTemplate);
        }

        int count = 0;
        var names = new HashSet<string>(StringComparer.Ordinal);
        ImportSettings? defaults = null;
        using var reader = new TextFieldParser(new StringReader(text ?? ""))
        {
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = true,
            CommentTokens = ["#"]
        };
        reader.SetDelimiters(";", ",");
        while (!reader.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            long line = reader.LineNumber;
            string[] values;
            try
            {
                values = reader.ReadFields() ?? [];
            }
            catch (MalformedLineException)
            {
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.LineInvalidQuotedCSVField, reader.ErrorLineNumber));
            }
            defaults ??= string.IsNullOrEmpty(template.Settings) ? new ImportSettings() : JsonSerializer.Deserialize<ImportSettings>(template.Settings)
                ?? throw new ArgumentException(Properties.Resources.TheDeviceTemplateContainsInvalidSettings);
            GXDLMSSettings settings = defaults.Copy();
            int minimum = 1 + (autoConnect ? 0 : 2) + (serialNumber ? 1 : 0) + (settings.Security != 0 && settings.PreEstablished ? 1 : 0);
            int maximum = minimum + (settings.Security == 0 ? 0 : 3);
            if (values.Length < minimum || values.Length > maximum || string.IsNullOrWhiteSpace(values[0]))
            {
                string expected = minimum == maximum ? minimum.ToString(CultureInfo.CurrentCulture) : $"{minimum}-{maximum}";
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.LineExpectedColumnsAndADeviceName, line, expected));
            }
            if (!names.Add(values[0]))
            {
                throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.LineDuplicateDeviceName, line, values[0]));
            }

            using var net = new Gurux.Net.GXNet();
            int position = 1;
            if (!autoConnect)
            {
                if (string.IsNullOrEmpty(values[position]) || !int.TryParse(values[position + 1], out var port) || port is < 1 or > 65535)
                {
                    throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.LineInvalidHostOrPort, line));
                }

                net.HostName = values[position++];
                net.Port = port;
                position++;
            }
            if (serialNumber)
            {
                if (!long.TryParse(values[position++], NumberStyles.Integer, CultureInfo.InvariantCulture, out var serial) || serial < 1)
                {
                    throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Properties.Resources.LineInvalidSerialNumber, line));
                }

                settings.PhysicalAddress = serial;
            }

            if (settings.Security != 0)
            {
                if (settings.PreEstablished)
                {
                    settings.DeviceSystemTitle = ReadHex(values, ref position, line, 8, Properties.Resources.LineServerSystemTitleMustContainBytes);
                }
                else
                {
                    settings.DeviceSystemTitle ??= [];
                }

                settings.ClientSystemTitle = ReadOptionalHex(values, ref position, line, 8, Properties.Resources.LineClientSystemTitleMustContainBytes, settings.ClientSystemTitle);
                int size = settings.SecuritySuite == 2 ? 32 : 16;
                settings.AuthenticationKey = ReadOptionalHex(values, ref position, line, size, Properties.Resources.LineAuthenticationKeyMustContainBytes, settings.AuthenticationKey);
                settings.BlockCipherKey = ReadOptionalHex(values, ref position, line, size, Properties.Resources.LineBlockCipherKeyMustContainBytes, settings.BlockCipherKey);
            }
            else
            {
                settings.DeviceSystemTitle = [];
                settings.ClientSystemTitle = settings.AuthenticationKey = settings.BlockCipherKey = settings.DedicatedKey = null;
            }
            DeviceImportValidation.ValidateSettings(settings);
            count++;
            yield return new GXDevice
            {
                Name = values[0],
                Template = new GXDeviceTemplate { Id = template.Id },
                Settings = JsonSerializer.Serialize(settings),
                WaitTime = template.WaitTime,
                ResendCount = template.ResendCount,
                MediaType = "Gurux.Net.GXNet",
                MediaSettings = net.Settings
            };
        }
        if (count == 0)
        {
            throw new ArgumentException(Properties.Resources.NoDevicesToImport);
        }

    }

    /// <summary>Copies scalar settings without reparsing template JSON for each device.</summary>
    /// <remarks>
    /// Nested template values are borrowed read-only. Row parsing replaces security arrays and other properties
    /// rather than modifying borrowed objects; every completed device receives its own serialized settings.
    /// </remarks>
    private sealed class ImportSettings : GXDLMSSettings
    {
        /// <summary>Creates template defaults for deserialization or an empty template.</summary>
        public ImportSettings()
        {
        }

        /// <summary>Creates an independent property container for one row's overrides.</summary>
        /// <returns>A settings container sharing only read-only inherited reference values.</returns>
        public ImportSettings Copy() => (ImportSettings)MemberwiseClone();
    }

    /// <summary>Reads an optional override, preserving the template value for omitted or blank fields.</summary>
    /// <param name="values">Parsed fields of the current input row.</param>
    /// <param name="position">Next field index, advanced when a field is present.</param>
    /// <param name="line">Original CSV line number used in validation errors.</param>
    /// <param name="size">Required byte count for a supplied override.</param>
    /// <param name="message">Localized validation sentence with line and byte-count placeholders.</param>
    /// <param name="fallback">Template value, including null or an empty array when unset.</param>
    /// <returns>The validated override, or the unchanged template value.</returns>
    /// <exception cref="ArgumentException">A supplied override is not hexadecimal or has the wrong length.</exception>
    private static byte[]? ReadOptionalHex(string[] values, ref int position, long line, int size, string message, byte[]? fallback)
    {
        if (position >= values.Length)
        {
            return fallback;
        }
        if (string.IsNullOrWhiteSpace(values[position]))
        {
            position++;
            return fallback;
        }
        return ReadHex(values, ref position, line, size, message);
    }

    /// <summary>Consumes the next hexadecimal input field and validates its byte count.</summary>
    /// <param name="values">The parsed fields of the current input row.</param>
    /// <param name="position">The next field index, advanced after consuming the field.</param>
    /// <param name="line">The original CSV line number used in validation errors.</param>
    /// <param name="size">The exact required byte count.</param>
    /// <param name="message">The complete localized error sentence with line and byte-count placeholders.</param>
    /// <returns>The decoded security field bytes.</returns>
    /// <exception cref="ArgumentException">The field is invalid hexadecimal or has the wrong byte count.</exception>
    private static byte[] ReadHex(string[] values, ref int position, long line, int size, string message)
    {
        try
        {
            var bytes = Convert.FromHexString(values[position++].Replace(" ", "").Replace(":", "").Replace("-", ""));
            if (bytes.Length != size)
            {
                throw new FormatException();
            }

            return bytes;
        }
        catch (FormatException)
        {
            throw new ArgumentException(string.Format(System.Globalization.CultureInfo.CurrentCulture, message, line, size));
        }
    }
}
