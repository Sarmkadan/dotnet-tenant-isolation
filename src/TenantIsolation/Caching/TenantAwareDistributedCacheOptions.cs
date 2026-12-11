#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;

namespace TenantIsolation.Caching;

/// <summary>
/// Options for <see cref="TenantAwareDistributedCacheProvider"/>.
/// </summary>
public class TenantAwareDistributedCacheOptions
{
    /// <summary>
    /// How long a tenant's generation token is reused from in-process memory before it is re-read from
    /// the distributed cache. Must be zero or greater; zero disables the in-process copy, so every
    /// operation reads the token from the distributed cache. A clear performed by another application
    /// instance becomes visible to this instance after at most this duration. Defaults to 5 seconds.
    /// </summary>
    public TimeSpan GenerationCacheDuration { get; set; } = TimeSpan.FromSeconds(5);
}
