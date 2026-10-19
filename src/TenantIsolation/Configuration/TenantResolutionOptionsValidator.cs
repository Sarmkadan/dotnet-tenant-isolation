#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TenantIsolation.Constants;
using TenantIsolation.Services;

namespace TenantIsolation.Configuration;

/// <summary>
/// Startup validator for <see cref="TenantResolutionOptions"/>, the options consumed by
/// <see cref="TenantResolutionService"/>. Registered with <c>ValidateOnStart</c> so that a
/// misconfigured host fails at boot with an <see cref="OptionsValidationException"/> that names
/// the offending property, instead of failing on the first request.
/// </summary>
public sealed class TenantResolutionOptionsValidator : IValidateOptions<TenantResolutionOptions>
{
    private readonly IServiceProviderIsService _serviceProviderIsService;

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantResolutionOptionsValidator"/> class.
    /// </summary>
    /// <param name="serviceProviderIsService">Used to check whether <see cref="IDynamicTenantStore"/> is registered
    /// without instantiating it.</param>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="serviceProviderIsService"/> is null.</exception>
    public TenantResolutionOptionsValidator(IServiceProviderIsService serviceProviderIsService)
    {
        ArgumentNullException.ThrowIfNull(serviceProviderIsService);

        _serviceProviderIsService = serviceProviderIsService;
    }

    /// <summary>
    /// Validates the <see cref="TenantResolutionOptions"/> instance and the tenant store registration.
    /// </summary>
    /// <param name="name">The options instance name being validated (unused; options are unnamed).</param>
    /// <param name="options">The options to validate.</param>
    /// <returns>A failure listing every problem found, or success if the configuration is valid.</returns>
    public ValidateOptionsResult Validate(string? name, TenantResolutionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var problems = new List<string>();

        ValidateResolutionStrategies(options, problems);
        ValidateHeaderName(options, problems);
        ValidateDefaultTenant(options, problems);
        ValidateTenantStoreRegistered(problems);

        return problems.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(problems);
    }

    private static void ValidateResolutionStrategies(TenantResolutionOptions options, List<string> problems)
    {
        if (options.ResolutionStrategies is null || options.ResolutionStrategies.Count == 0)
        {
            problems.Add("ResolutionStrategies must contain at least one tenant resolution strategy.");
            return;
        }

        foreach (var strategy in options.ResolutionStrategies)
        {
            if (!Enum.IsDefined(strategy))
            {
                problems.Add($"ResolutionStrategies contains an undefined value '{(int)strategy}'.");
            }
        }

        var defaultIndex = options.ResolutionStrategies.IndexOf(TenantResolutionStrategy.Default);
        if (defaultIndex >= 0 && defaultIndex != options.ResolutionStrategies.Count - 1)
        {
            problems.Add("ResolutionStrategies must have TenantResolutionStrategy.Default as its last entry.");
        }
    }

    private static void ValidateHeaderName(TenantResolutionOptions options, List<string> problems)
    {
        var headerStrategyEnabled = options.ResolutionStrategies?.Contains(TenantResolutionStrategy.Header) == true;
        if (headerStrategyEnabled && string.IsNullOrWhiteSpace(options.HeaderName))
        {
            problems.Add("HeaderName must be a non-empty header name when the Header resolution strategy is enabled.");
        }
    }

    private static void ValidateDefaultTenant(TenantResolutionOptions options, List<string> problems)
    {
        if (options.DefaultTenantId.HasValue &&
            options.DefaultTenantSlug is not null &&
            options.DefaultTenantSlug != options.DefaultTenantId.Value.ToString())
        {
            problems.Add("DefaultTenantSlug must match the slug representation of DefaultTenantId, or be null.");
        }
    }

    private void ValidateTenantStoreRegistered(List<string> problems)
    {
        if (!_serviceProviderIsService.IsService(typeof(IDynamicTenantStore)))
        {
            problems.Add(
                "No IDynamicTenantStore is registered. Register a tenant store (for example via " +
                "AddTenantIsolationPhase2Services) before starting tenant resolution.");
        }
    }
}
