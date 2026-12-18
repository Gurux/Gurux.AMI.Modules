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
using System.Resources;
using System.Security.Cryptography;
using System.Text;

namespace Gurux.AMI.ScriptManagement.Server;

/// <summary>Persists bounded, immutable script sources outside web content using atomic commits.</summary>
/// <remarks>The host must restrict write access to this directory to its own service account.</remarks>
public sealed class ScriptSourceStore
{
    /// <summary>Maximum number of encoded UTF-8 bytes accepted for one script.</summary>
    private const int MaximumSourceBytes = 65536;

    /// <summary>UTF-8 codec that emits no BOM and rejects malformed Unicode.</summary>
    private static readonly UTF8Encoding _utf8 = new(false, true);

    /// <summary>Localized messages that never contain storage paths.</summary>
    private static readonly ResourceManager _resources = new("Gurux.AMI.ScriptManagement.Properties.SourceResources", typeof(ScriptSourceStore).Assembly);

    /// <summary>Creates a source store rooted at an absolute, non-public directory.</summary>
    /// <param name="directory">Absolute private storage directory owned by the host.</param>
    /// <exception cref="ArgumentException">The directory is relative, invalid or contains wwwroot.</exception>
    public ScriptSourceStore(string directory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            {
                throw new ArgumentException(Message("PrivateDirectoryRequired"));
            }
            RootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            if (RootDirectory.Contains("wwwroot", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(Message("PrivateDirectoryRequired"));
            }
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException(Message("PrivateDirectoryRequired"));
        }
    }

    /// <summary>Gets the normalized absolute private directory used by this store.</summary>
    public string RootDirectory { get; }

    /// <summary>Atomically commits strict UTF-8 bytes, or verifies an identical previously committed source.</summary>
    /// <param name="id">Server-generated identity determining the source filename.</param>
    /// <param name="source">script text to persist exactly, including an explicit leading U+FEFF character.</param>
    /// <param name="token">Token cancelling work before a final commit.</param>
    /// <returns>The uppercase SHA-256 hash of the exact committed UTF-8 bytes.</returns>
    /// <exception cref="InvalidDataException">The source exceeds the byte limit, is invalid UTF-8, or conflicts with existing bytes.</exception>
    /// <exception cref="IOException">The private source cannot be stored safely.</exception>
    /// <exception cref="OperationCanceledException">Cancellation is requested before committing.</exception>
    public async Task<string> WriteAsync(Guid id, string source, CancellationToken token)
    {
        string? temporaryPath = null;
        var ownsTemporaryFile = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (source is null || source.Contains('\0') || _utf8.GetByteCount(source) > MaximumSourceBytes)
            {
                throw new InvalidDataException(Message("SourceInvalid"));
            }
            var bytes = _utf8.GetBytes(source);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            EnsurePrivateDirectory();
            var path = SourcePath(id);
            if (SourceExists(path))
            {
                var existing = await ReadBytesAsync(id, token);
                if (!existing.AsSpan().SequenceEqual(bytes))
                {
                    throw new InvalidDataException(Message("SourceConflict"));
                }
                return hash;
            }
            temporaryPath = Path.Combine(RootDirectory, "." + Guid.NewGuid().ToString("N") + ".tmp");
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                ownsTemporaryFile = true;
                await stream.WriteAsync(bytes, token);
                await stream.FlushAsync(token);
                stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            EnsurePrivateDirectory();
            try
            {
                File.Move(temporaryPath, path, false);
                ownsTemporaryFile = false;
            }
            catch (IOException) when (File.Exists(path))
            {
                var existing = await ReadBytesAsync(id, token);
                if (!existing.AsSpan().SequenceEqual(bytes))
                {
                    throw new InvalidDataException(Message("SourceConflict"));
                }
            }
            return hash;
        }
        catch (EncoderFallbackException)
        {
            throw new InvalidDataException(Message("SourceInvalid"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new IOException(Message("SourceStorageFailed"));
        }
        finally
        {
            if (ownsTemporaryFile && temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // Best effort cleanup applies only to the uniquely named file opened by this call.
                }
            }
        }
    }

