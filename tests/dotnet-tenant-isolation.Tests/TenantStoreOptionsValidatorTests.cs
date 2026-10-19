#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using FluentAssertions;
using Microsoft.Extensions.Options;
using TenantIsolation.Configuration;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="TenantStoreOptionsValidator"/>, one case per invalid configuration.
/// </summary>
public class TenantStoreOptionsValidatorTests
{
    private readonly TenantStoreOptionsValidator _sut = new();

    private static TenantStoreOptions ValidWithConnectionString() => new()
    {
        ConnectionString = "Server=.;Database=TenantIsolation;Trusted_Connection=true;"
    };

    private static TenantStoreOptions ValidWithStaticTenants(params string?[] ids) => new()
    {
        StaticTenants = ids.Select(id => new StaticTenantOptions { Id = id }).ToList()
    };

    [Fact]
    public void Validate_ConnectionStringConfigured_Succeeds()
    {
        var result = _sut.Validate(null, ValidWithConnectionString());

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_StaticTenantsConfigured_Succeeds()
    {
        var result = _sut.Validate(null, ValidWithStaticTenants("tenant-a", "tenant-b"));

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_ZeroCacheDuration_Succeeds()
    {
        var options = ValidWithConnectionString();
        options.CacheDurationMinutes = 0;

        var result = _sut.Validate(null, options);

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_NoSourceConfigured_FailsNamingConnectionStringAndStaticTenants()
    {
        var result = _sut.Validate(null, new TenantStoreOptions());

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle()
            .Which.Should().Contain("ConnectionString").And.Contain("StaticTenants");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_BlankConnectionStringAndNoStaticTenants_FailsAsNoSource(string connectionString)
    {
        var result = _sut.Validate(null, new TenantStoreOptions { ConnectionString = connectionString });

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle().Which.Should().Contain("no source configured");
    }

    [Fact]
    public void Validate_NegativeCacheDuration_FailsNamingCacheDurationMinutes()
    {
        var options = ValidWithConnectionString();
        options.CacheDurationMinutes = -1;

        var result = _sut.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle().Which.Should().Contain("CacheDurationMinutes").And.Contain("-1");
    }

    [Fact]
    public void Validate_StaticTenantWithNullId_FailsNamingIndex()
    {
        var result = _sut.Validate(null, ValidWithStaticTenants("tenant-a", null));

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle().Which.Should().Contain("StaticTenants[1].Id");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_StaticTenantWithEmptyOrWhitespaceId_FailsNamingIndex(string id)
    {
        var result = _sut.Validate(null, ValidWithStaticTenants(id));

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle().Which.Should().Contain("StaticTenants[0].Id");
    }

    [Fact]
    public void Validate_DuplicateStaticTenantIds_FailsNamingDuplicateId()
    {
        var result = _sut.Validate(null, ValidWithStaticTenants("tenant-a", "tenant-b", "tenant-a"));

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle().Which.Should().Contain("duplicate tenant id 'tenant-a'");
    }

    [Fact]
    public void Validate_DuplicateStaticTenantIdsDifferingOnlyByCase_Fails()
    {
        var result = _sut.Validate(null, ValidWithStaticTenants("Tenant-A", "tenant-a"));

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle().Which.Should().Contain("duplicate tenant id");
    }

    [Fact]
    public void Validate_DuplicateIdRepeatedThreeTimes_ReportsItOnce()
    {
        var result = _sut.Validate(null, ValidWithStaticTenants("tenant-a", "tenant-a", "tenant-a"));

        result.Failures.Should().ContainSingle().Which.Should().Contain("duplicate tenant id 'tenant-a'");
    }

    [Fact]
    public void Validate_MultipleProblems_ReportsEachOne()
    {
        var options = new TenantStoreOptions
        {
            CacheDurationMinutes = -5,
            StaticTenants = [new StaticTenantOptions { Id = "" }]
        };

        var result = _sut.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().HaveCount(2);
        result.Failures.Should().Contain(f => f.Contains("CacheDurationMinutes"));
        result.Failures.Should().Contain(f => f.Contains("StaticTenants[0].Id"));
    }

    [Fact]
    public void Validate_NullOptions_ThrowsArgumentNullException()
    {
        var act = () => _sut.Validate(null, null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
