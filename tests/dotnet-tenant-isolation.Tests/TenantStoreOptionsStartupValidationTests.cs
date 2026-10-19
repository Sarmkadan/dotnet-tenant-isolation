#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Configuration;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Verifies that <see cref="TenantStoreOptions"/> are bound from the <c>TenantIsolation:TenantStore</c>
/// section and that an invalid section fails the host at start (<c>ValidateOnStart</c>) rather than on first use.
/// </summary>
public sealed class TenantStoreOptionsStartupValidationTests
{
    /// <summary>
    /// Builds a host with the tenant isolation framework (in-memory DB), a mocked tenant store so
    /// <see cref="TenantResolutionOptionsValidator"/> passes, and the given configuration keys.
    /// The host is not started; callers start it to exercise <c>ValidateOnStart</c>.
    /// </summary>
    private static IHost BuildHost(params (string Key, string? Value)[] settings)
    {
        return new HostBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))))
            .ConfigureServices(services =>
            {
                services.AddTenantIsolationInMemory("TenantStoreOptionsStartupValidationTests");
                services.AddSingleton(Mock.Of<IDynamicTenantStore>());
            })
            .Build();
    }

    [Fact]
    public async Task StartAsync_ConnectionStringBoundFromSection_StartsSuccessfully()
    {
        using var host = BuildHost(("TenantIsolation:TenantStore:ConnectionString", "Server=.;Database=Tenants;"));

        var act = () => host.StartAsync();

        await act.Should().NotThrowAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task StartAsync_StaticTenantsBoundFromSection_StartsSuccessfully()
    {
        using var host = BuildHost(
            ("TenantIsolation:TenantStore:StaticTenants:0:Id", "tenant-a"),
            ("TenantIsolation:TenantStore:StaticTenants:1:Id", "tenant-b"));

        var act = () => host.StartAsync();

        await act.Should().NotThrowAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task StartAsync_AddTenantIsolationCalledTwice_BindsStaticTenantsOnce()
    {
        // Program.cs and test factories can both call AddTenantIsolation on one container; the
        // binder appends to lists, so the static tenant must not be bound twice.
        using var host = new HostBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TenantIsolation:TenantStore:StaticTenants:0:Id"] = "tenant-a"
            }))
            .ConfigureServices(services =>
            {
                services.AddTenantIsolationInMemory("TenantStoreOptionsStartupValidationTests_TwiceA");
                services.AddTenantIsolationInMemory("TenantStoreOptionsStartupValidationTests_TwiceB");
                services.AddSingleton(Mock.Of<IDynamicTenantStore>());
            })
            .Build();

        var act = () => host.StartAsync();

        await act.Should().NotThrowAsync();
        host.Services.GetRequiredService<IOptions<TenantStoreOptions>>().Value.StaticTenants
            .Should().ContainSingle().Which.Id.Should().Be("tenant-a");
        await host.StopAsync();
    }

    [Fact]
    public async Task StartAsync_NoStoreSourceConfigured_ThrowsOptionsValidationExceptionNamingTenantStore()
    {
        using var host = BuildHost();

        var act = () => host.StartAsync();

        var exception = await act.Should().ThrowAsync<OptionsValidationException>();
        exception.Which.Message.Should().Contain("TenantStore has no source configured");
    }

    [Fact]
    public async Task StartAsync_NegativeCacheDuration_ThrowsOptionsValidationExceptionNamingCacheDurationMinutes()
    {
        using var host = BuildHost(
            ("TenantIsolation:TenantStore:ConnectionString", "Server=.;Database=Tenants;"),
            ("TenantIsolation:TenantStore:CacheDurationMinutes", "-10"));

        var act = () => host.StartAsync();

        var exception = await act.Should().ThrowAsync<OptionsValidationException>();
        exception.Which.Message.Should().Contain("CacheDurationMinutes");
    }

    [Fact]
    public async Task StartAsync_EmptyStaticTenantId_ThrowsOptionsValidationExceptionNamingStaticTenants()
    {
        using var host = BuildHost(("TenantIsolation:TenantStore:StaticTenants:0:Id", ""));

        var act = () => host.StartAsync();

        var exception = await act.Should().ThrowAsync<OptionsValidationException>();
        exception.Which.Message.Should().Contain("StaticTenants[0].Id");
    }

    [Fact]
    public async Task StartAsync_DuplicateStaticTenantIds_ThrowsOptionsValidationExceptionNamingDuplicateId()
    {
        using var host = BuildHost(
            ("TenantIsolation:TenantStore:StaticTenants:0:Id", "tenant-a"),
            ("TenantIsolation:TenantStore:StaticTenants:1:Id", "tenant-a"));

        var act = () => host.StartAsync();

        var exception = await act.Should().ThrowAsync<OptionsValidationException>();
        exception.Which.Message.Should().Contain("duplicate tenant id 'tenant-a'");
    }
}
