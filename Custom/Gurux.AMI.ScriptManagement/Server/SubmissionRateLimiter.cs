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

namespace Gurux.AMI.ScriptManagement.Server;

/// <summary>Bounds anonymous uploads per process; durable queue limits also apply across hosts.</summary>
public sealed class SubmissionRateLimiter
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTimeOffset End, int Count)> _attempts = [];

    /// <summary>Admits at most five requests per caller in a fifteen-minute window.</summary>
    /// <param name="key">Host-selected caller identity used for rate limiting.</param>
    /// <returns>True when the request is admitted within the caller and map limits.</returns>
    public bool TryAcquire(string key)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var expired in _attempts.Where(p => p.Value.End <= now).Select(p => p.Key).ToArray()) { _attempts.Remove(expired); }
            if (!_attempts.TryGetValue(key, out var value))
            {
                if (_attempts.Count >= 4096) { return false; }
                value = (now.AddMinutes(15), 0);
            }
            if (value.Count >= 5) { return false; }
            _attempts[key] = (value.End, value.Count + 1);
            return true;
        }
    }
}
