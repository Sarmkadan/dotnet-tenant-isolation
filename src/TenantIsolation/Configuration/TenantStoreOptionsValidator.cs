#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Options;

namespace TenantIsolation.Configuration;

/// <summary>
/// Startup validator for <see cref="TenantStoreOptions"/>. Registered with <c>ValidateOnStart</c> so that a
/// host with no tenant source, a negative cache duration, or duplicate static tenant ids fails at boot with an
/// <see cref="OptionsValidationException"/> naming every problem.
/// </summary>
public sealed class TenantStoreOptionsValidator : IValidateOptions<TenantStoreOptions>
{
    /// <summary>
    /// Validates the <see cref="TenantStoreOptions"/> instance.
    /// </summary>
    /// <param name="name">The options instance name being validated (unused; options are unnamed).</param>
    /// <param name="options">The options to validate.</param>
    /// <returns>A failure listing every problem found, or success if the configuration is valid.</returns>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="options"/> is null.</exception>
    public ValidateOptionsResult Validate(string? name, TenantStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var problems = new List<string>();

        ValidateStoreSource(options, problems);
        ValidateCacheDuration(options, problems);
        ValidateStaticTenants(options, problems);

        return problems.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(problems);
    }

    private static void ValidateStoreSource(TenantStoreOptions options, List<string> problems)
    {
        var hasConnectionString = !string.IsNullOrWhiteSpace(options.ConnectionString);
        var hasStaticTenants = options.StaticTenants.Count > 0;

        if (!hasConnectionString && !hasStaticTenants)
        {
            problems.Add(
                "TenantStore has no source configured. Set TenantIsolation:TenantStore:ConnectionString " +
                "or add at least one entry to TenantIsolation:TenantStore:StaticTenants.");
        }
    }

    private static void ValidateCacheDuration(TenantStoreOptions options, List<string> problems)
    {
        if (options.CacheDurationMinutes < 0)
        {
            problems.Add(
                $"CacheDurationMinutes must be zero or greater, but was {options.CacheDurationMinutes}.");
        }
    }

    private static void ValidateStaticTenants(TenantStoreOptions options, List<string> problems)
    {
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reportedDuplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < options.StaticTenants.Count; i++)
        {
            var id = options.StaticTenants[i]?.Id;

            if (string.IsNullOrWhiteSpace(id))
            {
                problems.Add($"StaticTenants[{i}].Id must be a non-empty tenant id.");
                continue;
            }

            // Report each duplicated id once, however many times it repeats.
            if (!seenIds.Add(id) && reportedDuplicates.Add(id))
            {
                problems.Add($"StaticTenants contains duplicate tenant id '{id}'. Tenant ids must be unique.");
            }
        }
    }
}
