#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Configuration;
using TenantIsolation.Constants;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Verifies that a misconfigured host fails at startup with <see cref="OptionsValidationException"/>
/// (fail-fast) rather than at the first request.
/// </summary>
public sealed class TenantResolutionOptionsStartupValidationTests
{
    /// <summary>
    /// Builds a host with the tenant isolation framework (in-memory DB) and the given extra registrations.
    /// The host is not started; callers start it to exercise <c>ValidateOnStart</c>.
    /// </summary>
    private static IHost BuildHost(Action<IServiceCollection> configure)
    {
        return new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddTenantIsolationInMemory("TenantResolutionOptionsStartupValidationTests");
                // TenantStoreOptions requires a store source; supply one so these tests isolate tenant resolution.
                services.Configure<TenantStoreOptions>(o => o.ConnectionString = "Server=.;Database=Tenants;");
                configure(services);
            })
            .Build();
    }

    private static void RegisterTenantStore(IServiceCollection services)
    {
        services.AddSingleton(Mock.Of<IDynamicTenantStore>());
    }

    [Fact]
    public async Task StartAsync_ValidConfigurationWithStoreRegistered_StartsSuccessfully()
    {
        using var host = BuildHost(RegisterTenantStore);

        var act = () => host.StartAsync();

        await act.Should().NotThrowAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task StartAsync_NoTenantStoreRegistered_ThrowsOptionsValidationExceptionNamingDynamicTenantStore()
    {
        using var host = BuildHost(_ => { });

        var act = () => host.StartAsync();

        var exception = await act.Should().ThrowAsync<OptionsValidationException>();
        exception.Which.Message.Should().Contain("IDynamicTenantStore");
    }

    [Fact]
    public async Task StartAsync_EmptyResolutionStrategies_ThrowsOptionsValidationExceptionNamingResolutionStrategies()
    {
        using var host = BuildHost(services =>
        {
            RegisterTenantStore(services);
            services.Configure<TenantResolutionOptions>(o => o.ResolutionStrategies = new List<TenantResolutionStrategy>());
        });

        var act = () => host.StartAsync();

        var exception = await act.Should().ThrowAsync<OptionsValidationException>();
        exception.Which.Message.Should().Contain("ResolutionStrategies");
    }

    [Fact]
    public async Task StartAsync_HeaderStrategyWithEmptyHeaderName_ThrowsOptionsValidationExceptionNamingHeaderName()
    {
        using var host = BuildHost(services =>
        {
            RegisterTenantStore(services);
            services.Configure<TenantResolutionOptions>(o =>
            {
                o.ResolutionStrategies = new List<TenantResolutionStrategy> { TenantResolutionStrategy.Header };
                o.HeaderName = string.Empty;
            });
        });

        var act = () => host.StartAsync();

        var exception = await act.Should().ThrowAsync<OptionsValidationException>();
        exception.Which.Message.Should().Contain("HeaderName");
    }

    [Fact]
    public async Task StartAsync_DefaultStrategyNotLast_ThrowsOptionsValidationExceptionNamingResolutionStrategies()
    {
        using var host = BuildHost(services =>
        {
            RegisterTenantStore(services);
            services.Configure<TenantResolutionOptions>(o =>
            {
                o.ResolutionStrategies = new List<TenantResolutionStrategy>
                {
                    TenantResolutionStrategy.Default,
                    TenantResolutionStrategy.Subdomain
                };
            });
        });

        var act = () => host.StartAsync();

        var exception = await act.Should().ThrowAsync<OptionsValidationException>();
        exception.Which.Message.Should().Contain("ResolutionStrategies");
    }
}
