#nullable enable

using System;
using System.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TenantIsolation.Configuration;
using TenantIsolation.Models;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

public sealed class UsageMeteringOptionsTests
{
    [Fact]
    public void Defaults_AreExpected()
    {
        // Arrange & Act
        var options = new UsageMeteringOptions();

        // Assert
        options.WarningThresholdPercent.Should().Be(80);
        options.DefaultPeriod.Should().Be(UsagePeriod.Monthly);
        options.ThrowOnQuotaExceeded.Should().BeFalse();
        options.MaxMetricsPerTenant.Should().Be(500);
    }

    [Fact]
    public void AddTenantUsageMetering_Configure_RegistersConfiguredOptionsAndSingletonService()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        var result = services.AddTenantUsageMetering(o =>
        {
            o.WarningThresholdPercent = 90;
            o.DefaultPeriod = UsagePeriod.Daily;
            o.ThrowOnQuotaExceeded = true;
            o.MaxMetricsPerTenant = 0;
        });

        // Assert
        result.Should().BeSameAs(services);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<UsageMeteringOptions>();
        options.WarningThresholdPercent.Should().Be(90);
        options.DefaultPeriod.Should().Be(UsagePeriod.Daily);
        options.ThrowOnQuotaExceeded.Should().BeTrue();
        options.MaxMetricsPerTenant.Should().Be(0);
        services.Count(d => d.ServiceType == typeof(ITenantUsageMeteringService)
            && d.Lifetime == ServiceLifetime.Singleton).Should().Be(1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void AddTenantUsageMetering_ThresholdAtBoundary_IsAccepted(int threshold)
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        var act = () => services.AddTenantUsageMetering(o => o.WarningThresholdPercent = threshold);

        // Assert
        act.Should().NotThrow();
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<UsageMeteringOptions>().WarningThresholdPercent.Should().Be(threshold);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void AddTenantUsageMetering_ThresholdOutOfRange_Throws(int threshold)
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        var act = () => services.AddTenantUsageMetering(o => o.WarningThresholdPercent = threshold);

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("WarningThresholdPercent");
    }

    [Fact]
    public void AddTenantUsageMetering_NegativeMaxMetrics_Throws()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        var act = () => services.AddTenantUsageMetering(o => o.MaxMetricsPerTenant = -1);

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxMetricsPerTenant");
    }

    [Fact]
    public void AddTenantUsageMetering_NullArguments_ThrowArgumentNullException()
    {
        // Arrange
        IServiceCollection services = null!;
        var validServices = new ServiceCollection();

        // Act & Assert
        var noArgs = () => services.AddTenantUsageMetering();
        noArgs.Should().Throw<ArgumentNullException>();

        var nullConfigure = () => validServices.AddTenantUsageMetering(null!);
        nullConfigure.Should().Throw<ArgumentNullException>();

        var generic = () => services.AddTenantUsageMetering<TenantUsageMeteringService>();
        generic.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void AddTenantUsageMetering_Generic_RegistersImplementationWithDefaultOptions()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        var result = services.AddTenantUsageMetering<TenantUsageMeteringService>();

        // Assert
        result.Should().BeSameAs(services);
        services.Count(d => d.ServiceType == typeof(ITenantUsageMeteringService)
            && d.ImplementationType == typeof(TenantUsageMeteringService)
            && d.Lifetime == ServiceLifetime.Singleton).Should().Be(1);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<UsageMeteringOptions>().WarningThresholdPercent.Should().Be(80);
    }
}
