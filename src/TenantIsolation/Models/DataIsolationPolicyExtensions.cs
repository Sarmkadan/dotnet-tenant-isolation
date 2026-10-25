using TenantIsolation.Constants;

namespace TenantIsolation.Models;

/// <summary>
/// Provides extension methods for <see cref="DataIsolationPolicy"/>.
/// </summary>
public static class DataIsolationPolicyExtensions
{
    /// <summary>
    /// Determines if a <see cref="DataIsolationPolicy"/> allows access to a specific field.
    /// </summary>
    /// <param name="policy">The policy to check.</param>
    /// <param name="fieldName">The name of the field to check.</param>
    /// <returns>true if the field is allowed; otherwise, false.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="policy"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="fieldName"/> is null or empty.</exception>
    public static bool IsFieldAllowed(this DataIsolationPolicy policy, string fieldName) =>
        policy.GetAllowedFields().Contains(fieldName, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Determines if a <see cref="DataIsolationPolicy"/> denies access to a specific field.
    /// </summary>
    /// <param name="policy">The policy to check.</param>
    /// <param name="fieldName">The name of the field to check.</param>
    /// <returns>true if the field is denied; otherwise, false.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="policy"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="fieldName"/> is null or empty.</exception>
    public static bool IsFieldDenied(this DataIsolationPolicy policy, string fieldName) =>
        policy.GetDeniedFields().Contains(fieldName, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets a string representation of the policy's filter rule and allowed/denied fields.
    /// </summary>
    /// <param name="policy">The policy to get a string representation for.</param>
    /// <returns>A string representation of the policy.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="policy"/> is null.</exception>
    public static string GetPolicySummary(this DataIsolationPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var filterRule = policy.FilterRule ?? string.Empty;
        var allowedFields = string.Join(", ", policy.GetAllowedFields());
        var deniedFields = string.Join(", ", policy.GetDeniedFields());

        return $"Filter Rule: {filterRule}, Allowed Fields: {allowedFields}, Denied Fields: {deniedFields}";
    }

    /// <summary>
    /// Determines if a <see cref="DataIsolationPolicy"/> is more restrictive than another policy.
    /// </summary>
    /// <remarks>
    /// Restrictiveness is compared per dimension: cross-tenant access (Strict policies allow none),
    /// denied fields, and allowed fields (an empty allowed list means every field is allowed).
    /// This policy is more restrictive when it grants no more access than <paramref name="other"/> on any
    /// dimension and grants less on at least one. Field names are compared case-insensitively, and tenant
    /// identifiers that cannot be parsed are ignored. Filter rules and <c>IsActive</c> are not compared.
    /// </remarks>
    /// <param name="policy">The policy to check.</param>
    /// <param name="other">The policy to compare against.</param>
    /// <returns>true if <paramref name="policy"/> is strictly more restrictive than <paramref name="other"/>; otherwise, false.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="policy"/> or <paramref name="other"/> is null.</exception>
    public static bool IsMoreRestrictiveThan(this DataIsolationPolicy policy, DataIsolationPolicy other)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(other);

        var policyTenants = GetCrossTenantSet(policy);
        var otherTenants = GetCrossTenantSet(other);
        var policyDenied = new HashSet<string>(policy.GetDeniedFields(), StringComparer.OrdinalIgnoreCase);
        var otherDenied = new HashSet<string>(other.GetDeniedFields(), StringComparer.OrdinalIgnoreCase);
        var policyAllowed = new HashSet<string>(policy.GetAllowedFields(), StringComparer.OrdinalIgnoreCase);
        var otherAllowed = new HashSet<string>(other.GetAllowedFields(), StringComparer.OrdinalIgnoreCase);

        // Cross-tenant: fewer allowed tenants is more restrictive.
        var tenantsNoMoreAccess = policyTenants.IsSubsetOf(otherTenants);
        var tenantsLessAccess = policyTenants.IsProperSubsetOf(otherTenants);

        // Denied: more denied fields is more restrictive.
        var deniedNoMoreAccess = policyDenied.IsSupersetOf(otherDenied);
        var deniedLessAccess = policyDenied.IsProperSupersetOf(otherDenied);

        // Allowed: an empty list allows everything, so any non-empty list is more restrictive than none.
        bool allowedNoMoreAccess;
        bool allowedLessAccess;
        if (otherAllowed.Count == 0)
        {
            allowedNoMoreAccess = true;
            allowedLessAccess = policyAllowed.Count > 0;
        }
        else
        {
            allowedNoMoreAccess = policyAllowed.Count > 0 && policyAllowed.IsSubsetOf(otherAllowed);
            allowedLessAccess = allowedNoMoreAccess && policyAllowed.IsProperSubsetOf(otherAllowed);
        }

        var noMoreAccess = tenantsNoMoreAccess && deniedNoMoreAccess && allowedNoMoreAccess;
        var lessAccess = tenantsLessAccess || deniedLessAccess || allowedLessAccess;

        return noMoreAccess && lessAccess;
    }

    /// <summary>
    /// Gets the tenant identifiers a policy grants cross-tenant access to, mirroring
    /// <see cref="DataIsolationPolicy.IsCrossTenantAccessAllowed(Guid)"/>.
    /// </summary>
    /// <param name="policy">The policy to read.</param>
    /// <returns>The set of tenant identifiers allowed; empty for Strict policies or when none are configured.</returns>
    private static HashSet<Guid> GetCrossTenantSet(DataIsolationPolicy policy)
    {
        var tenants = new HashSet<Guid>();
        if (policy.PolicyType == DataIsolationPolicyType.Strict || string.IsNullOrWhiteSpace(policy.AllowedCrossTenantAccess))
            return tenants;

        foreach (var part in policy.AllowedCrossTenantAccess.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Guid.TryParse(part.Trim(), out var tenantId))
                tenants.Add(tenantId);
        }

        return tenants;
    }
}
