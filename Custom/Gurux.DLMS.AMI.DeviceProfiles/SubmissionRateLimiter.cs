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


namespace Gurux.DLMS.AMI.DeviceProfiles;

/// <summary>Bounded fixed-window admission, using the trusted connection address, never forwarded headers.</summary>
/// <param name="time">Clock used to reset the hourly admission window.</param>
public sealed class SubmissionRateLimiter(TimeProvider time)
{

    /// <summary>Protects the counters while requests are admitted concurrently.</summary>
    private readonly object _sync = new();

    /// <summary>Attempt counts for each peer in the current window.</summary>
    private readonly Dictionary<string, int> _addresses = new(StringComparer.Ordinal);

    /// <summary>UTC start of the current admission window.</summary>
    private DateTimeOffset _window = time.GetUtcNow();

    /// <summary>Total admitted attempts in the current window.</summary>
    private int _attempts;


    /// <summary>Records an attempt when both connection and global hourly quotas permit it.</summary>
    /// <param name="address">Trusted peer connection address, excluding forwarded headers.</param>
    /// <returns>Whether the request fits within five attempts per address and 100 attempts globally.</returns>
    public bool TryAcquire(string address)
    {
        lock (_sync)
        {
            if (time.GetUtcNow() - _window >= TimeSpan.FromHours(1))
            {
                _window = time.GetUtcNow();
                _addresses.Clear();
                _attempts = 0;
            }
            if (_attempts >= 100 || _addresses.GetValueOrDefault(address) >= 5)
            {
                return false;
            }
            ++_attempts;
            _addresses[address] = _addresses.GetValueOrDefault(address) + 1;
            return true;
        }
    }
}
