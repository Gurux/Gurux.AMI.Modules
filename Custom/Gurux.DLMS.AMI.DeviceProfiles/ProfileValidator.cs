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
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Gurux.DLMS.Enums;
using Gurux.DLMS.Objects;

namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Creates a publishable GXC from an allowlist; raw meter data is never retained.</summary>
public static partial class ProfileValidator
{

    /// <summary>Host service key for validating sanitized sources with the installed device-template importer.</summary>
    public const string ImportValidationServiceKey = "Gurux.DLMS.AMI.DeviceTemplate.ValidateImport";

    /// <summary>Maximum UTF-8 bytes allowed in an individual GXC source.</summary>
    public const int MaxGxcBytes = 2 * 1024 * 1024;

    /// <summary>Namespace accepted for Gurux GXC device and object elements.</summary>
    private static readonly XNamespace _ns = "Gurux1";

    /// <summary>XML Schema instance namespace used for type and null metadata.</summary>
    private static readonly XNamespace _xsi = "http://www.w3.org/2001/XMLSchema-instance";

    /// <summary>Connection-specific fields removed before reading reusable protocol metadata.</summary>
    private static readonly HashSet<string> _privateDeviceFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "Password", "SystemTitle", "ClientSystemTitle", "ServerSystemTitle", "DeviceSystemTitle",
        "DedicatedKey", "BlockCipherKey", "AuthenticationKey", "MediaSettings"
    };

    /// <summary>Reusable numeric device settings allowed in the public source.</summary>
    private static readonly HashSet<string> _deviceNumbers = new(StringComparer.Ordinal)
    {
        "PhysicalAddress", "LogicalAddress", "ClientAddress", "ServerAddressSize", "MaxInfoTX", "MaxInfoRX",
        "WindowSizeTX", "WindowSizeRX", "PduSize", "Conformance", "ProposedConformance", "HDLCAddressing",
        "WaitTime", "ResendCount", "InactivityTimeout"
    };

    /// <summary>Reusable Boolean device settings allowed in the public source.</summary>
    private static readonly HashSet<string> _deviceBooleans = new(StringComparer.Ordinal)
    {
        "UseLN", "UseLogicalNameReferencing", "UseProtectedRelease", "SecurityChangeCheck", "UseUtc2NormalTime"
    };

    /// <summary>Attribute and method metadata fields allowed in public COSEM definitions.</summary>
    private static readonly HashSet<string> _attributeFields = new(StringComparer.Ordinal)
    {
        "Index", "Type", "UIType", "Access", "Access3", "MethodAccess", "MethodAccess3", "UIValueType", "AccessSelector", "Static"
    };

    /// <summary>Validates metadata and consent, sanitizes the GXC and checks importer compatibility.</summary>
    /// <param name="request">Untrusted submission to validate and sanitize.</param>
    /// <param name="validateImport">Host importer that must accept the normalized public source.</param>
    /// <returns>Sanitized source, public metadata, repository destination and source hash.</returns>
    /// <exception cref="ProfileValidationException">Consent, metadata, source or importer validation fails.</exception>
    public static ValidatedProfile Validate(ProfileSubmissionRequest request, Action<string> validateImport)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(validateImport);
        if (!request.AcceptPublication)
        {
            throw new ProfileValidationException("Public distribution under CC0 must be accepted.");
        }
        var manufacturer = Segment(request.Manufacturer, "Manufacturer");
        var model = Segment(request.Model, "Model");
        var firmware = string.IsNullOrWhiteSpace(request.Firmware) ? "" : Segment(request.Firmware, "Firmware");
        var interfaceType = EnumName<InterfaceType>(request.Interface, "Interface");
        var authentication = EnumName<Authentication>(request.Authentication, "Authentication");
        var description = request.Description?.Trim() ?? "";
        if (description.Length > 1000 || description.Any(c => char.IsControl(c) && c != '\r' && c != '\n' && c != '\t'))
        {
            throw new ProfileValidationException("Description must be at most 1000 characters.");
        }
        if (string.IsNullOrWhiteSpace(request.Gxc) || Encoding.UTF8.GetByteCount(request.Gxc) > MaxGxcBytes)
        {
            throw new ProfileValidationException("GXC must contain at most 2 MiB of XML.");
        }
        XDocument source;
        try
        {
            using var reader = XmlReader.Create(new StringReader(request.Gxc), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaxGxcBytes, IgnoreComments = true, IgnoreProcessingInstructions = true
            });
            var nodes = 0;
            while (reader.Read())
            {
                if (reader.Depth > 32 || ++nodes > 100000)
                {
                    throw new ProfileValidationException("GXC XML is too deeply nested or contains too many nodes.");
                }
            }
            using var input = XmlReader.Create(new StringReader(request.Gxc), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaxGxcBytes, IgnoreComments = true, IgnoreProcessingInstructions = true
            });
            source = XDocument.Load(input);
        }
        catch (XmlException)
        {
            throw new ProfileValidationException("Invalid GXC XML. DTDs and external entities are forbidden.");
        }
        foreach (var field in source.Descendants().Where(element => _privateDeviceFields.Contains(element.Name.LocalName)).ToArray())
        {
            field.Remove();
        }
        var devices = source.Root?.Elements(_ns + "GXDLMSDevice").ToArray();
        if (source.Root?.Name != _ns + "ArrayOfGXDLMSDevice" || devices?.Length != 1)
        {
            throw new ProfileValidationException("Submit a GXC containing exactly one device.");
        }
        var device = devices[0];
        if (device.Element(_ns + "Authentication")?.Value != authentication)
        {
            throw new ProfileValidationException("Authentication must match the GXC device.");
        }
        var originalInterface = device.Element(_ns + "InterfaceType")?.Value;
        if (originalInterface is not null && originalInterface != interfaceType
            && originalInterface != Convert.ToInt32(Enum.Parse<InterfaceType>(interfaceType), CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture))
        {
            throw new ProfileValidationException("Interface must match the GXC device.");
        }
        var cleanDevice = new XElement(_ns + "GXDLMSDevice", new XElement(_ns + "Authentication", authentication),
            new XElement(_ns + "Name", authentication), new XElement(_ns + "InterfaceType", Convert.ToInt32(Enum.Parse<InterfaceType>(interfaceType), CultureInfo.InvariantCulture)));
        var manufacturerCode = device.Element(_ns + "Manufacturer")?.Value;
        if (manufacturerCode is not null && Regex.IsMatch(manufacturerCode, "^[A-Z]{3}$", RegexOptions.CultureInvariant))
        {
            cleanDevice.Add(new XElement(_ns + "Manufacturer", manufacturerCode));
        }
        foreach (var field in device.Elements())
        {
            if (_deviceNumbers.Contains(field.Name.LocalName) && field.Name.Namespace == _ns
                && long.TryParse(field.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                cleanDevice.Add(new XElement(field.Name, number));
            }
            else if (_deviceBooleans.Contains(field.Name.LocalName) && field.Name.Namespace == _ns
                && bool.TryParse(field.Value, out var boolean))
            {
                cleanDevice.Add(new XElement(field.Name, boolean));
            }
        }
        foreach (var name in new[] { "Priority", "ServiceClass" })
        {
            var value = device.Element(_ns + name)?.Value;
            if (value != null)
            {
                var canonical = name == "Priority" ? EnumName<Priority>(value, name) : EnumName<ServiceClass>(value, name);
                cleanDevice.Add(new XElement(_ns + name, canonical));
            }
        }
        var objects = device.Element(_ns + "Objects2")?.Elements(_ns + "GXDLMSObject").ToArray();
        if (objects is null || objects.Length == 0 || objects.Length > 4096)
        {
            throw new ProfileValidationException("GXC must contain between 1 and 4096 COSEM objects.");
        }
        var cleanObjects = new XElement(_ns + "Objects2");
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in objects)
        {
            var type = item.Attribute(_xsi + "type")?.Value ?? "";
            var logicalName = item.Element(_ns + "LogicalName")?.Value ?? "";
            var nativeType = typeof(GXDLMSObject).Assembly.GetType("Gurux.DLMS.Objects." + type, false, false);
            if (!ObjectTypeName().IsMatch(type) || nativeType is null || nativeType.IsAbstract
                || !typeof(GXDLMSObject).IsAssignableFrom(nativeType) || !typeof(IGXDLMSBase).IsAssignableFrom(nativeType)
                || !ValidLogicalName(logicalName) || !identities.Add(type + ":" + logicalName))
            {
                throw new ProfileValidationException("Invalid or duplicate COSEM object identity.");
            }
            var cleanObject = new XElement(_ns + "GXDLMSObject", new XAttribute(_xsi + "type", type),
                new XElement(_ns + "LogicalName", logicalName));
            foreach (var name in new[] { "Version", "ShortName", "Scaler", "Unit" })
            {
                var value = item.Element(_ns + name)?.Value;
                if (value is not null)
                {
                    var valid = name switch
                    {
                        "Version" => byte.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _),
                        "ShortName" => ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _),
                        "Unit" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var unit) && Enum.IsDefined(typeof(Unit), unit),
                        "Scaler" => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var scaler) && double.IsFinite(scaler) && scaler > 0,
                        _ => false
                    };
                    if (!valid) { throw new ProfileValidationException("Invalid object version, address, scaler or unit."); }
                    cleanObject.Add(new XElement(_ns + name, value));
                }
            }
            foreach (var collection in new[] { "Attributes", "Methods" })
            {
                var cleanCollection = new XElement(_ns + collection);
                var indices = new HashSet<int>();
                foreach (var attribute in item.Element(_ns + collection)?.Elements(_ns + "Item") ?? [])
                {
                    if (!int.TryParse(attribute.Element(_ns + "Index")?.Value, out var index)
                        || index < 1 || index > 255 || !indices.Add(index))
                    {
                        throw new ProfileValidationException("Invalid or duplicate attribute/method index.");
                    }
                    var cleanAttribute = new XElement(_ns + "Item");
                    foreach (var field in attribute.Elements())
                    {
                        if (field.Name.Namespace == _ns && _attributeFields.Contains(field.Name.LocalName))
                        {
                            cleanAttribute.Add(new XElement(field.Name, AttributeValue(field)));
                        }
                    }
                    cleanCollection.Add(cleanAttribute);
                }
                cleanObject.Add(cleanCollection);
            }
            foreach (var name in new[] { "Access", "Access3", "MethodAccess", "MethodAccess3" })
            {
                if (item.Element(_ns + name) is { } compact)
                {
                    if (compact.HasElements || !ValidCompactRights(name, compact.Value))
                    {
                        throw new ProfileValidationException("Invalid compact object access rights.");
                    }
                    cleanObject.Add(new XElement(compact.Name, compact.Value));
                }
            }
            cleanObjects.Add(cleanObject);
        }
        cleanDevice.Add(cleanObjects);
        var root = new XElement(_ns + "ArrayOfGXDLMSDevice", new XAttribute(XNamespace.Xmlns + "xsi", _xsi), cleanDevice);
        var gxc = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + root.ToString();
        try
        {
            // Check the received file as well: normalization must not hide invalid import values.
            // Private fields have already been removed from source.
            validateImport(source.ToString());
            validateImport(gxc);
        }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new ProfileValidationException("The GXC file cannot be imported and serialized as a GXDeviceTemplate.", error);
        }
        var path = string.Join('/', new[] { manufacturer, model, interfaceType, firmware, authentication.ToLowerInvariant() + ".gxc" }.Where(s => s.Length != 0));
        return new(manufacturer, model, firmware, interfaceType, authentication, description, gxc, path,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(gxc))));
    }

    private static string Segment(string? value, string name)
    {
        value = value?.Trim() ?? "";
        if (!PathSegment().IsMatch(value) || value.EndsWith('.') || value.Contains("..", StringComparison.Ordinal)
            || Regex.IsMatch(value.Split('.')[0], "^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            throw new ProfileValidationException(name + " must be a safe name of 1–80 characters without path separators.");
        }
        return value;
    }
    private static string EnumName<T>(string? value, string name) where T : struct, Enum
    {
        if (!Enum.TryParse<T>(value, false, out var parsed) || !Enum.IsDefined(parsed) || parsed.ToString() != value)
        {
            throw new ProfileValidationException("Invalid " + name + ". Use the exact Gurux enum name.");
        }
        return parsed.ToString();
    }
    private static bool ValidLogicalName(string value)
    {
        var parts = value.Split('.');
        return parts.Length == 6 && parts.All(part => byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _));
    }
    private static string AttributeValue(XElement field)
    {
        if (field.HasElements || field.Value.Length > 80)
        {
            throw new ProfileValidationException("Invalid attribute/method metadata.");
        }
        var value = field.Value;
        return field.Name.LocalName switch
        {
            "Type" or "UIType" => EnumField<DataType>(value),
            "Access" => EnumField<AccessMode>(value),
            "Access3" => EnumField<AccessMode3>(value, true),
            "MethodAccess" => EnumField<MethodAccessMode>(value),
            "MethodAccess3" => EnumField<MethodAccessMode3>(value, true),
            "Static" when bool.TryParse(value, out var flag) => flag ? "true" : "false",
            "Index" or "UIValueType" or "AccessSelector" when uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= 255 => number.ToString(CultureInfo.InvariantCulture),
            _ => throw new ProfileValidationException("Invalid attribute/method metadata value.")
        };
    }
    private static string EnumField<T>(string value, bool flags = false) where T : struct, Enum
    {
        ulong number;
        if (flags && value.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } parts
            && parts.All(part => ulong.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
        {
            number = parts.Select(part => ulong.Parse(part, CultureInfo.InvariantCulture)).Aggregate(0UL, (left, right) => left | right);
        }
        else if (Enum.TryParse<T>(value, false, out var parsed))
        {
            try { number = Convert.ToUInt64(parsed, CultureInfo.InvariantCulture); }
            catch (OverflowException) { throw new ProfileValidationException("Invalid access or data type value."); }
        }
        else { throw new ProfileValidationException("Invalid access or data type value."); }
        var mask = Enum.GetValues<T>().Select(item => Convert.ToUInt64(item, CultureInfo.InvariantCulture)).Aggregate(0UL, (left, right) => left | right);
        if (flags ? (number & ~mask) != 0 : !Enum.IsDefined(typeof(T), Enum.ToObject(typeof(T), number)))
        {
            throw new ProfileValidationException("Unknown access or data type value.");
        }
        if (typeof(T) == typeof(DataType)) { return Enum.ToObject(typeof(T), number).ToString()!; }
        // Legacy XmlSerializer flag names are numeric bits separated by spaces.
        return flags && number != 0
            ? string.Join(" ", Enumerable.Range(0, 32).Select(bit => 1UL << bit).Where(bit => (number & bit) != 0))
            : number.ToString(CultureInfo.InvariantCulture);
    }
    private static bool ValidCompactRights(string name, string value)
    {
        if (value.Length > 1020) { return false; }
        if (!name.EndsWith('3'))
        {
            return value.All(character => character is >= '0' and <= '6'
                && (name == "MethodAccess"
                    ? Enum.IsDefined(typeof(MethodAccessMode), character - '0')
                    : Enum.IsDefined(typeof(AccessMode), character - '0')));
        }
        return value.Length % 4 == 0 && Enumerable.Range(0, value.Length / 4).All(index =>
            ushort.TryParse(value.AsSpan(index * 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rights)
            && (rights & 0x7F00) == 0);
    }
    [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N} ._+&()\-]{0,79}$", RegexOptions.CultureInvariant)]
    private static partial Regex PathSegment();
    [GeneratedRegex("^GXDLMS[A-Za-z][A-Za-z0-9]{0,79}$", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectTypeName();
}
