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


using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gurux.AMI.ScriptManagement.Server;
using Xunit;

namespace Gurux.AMI.ScriptManagement.Tests;

/// <summary>Exercises immutable source persistence and integrity checks against isolated temporary directories.</summary>
public sealed class ScriptSourceStoreTests : IDisposable
{
    /// <summary>Unique private directory owned by this test instance.</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gurux-source-tests", Guid.NewGuid().ToString("N"));

    /// <summary>Verifies exact Unicode bytes, uppercase hashes and idempotent concurrent commits.</summary>
    /// <returns>A task completing when all reads and writes have been verified.</returns>
    [Fact]
    public async Task RoundTripAndConcurrentRetriesPreserveOneFile()
    {
        var store = new ScriptSourceStore(_directory);
        var id = Guid.NewGuid();
        const string source = "\uFEFF// ä😀 script\r\nreturn 1;";
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => store.WriteAsync(id, source, default)));
        Assert.All(results, hash => Assert.Equal(expected, hash));
        Assert.Equal(source, await store.ReadAsync(id, expected, default));
        Assert.Equal(expected, await store.WriteAsync(id, source, default));
        Assert.Equal(new[] { id.ToString("N") + ".source" }, Directory.GetFiles(_directory).Select(Path.GetFileName));
        Assert.Equal(Encoding.UTF8.GetBytes(source), await File.ReadAllBytesAsync(Path.Combine(_directory, id.ToString("N") + ".source")));
    }

    /// <summary>Verifies mismatches and externally corrupted bytes cannot replace a committed file.</summary>
    /// <returns>A task completing after conflicting writes and corrupt reads fail.</returns>
    [Fact]
    public async Task ConflictsAndCorruptionNeverOverwriteFinalFile()
    {
        var store = new ScriptSourceStore(_directory);
        var id = Guid.NewGuid();
        var hash = await store.WriteAsync(id, "original", default);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(id, "changed", default));
        Assert.Equal("original", await store.ReadAsync(id, hash, default));
        var path = Path.Combine(_directory, id.ToString("N") + ".source");
        await File.WriteAllBytesAsync(path, new byte[] { 0xFF });
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(id, hash, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(id, "original", default));
        Assert.Equal(new byte[] { 0xFF }, await File.ReadAllBytesAsync(path));
        Assert.Single(Directory.GetFiles(_directory));
    }

    /// <summary>Verifies concurrent conflicting writers produce exactly one immutable winning source.</summary>
    /// <returns>A task completing when the winning bytes and temporary-file cleanup are verified.</returns>
    [Fact]
    public async Task ConcurrentConflictingSourcesCommitExactlyOneWinner()
    {
        var store = new ScriptSourceStore(_directory);
        var id = Guid.NewGuid();
        var attempts = Enumerable.Range(0, 12).Select(async index =>
        {
            var source = "source-" + index;
            try
            {
                var hash = await store.WriteAsync(id, source, default);
                return (source, hash);
            }
            catch (InvalidDataException)
            {
                return (source, hash: "");
            }
        });
        var results = await Task.WhenAll(attempts);
        var winner = Assert.Single(results, result => result.hash.Length != 0);
        Assert.Equal(winner.source, await store.ReadAsync(id, winner.hash, default));
        Assert.Single(Directory.GetFiles(_directory));
    }

    /// <summary>Checks the byte limit at its boundary and rejects malformed Unicode and NULs.</summary>
    /// <returns>A task completing after valid boundary data and invalid inputs have been checked.</returns>
    [Fact]
    public async Task LimitsUseStrictUtf8BytesAndFailuresLeaveNoTemporaryFiles()
    {
        var store = new ScriptSourceStore(_directory);
        var id = Guid.NewGuid();
        var source = new string('ä', 65536 / 2);
        var hash = await store.WriteAsync(id, source, default);
        Assert.Equal(source, await store.ReadAsync(id, hash, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(Guid.NewGuid(), source + "a", default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(Guid.NewGuid(), "\uD800", default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(Guid.NewGuid(), "data\0", default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(id, new string('0', 64), default));
        await File.WriteAllBytesAsync(Path.Combine(_directory, id.ToString("N") + ".source"), new byte[65536 + 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(id, hash, default));
        Assert.Single(Directory.GetFiles(_directory));
    }

    /// <summary>Rejects roots that are relative or belong to static web content.</summary>
    [Fact]
    public void RejectsPublicAndRelativeRoots()
    {
        Assert.Throws<ArgumentException>(() => new ScriptSourceStore("relative"));
        Assert.Throws<ArgumentException>(() => new ScriptSourceStore(Path.Combine(_directory, "wwwroot", "sources")));
    }

    /// <summary>Verifies pre-cancelled work never creates or removes committed sources.</summary>
    /// <returns>A task completing after cancelled operations preserve the committed directory.</returns>
    [Fact]
    public async Task CancellationPreservesCommittedSourcesAndLeavesNoTemporaryFiles()
    {
        var store = new ScriptSourceStore(_directory);
        var id = Guid.NewGuid();
        var hash = await store.WriteAsync(id, "original", default);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.WriteAsync(Guid.NewGuid(), "new", cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ReadAsync(id, hash, cancellation.Token));
        Assert.Equal("original", await store.ReadAsync(id, hash, default));
        Assert.Single(Directory.GetFiles(_directory));
    }

    /// <summary>Checks that filesystem failures do not expose private paths in public error messages.</summary>
    /// <returns>A task completing when the sanitized failure message is verified.</returns>
    [Fact]
    public async Task MissingSourceHidesStoragePath()
    {
        var store = new ScriptSourceStore(_directory);
        var error = await Assert.ThrowsAsync<IOException>(() => store.ReadAsync(Guid.NewGuid(), new string('0', 64), default));
        Assert.DoesNotContain(_directory, error.ToString());
    }

    /// <summary>Rejects invalid stored encodings even when metadata hashes match their bytes.</summary>
    /// <returns>A task completing after stored NULs, malformed UTF-8 and invalid hashes are rejected.</returns>
    [Fact]
    public async Task MatchingHashDoesNotPermitInvalidStoredText()
    {
        var store = new ScriptSourceStore(_directory);
        var id = Guid.NewGuid();
        await store.WriteAsync(id, "valid", default);
        var path = Path.Combine(_directory, id.ToString("N") + ".source");
        foreach (var bytes in new[] { new byte[] { 0 }, new byte[] { 0xC0, 0xAF }, new byte[] { 0xED, 0xA0, 0x80 } })
        {
            await File.WriteAllBytesAsync(path, bytes);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(id, hash, default));
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(id, new string('Z', 64), default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(id, "short", default));
    }

    /// <summary>Ensures cleanup never removes another operation's temporary files.</summary>
    /// <returns>A task completing after successful and conflicting writes preserve unrelated files.</returns>
    [Fact]
    public async Task WritesPreserveUnrelatedTemporaryFiles()
    {
        Directory.CreateDirectory(_directory);
        var unrelated = Path.Combine(_directory, ".unrelated.tmp");
        await File.WriteAllTextAsync(unrelated, "owned elsewhere");
        var store = new ScriptSourceStore(_directory);
        var id = Guid.NewGuid();
        await store.WriteAsync(id, "original", default);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(id, "changed", default));
        Assert.Equal("owned elsewhere", await File.ReadAllTextAsync(unrelated));
        Assert.Equal(2, Directory.GetFiles(_directory).Length);
    }

    /// <summary>Rejects linked final files and linked storage ancestors without altering their targets.</summary>
    /// <returns>A task completing after filesystem-link guards preserve the external source.</returns>
    [Fact]
    public async Task RejectsSourceLinksAndLinkedAncestors()
    {
        Directory.CreateDirectory(_directory);
        var target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(target);
        var targetFile = Path.Combine(target, "external.source");
        await File.WriteAllTextAsync(targetFile, "external");
        var id = Guid.NewGuid();
        var link = Path.Combine(_directory, id.ToString("N") + ".source");
        File.CreateSymbolicLink(link, targetFile);
        try
        {
            var store = new ScriptSourceStore(_directory);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(id, "external", default));
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("external")));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(id, hash, default));
            Assert.Equal("external", await File.ReadAllTextAsync(targetFile));
        }
        finally
        {
            File.Delete(link);
        }
        var ancestorLink = Path.Combine(_directory, "linked");
        Directory.CreateSymbolicLink(ancestorLink, target);
        try
        {
            var store = new ScriptSourceStore(Path.Combine(ancestorLink, "sources"));
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync(id, "new", default));
            Assert.DoesNotContain(_directory, error.ToString());
            Assert.False(Directory.Exists(Path.Combine(target, "sources")));
        }
        finally
        {
            Directory.Delete(ancestorLink);
        }
    }

    /// <summary>Removes only the isolated temporary directory created by this test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }
}