    /// <summary>Reads bounded strict UTF-8 bytes and verifies the metadata hash before returning text.</summary>
    /// <param name="id">Server-generated identity determining the source filename.</param>
    /// <param name="expectedHash">SHA-256 hexadecimal hash stored with the source metadata.</param>
    /// <param name="token">Token cancelling the read.</param>
    /// <returns>The exact committed source after UTF-8 and integrity validation.</returns>
    /// <exception cref="InvalidDataException">The source or expected hash is invalid or integrity verification fails.</exception>
    /// <exception cref="IOException">The private source cannot be read safely.</exception>
    /// <exception cref="OperationCanceledException">Cancellation is requested.</exception>
    public async Task<string> ReadAsync(Guid id, string expectedHash, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (expectedHash is null || expectedHash.Length != 64)
            {
                throw new InvalidDataException(Message("SourceIntegrityFailed"));
            }
            byte[] expected;
            try
            {
                expected = Convert.FromHexString(expectedHash);
            }
            catch (FormatException)
            {
                throw new InvalidDataException(Message("SourceIntegrityFailed"));
            }
            var bytes = await ReadBytesAsync(id, token);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), expected))
            {
                throw new InvalidDataException(Message("SourceIntegrityFailed"));
            }
            return _utf8.GetString(bytes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new IOException(Message("SourceStorageFailed"));
        }
    }

    /// <summary>Reads at most the byte limit plus one detection byte and rejects links, NULs and malformed UTF-8.</summary>
    /// <param name="id">Identity of the immutable source.</param>
    /// <param name="token">Token cancelling the read.</param>
    /// <returns>Verified, bounded source bytes.</returns>
    /// <exception cref="InvalidDataException">The source is a link, oversized, NUL-containing or malformed.</exception>
    private async Task<byte[]> ReadBytesAsync(Guid id, CancellationToken token)
    {
        CheckDirectoryLinks();
        var path = SourcePath(id);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(Message("SourceLocationInvalid"));
        }
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaximumSourceBytes)
        {
            throw new InvalidDataException(Message("SourceInvalid"));
        }
        var bytes = new byte[MaximumSourceBytes + 1];
        var length = 0;
        while (length < bytes.Length)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(length), token);
            if (read == 0)
            {
                break;
            }
            length += read;
        }
        if (length > MaximumSourceBytes || bytes.AsSpan(0, length).Contains((byte)0))
        {
            throw new InvalidDataException(Message("SourceInvalid"));
        }
        try
        {
            _utf8.GetCharCount(bytes, 0, length);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException(Message("SourceInvalid"));
        }
        return bytes.AsSpan(0, length).ToArray();
    }

    /// <summary>Creates private storage where needed and rejects linked ancestors before and after creation.</summary>
    private void EnsurePrivateDirectory()
    {
        CheckDirectoryLinks();
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(RootDirectory);
        }
        else
        {
            Directory.CreateDirectory(RootDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        CheckDirectoryLinks();
    }

    /// <summary>Rejects existing reparse points along the storage directory's ancestor chain.</summary>
    /// <exception cref="InvalidDataException">The storage directory or an ancestor is a link.</exception>
    private void CheckDirectoryLinks()
    {
        for (DirectoryInfo? directory = new(RootDirectory); directory is not null; directory = directory.Parent)
        {
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(Message("SourceLocationInvalid"));
            }
        }
    }

    /// <summary>Builds a filename exclusively from the server-generated identity.</summary>
    /// <param name="id">Identity to encode using GUID hexadecimal digits.</param>
    /// <returns>The internal absolute path for this source.</returns>
    private string SourcePath(Guid id) => Path.Combine(RootDirectory, id.ToString("N") + ".source");

    /// <summary>Detects existing source entries, including links whose target no longer exists.</summary>
    /// <param name="path">Internally constructed final source path.</param>
    /// <returns>Whether a filesystem entry already occupies the source path.</returns>
    private static bool SourceExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Resolves a localized complete error message without including filesystem details.</summary>
    /// <param name="key">Resource key naming a complete error sentence.</param>
    /// <returns>The message for the current UI culture.</returns>
    private static string Message(string key) => _resources.GetString(key, CultureInfo.CurrentUICulture)!;
}
