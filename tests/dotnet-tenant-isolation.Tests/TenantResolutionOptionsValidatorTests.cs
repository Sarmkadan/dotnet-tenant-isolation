#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Configuration;
using TenantIsolation.Constants;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="TenantResolutionOptionsValidator"/>.
/// </summary>
public sealed class TenantResolutionOptionsValidatorTests
{
    private readonly Mock<IServiceProviderIsService> _mockServiceProviderIsService;
    private readonly TenantResolutionOptionsValidator _sut;

    public TenantResolutionOptionsValidatorTests()
    {
        _mockServiceProviderIsService = new Mock<IServiceProviderIsService>();
        _mockServiceProviderIsService
            .Setup(s => s.IsService(typeof(IDynamicTenantStore)))
            .Returns(true);

        _sut = new TenantResolutionOptionsValidator(_mockServiceProviderIsService.Object);
    }

    [Fact]
    public void Validate_DefaultOptionsWithStoreRegistered_Succeeds()
    {
        var result = _sut.Validate(null, TenantResolutionOptions.CreateDefault());

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_EmptyResolutionStrategies_FailsNamingResolutionStrategies()
    {
        var options = new TenantResolutionOptions { ResolutionStrategies = new List<TenantResolutionStrategy>() };

        var result = _sut.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle(f => f.Contains("ResolutionStrategies", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_NullResolutionStrategies_FailsNamingResolutionStrategies()
    {
        var options = new TenantResolutionOptions { ResolutionStrategies = null! };

        var result = _sut.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("ResolutionStrategies", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_UndefinedStrategyValue_FailsNamingResolutionStrategies()
    {
        var options = new TenantResolutionOptions
        {
            ResolutionStrategies = new List<TenantResolutionStrategy> { (TenantResolutionStrategy)999 }
        };

        var result = _sut.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("ResolutionStrategies", StringComparison.Ordinal) && f.Contains("999", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_DefaultStrategyNotLast_FailsNamingResolutionStrategies()
    {
        var options = new TenantResolutionOptions
        {
            ResolutionStrategies = new List<TenantResolutionStrategy>
            {
                TenantResolutionStrategy.Default,
                TenantResolutionStrategy.Header
            }
        };

        var result = _sut.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("ResolutionStrategies", StringComparison.Ordinal) && f.Contains("Default", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_HeaderStrategyWithEmptyHeaderName_FailsNamingHeaderName()
    {
        var options = new TenantResolutionOptions
        {
            ResolutionStrategies = new List<TenantResolutionStrategy> { TenantResolutionStrategy.Header },
            HeaderName = string.Empty
        };

        var result = _sut.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle(f => f.Contains("HeaderName", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_HeaderStrategyWithWhitespaceHeaderName_FailsNamingHeaderName()
    {
        var options = new TenantResolutionOptions
        {
            ResolutionStrategies = new List<TenantResolutionStrategy> { TenantResolutionStrategy.Header },
            HeaderName = "   "
        };

        var result = _sut.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("HeaderName", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_EmptyHeaderNameWithoutHeaderStrategy_Succeeds()
    {
        var options = new TenantResolutionOptions
        {
            ResolutionStrategies = new List<TenantResolutionStrategy> { TenantResolutionStrategy.Subdomain },
            HeaderName = string.Empty
        };

        var result = _sut.Validate(null, options);

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_MismatchedDefaultTenantSlug_FailsNamingDefaultTenantSlug()
    {
        var options = new TenantResolutionOptions
        {
            DefaultTenantId = Guid.NewGuid(),
            DefaultTenantSlug = "not-the-same-as-the-id"
        };

        var result = _sut.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("DefaultTenantSlug", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_NoTenantStoreRegistered_FailsNamingDynamicTenantStore()
    {
        _mockServiceProviderIsService
            .Setup(s => s.IsService(typeof(IDynamicTenantStore)))
            .Returns(false);

        var result = _sut.Validate(null, TenantResolutionOptions.CreateDefault());

        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle(f => f.Contains("IDynamicTenantStore", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_MultipleProblems_ReportsAllOfThem()
    {
        _mockServiceProviderIsService
            .Setup(s => s.IsService(typeof(IDynamicTenantStore)))
            .Returns(false);

        var options = new TenantResolutionOptions
        {
            ResolutionStrategies = new List<TenantResolutionStrategy> { TenantResolutionStrategy.Header },
            HeaderName = string.Empty
        };

        var result = _sut.Validate(null, options);

        result.Failures.Should().HaveCount(2);
        result.Failures.Should().Contain(f => f.Contains("HeaderName", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("IDynamicTenantStore", StringComparison.Ordinal));
    }

    [Fact]
    public void Constructor_NullServiceProviderIsService_ThrowsArgumentNullException()
    {
        var act = () => new TenantResolutionOptionsValidator(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
