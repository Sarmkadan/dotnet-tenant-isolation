#nullable enable

using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TenantIsolation.Data;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="OrganizationRepositoryValidation"/>.
/// </summary>
public class OrganizationRepositoryValidationTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private static OrganizationRepository CreateRepository()
    {
        // The Repository constructor touches Context, so the factory must return a real context.
        var options = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var mockFactory = new Mock<ITenantDbContextFactory<TenantDbContext>>();
        mockFactory.Setup(f => f.Create()).Returns(() => new TenantDbContext(options));
        return new OrganizationRepository(mockFactory.Object);
    }

    [Fact]
    public void InstanceValidation_WithValidRepository_ReportsNoProblems()
    {
        var repository = CreateRepository();

        OrganizationRepositoryValidation.Validate(repository).Should().BeEmpty();
        OrganizationRepositoryValidation.IsValid(repository).Should().BeTrue();
        var ensure = () => OrganizationRepositoryValidation.EnsureValid(repository);
        ensure.Should().NotThrow();
    }

    [Fact]
    public void InstanceValidation_WithNullRepository_ThrowsArgumentNullException()
    {
        OrganizationRepository? repository = null;

        var validate = () => OrganizationRepositoryValidation.Validate(repository);
        var isValid = () => OrganizationRepositoryValidation.IsValid(repository);
        var ensure = () => OrganizationRepositoryValidation.EnsureValid(repository);

        validate.Should().Throw<ArgumentNullException>();
        isValid.Should().Throw<ArgumentNullException>();
        ensure.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ValidateGetBySlugAsync_ReportsEmptyTenantAndBlankSlug_AndAcceptsSlugAtLengthBoundary()
    {
        OrganizationRepositoryValidation.ValidateGetBySlugAsync(Guid.Empty, " ")
            .Should().Equal("Tenant ID cannot be empty", "Slug cannot be null or whitespace");

        OrganizationRepositoryValidation.ValidateGetBySlugAsync(TenantId, new string('a', 100))
            .Should().BeEmpty();
        OrganizationRepositoryValidation.ValidateGetBySlugAsync(TenantId, new string('a', 101))
            .Should().Equal("Slug cannot exceed 100 characters");
    }

    [Fact]
    public void TenantOnlyValidators_RejectEmptyGuid_AndAcceptValidGuid()
    {
        OrganizationRepositoryValidation.ValidateGetActiveOrganizationsAsync(Guid.Empty)
            .Should().Equal("Tenant ID cannot be empty");
        OrganizationRepositoryValidation.ValidateGetOrganizationCountAsync(Guid.Empty)
            .Should().Equal("Tenant ID cannot be empty");
        OrganizationRepositoryValidation.ValidateGetWithUsersAsync(Guid.Empty)
            .Should().Equal("Organization ID cannot be empty");

        OrganizationRepositoryValidation.ValidateGetActiveOrganizationsAsync(TenantId).Should().BeEmpty();
        OrganizationRepositoryValidation.ValidateGetOrganizationCountAsync(TenantId).Should().BeEmpty();
        OrganizationRepositoryValidation.ValidateGetWithUsersAsync(TenantId).Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "Industry cannot be null or whitespace")]
    [InlineData("   ", "Industry cannot be null or whitespace")]
    public void ValidateGetByIndustryAsync_RejectsBlankIndustry(string industry, string expected)
    {
        OrganizationRepositoryValidation.ValidateGetByIndustryAsync(TenantId, industry)
            .Should().Equal(expected);
    }

    [Fact]
    public void ValidateGetByIndustryAsync_RejectsIndustryOverLengthLimit()
    {
        OrganizationRepositoryValidation.ValidateGetByIndustryAsync(TenantId, new string('i', 101))
            .Should().Equal("Industry cannot exceed 100 characters");
    }

    [Theory]
    [InlineData("U", "Country code must be exactly 2 characters (ISO 3166-1 alpha-2)")]
    [InlineData("USA", "Country code must be exactly 2 characters (ISO 3166-1 alpha-2)")]
    [InlineData("U1", "Country code must contain only letters")]
    [InlineData(" ", "Country code cannot be null or whitespace")]
    public void ValidateGetByCountryAsync_ReportsMalformedCountryCode(string countryCode, string expected)
    {
        OrganizationRepositoryValidation.ValidateGetByCountryAsync(TenantId, countryCode)
            .Should().Equal(expected);
    }

    [Fact]
    public void ValidateGetByCountryAsync_AcceptsTwoLetterCode()
    {
        OrganizationRepositoryValidation.ValidateGetByCountryAsync(TenantId, "US").Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateSearchAsync_RejectsBlankQuery_AndCollectsEmptyTenantProblem(string query)
    {
        OrganizationRepositoryValidation.ValidateSearchAsync(TenantId, query)
            .Should().Equal("Search query cannot be null or whitespace");
        OrganizationRepositoryValidation.ValidateSearchAsync(Guid.Empty, query)
            .Should().Equal("Tenant ID cannot be empty", "Search query cannot be null or whitespace");
    }
}
