#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace TenantIsolation.Configuration;

/// <summary>
/// Configuration options describing where tenant data comes from and how long lookups are cached.
/// Bound from the <c>TenantIsolation:TenantStore</c> configuration section and validated at startup
/// by <see cref="TenantStoreOptionsValidator"/>.
/// </summary>
public class TenantStoreOptions
{
    /// <summary>
    /// Configuration path of the section these options bind to.
    /// </summary>
    public const string SectionName = "TenantIsolation:TenantStore";

    /// <summary>
    /// Connection string of the database that holds tenant records.
    /// Required unless <see cref="StaticTenants"/> contains at least one entry.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// Tenants declared in configuration rather than read from the database.
    /// Required (at least one entry) unless <see cref="ConnectionString"/> is set.
    /// Every <see cref="StaticTenantOptions.Id"/> must be non-empty and unique.
    /// </summary>
    public List<StaticTenantOptions> StaticTenants { get; set; } = new();

    /// <summary>
    /// How long, in minutes, tenant lookups are cached. Must be zero or greater.
    /// </summary>
    public int CacheDurationMinutes { get; set; } = 60;
}

/// <summary>
/// A tenant declared directly in configuration (see <see cref="TenantStoreOptions.StaticTenants"/>).
/// </summary>
public class StaticTenantOptions
{
    /// <summary>
    /// Unique, non-empty identifier of the tenant. Compared case-insensitively.
    /// </summary>
    public string? Id { get; set; }
}
