#nullable enable

using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TenantIsolation.Data;
using TenantIsolation.Models;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="OrganizationRepository"/> using an EF Core InMemory database (fresh per test).
/// </summary>
public class OrganizationRepositoryTests
{
    private readonly DbContextOptions<TenantDbContext> _options = new DbContextOptionsBuilder<TenantDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private readonly OrganizationRepository _sut;

    public OrganizationRepositoryTests()
    {
        var mockFactory = new Mock<ITenantDbContextFactory<TenantDbContext>>();
        mockFactory.Setup(f => f.Create()).Returns(() => new TenantDbContext(_options));
        _sut = new OrganizationRepository(mockFactory.Object);
    }

    [Fact]
    public async Task GetBySlugAsync_FindsInactiveOrg_WithinTenantOnly_AndSkipsSoftDeleted()
    {
        var tenant = Guid.NewGuid();
        await SeedAsync(
            NewOrg("Acme", tenant, slug: "acme", isActive: false),
            NewOrg("Globex", Guid.NewGuid(), slug: "globex"),
            NewOrg("Initech", tenant, slug: "initech", isDeleted: true));

        var inactive = await _sut.GetBySlugAsync(tenant, "acme");

        inactive!.Name.Should().Be("Acme");
        (await _sut.GetBySlugAsync(tenant, "globex")).Should().BeNull();
        (await _sut.GetBySlugAsync(tenant, "initech")).Should().BeNull();
    }

