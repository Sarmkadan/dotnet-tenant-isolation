#nullable enable

using FluentAssertions;
using TenantIsolation.Configuration;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="UsageMeteringOptionsValidation"/> covering validation of
/// <see cref="UsageMeteringOptions"/> values, boundary handling and error reporting.
/// </summary>
public class UsageMeteringOptionsValidationTests
{
    [Fact]
    public void Validate_DefaultOptions_ReturnsNoProblems()
    {
        var options = new UsageMeteringOptions();

        options.Validate().Should().BeEmpty();
        options.IsValid().Should().BeTrue();
        var act = () => options.EnsureValid();
        act.Should().NotThrow();
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(100, 0)]
    [InlineData(50, 1)]
    [InlineData(80, int.MaxValue)]
    public void Validate_BoundaryValues_AreAccepted(int warningThreshold, int maxMetrics)
    {
        var options = new UsageMeteringOptions
        {
            WarningThresholdPercent = warningThreshold,
            MaxMetricsPerTenant = maxMetrics
        };

        UsageMeteringOptionsValidation.Validate(options).Should().BeEmpty();
        UsageMeteringOptionsValidation.IsValid(options).Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Validate_WarningThresholdOutOfRange_ReportsProblemWithActualValue(int warningThreshold)
    {
        var options = new UsageMeteringOptions { WarningThresholdPercent = warningThreshold };

        var problems = options.Validate();

        problems.Should().ContainSingle()
            .Which.Should().Be($"WarningThresholdPercent must be between 1 and 100 (actual: {warningThreshold}).");
        options.IsValid().Should().BeFalse();
    }

    [Fact]
    public void Validate_NegativeMaxMetrics_AndBadThreshold_ReportsBothProblemsInOrder()
    {
        var options = new UsageMeteringOptions
        {
            WarningThresholdPercent = -5,
            MaxMetricsPerTenant = -1
        };

        var problems = options.Validate();

        problems.Should().HaveCount(2);
        problems[0].Should().Be("WarningThresholdPercent must be between 1 and 100 (actual: -5).");
        problems[1].Should().Be("MaxMetricsPerTenant cannot be negative (actual: -1).");
        options.IsValid().Should().BeFalse();
    }

    [Fact]
    public void EnsureValid_InvalidOptions_ThrowsArgumentExceptionListingAllProblems()
    {
        var options = new UsageMeteringOptions
        {
            WarningThresholdPercent = 200,
            MaxMetricsPerTenant = -10
        };

        var act = () => options.EnsureValid();

        act.Should().Throw<ArgumentException>()
            .WithParameterName("value")
            .WithMessage("*WarningThresholdPercent must be between 1 and 100 (actual: 200).*")
            .WithMessage("*MaxMetricsPerTenant cannot be negative (actual: -10).*");
    }

    [Fact]
    public void Validate_NullOptions_ThrowsArgumentNullException()
    {
        var act = () => UsageMeteringOptionsValidation.Validate(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("value");
    }

    [Fact]
    public void EnsureValid_NullOptions_ThrowsArgumentNullException()
    {
        var act = () => UsageMeteringOptionsValidation.EnsureValid(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("value");
    }

    [Fact]
    public void IsValid_NullOptions_ReturnsFalseWithoutThrowing()
    {
        // IsValid accepts a nullable receiver: a null instance is reported as invalid, not as an error.
        var result = UsageMeteringOptionsValidation.IsValid(null);

        result.Should().BeFalse();
    }
}
