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

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Xunit;

namespace Gurux.DLMS.AMI.DeviceProfiles.Tests;

/// <summary>Checks dynamically loaded submission metadata and its required JSON profile contract.</summary>
public sealed class ProfileSubmissionTests
{
    /// <summary>Avoids compiler attributes that may be absent from an already trimmed browser runtime.</summary>
    [Fact]
    public void ModuleDoesNotReferenceRequiredMemberCompilerAttributes()
    {
        using var stream = File.OpenRead(typeof(ProfileSubmission).Assembly.Location);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var names = metadata.TypeReferences.Select(handle =>
        {
            var type = metadata.GetTypeReference(handle);
            return metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name);
        }).ToArray();
        Assert.DoesNotContain("System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute", names);
        Assert.DoesNotContain("System.Runtime.CompilerServices.RequiredMemberAttribute", names);
    }

    /// <summary>Rejects JSON missing the profile instead of accepting an incomplete submission.</summary>
    [Fact]
    public void JsonRequiresProfile()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ProfileSubmission>("{}",
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    /// <summary>Preserves the web JSON representation and record copying used by the review workflow.</summary>
    [Fact]
    public void JsonRoundtripAndRecordCopyPreserveProfile()
    {
        var profile = new ValidatedProfile("Maker", "Model", "", "HDLC", "None", "Reusable",
            "<profile/>", "Maker/Model/none.gxc", "source-hash");
        var item = new ProfileSubmission { Id = Guid.NewGuid(), SubmittedAt = DateTimeOffset.UtcNow, Profile = profile };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var restored = JsonSerializer.Deserialize<ProfileSubmission>(JsonSerializer.Serialize(item, options), options);
        Assert.Equal(item, restored);
        Assert.Equal(profile, (restored! with { State = ProfileSubmissionState.Approved }).Profile);
    }
}