    [Fact]
    public async Task InvalidArguments_ThrowForEmptyTenantIdOrBlankStrings()
    {
        var tenant = Guid.NewGuid();
        Func<Task>[] calls =
        {
            () => _sut.GetBySlugAsync(tenant, null!),
            () => _sut.GetActiveOrganizationsAsync(Guid.Empty),
            () => _sut.GetWithUsersAsync(Guid.Empty),
            () => _sut.GetByIndustryAsync(Guid.Empty, "Tech"),
            () => _sut.GetByIndustryAsync(tenant, null!),
            () => _sut.GetByCountryAsync(tenant, ""),
            () => _sut.SearchAsync(Guid.Empty, "acme"),
            () => _sut.SearchAsync(tenant, null!),
            () => _sut.GetOrganizationCountAsync(Guid.Empty),
            () => _sut.IsSlugUniqueAsync(Guid.Empty, "acme"),
            () => _sut.IsSlugUniqueAsync(tenant, ""),
            () => _sut.GetOrganizationsWithUserCountAsync(Guid.Empty),
        };
        foreach (var call in calls)
            await call.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GetActiveOrganizationsAsync_ReturnsActiveUndeletedTenantOrgs_OrderedByName()
    {
        var tenant = Guid.NewGuid();
        await SeedAsync(
            NewOrg("Zeta", tenant),
            NewOrg("Alpha", tenant),
            NewOrg("Dormant", tenant, isActive: false),
            NewOrg("Removed", tenant, isDeleted: true),
            NewOrg("Other", Guid.NewGuid()));

        var active = await _sut.GetActiveOrganizationsAsync(tenant);

        active.Select(o => o.Name).Should().Equal("Alpha", "Zeta");
        (await _sut.GetActiveOrganizationsAsync(Guid.NewGuid())).Should().BeEmpty();
    }

    [Fact]
    public async Task GetWithUsersAsync_LoadsOnlyNonDeletedUsers_AndNullForMissingOrDeletedOrg()
    {
        var tenant = Guid.NewGuid();
        var acme = NewOrg("Acme", tenant);
        var removed = NewOrg("Removed", tenant, isDeleted: true);
        await SeedAsync(acme, removed);
        await SeedAsync(NewUser(tenant, acme.Id, "live@acme.test"), NewUser(tenant, acme.Id, "gone@acme.test", true));

        var loaded = await _sut.GetWithUsersAsync(acme.Id);

        loaded!.Users.Select(u => u.Email).Should().Equal("live@acme.test");
        (await _sut.GetWithUsersAsync(removed.Id)).Should().BeNull();
        (await _sut.GetWithUsersAsync(Guid.NewGuid())).Should().BeNull();
    }

    [Fact]
    public async Task GetByIndustryAsync_AndGetByCountryAsync_MatchExactValue_WithinTenant_AndActiveOnly()
    {
        var tenant = Guid.NewGuid();
        await SeedAsync(
            NewOrg("Acme", tenant, industry: "Tech", country: "UA"),
            NewOrg("Globex", tenant, industry: "Tech", country: "US", isActive: false),
            NewOrg("Initech", tenant, industry: "Finance", country: "UA"),
            NewOrg("Umbrella", Guid.NewGuid(), industry: "Tech", country: "UA"));

        var tech = await _sut.GetByIndustryAsync(tenant, "Tech");
        var ukraine = await _sut.GetByCountryAsync(tenant, "UA");

        tech.Select(o => o.Name).Should().Equal("Acme");
        ukraine.Select(o => o.Name).Should().BeEquivalentTo("Acme", "Initech");
        (await _sut.GetByIndustryAsync(tenant, "tech")).Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_MatchesNameEmailOrSlug_CaseInsensitively_AndSkipsDeleted()
    {
        var tenant = Guid.NewGuid();
        await SeedAsync(
            NewOrg("Acme Corp", tenant, slug: "acme-corp", email: "info@corp.test"),
            NewOrg("Globex", tenant, slug: "globex", email: "sales@ACME-partners.test"),
            NewOrg("Initech", tenant, slug: "acme-initech", email: "x@initech.test"),
            NewOrg("Umbrella", tenant, slug: "umbrella", email: "u@umbrella.test"),
            NewOrg("Acme Legacy", tenant, isDeleted: true),
            NewOrg("Acme Other", Guid.NewGuid()));

        var results = await _sut.SearchAsync(tenant, "AcMe");

        results.Select(o => o.Name).Should().Equal("Acme Corp", "Globex", "Initech");
        (await _sut.SearchAsync(tenant, "nomatch")).Should().BeEmpty();
    }

    [Fact]
    public async Task GetOrganizationCountAsync_CountsActiveOnly_AndIsSlugUniqueHonoursExcludeId()
    {
        var tenant = Guid.NewGuid();
        var acme = NewOrg("Acme", tenant, slug: "acme");
        await SeedAsync(
            acme,
            NewOrg("Beta", tenant, slug: "beta", isActive: false),
            NewOrg("Gone", tenant, slug: "gone", isDeleted: true),
            NewOrg("Elsewhere", Guid.NewGuid(), slug: "elsewhere"));

        (await _sut.GetOrganizationCountAsync(tenant)).Should().Be(1);
        (await _sut.IsSlugUniqueAsync(tenant, "acme")).Should().BeFalse();
        (await _sut.IsSlugUniqueAsync(tenant, "acme", acme.Id)).Should().BeTrue();
        (await _sut.IsSlugUniqueAsync(tenant, "gone")).Should().BeTrue();
        (await _sut.IsSlugUniqueAsync(tenant, "elsewhere")).Should().BeTrue();
    }

    [Fact]
    public async Task GetOrganizationsWithUserCountAsync_CountsNonDeletedUsers_IncludingInactiveOrgs()
    {
        var tenant = Guid.NewGuid();
        var acme = NewOrg("Acme", tenant);
        var dormant = NewOrg("Dormant", tenant, isActive: false);
        await SeedAsync(acme, dormant, NewOrg("Empty", tenant), NewOrg("Removed", tenant, isDeleted: true));
        await SeedAsync(
            NewUser(tenant, acme.Id, "a1@acme.test"),
            NewUser(tenant, acme.Id, "a2@acme.test"),
            NewUser(tenant, acme.Id, "a3@acme.test", true),
            NewUser(tenant, dormant.Id, "d1@dormant.test"));

        var rows = await _sut.GetOrganizationsWithUserCountAsync(tenant);

        rows.Should().HaveCount(3);
        UserCountFor(rows, "Acme").Should().Be(2);
        UserCountFor(rows, "Dormant").Should().Be(1);
        UserCountFor(rows, "Empty").Should().Be(0);
    }

    private static int UserCountFor(IEnumerable<dynamic> rows, string name) =>
        (int)rows.Single(r => (string)r.Organization.Name == name).UserCount;

    private async Task SeedAsync<T>(params T[] entities) where T : class
    {
        await using var db = new TenantDbContext(_options);
        db.Set<T>().AddRange(entities);
        await db.SaveChangesAsync();
    }

    private static Organization NewOrg(string name, Guid tenantId, string? slug = null, string? email = null,
        string? industry = null, string? country = null, bool isActive = true, bool isDeleted = false) => new()
    {
        Id = Guid.NewGuid(), TenantId = tenantId, Name = name, Industry = industry, CountryCode = country,
        Slug = slug ?? name.ToLowerInvariant(),
        ContactEmail = email ?? $"{name.ToLowerInvariant()}@example.com",
        IsActive = isActive, IsDeleted = isDeleted
    };

    private static User NewUser(Guid tenantId, Guid organizationId, string email, bool isDeleted = false) => new()
    {
        Id = Guid.NewGuid(), TenantId = tenantId, OrganizationId = organizationId,
        Email = email, FirstName = "First", LastName = "Last", IsDeleted = isDeleted
    };
}
