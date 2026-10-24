#nullable enable

using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TenantIsolation.Data;
using TenantIsolation.Models;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="Repository{TEntity}"/> using an EF Core InMemory database.
/// Each test gets a fresh database; persistence is verified through a separate context.
/// </summary>
public class RepositoryTests
{
    private readonly DbContextOptions<TenantDbContext> _options;
    private readonly TestOrganizationRepository _sut;

    public RepositoryTests()
    {
        _options = new DbContextOptionsBuilder<TenantDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var mockFactory = new Mock<ITenantDbContextFactory<TenantDbContext>>();
        mockFactory.Setup(f => f.Create()).Returns(() => new TenantDbContext(_options));

        _sut = new TestOrganizationRepository(mockFactory.Object);
    }

    [Fact]
    public async Task GetByIdAsync_ReturnsEntity_WhenExists_AndNull_WhenMissing()
    {
        var seeded = (await SeedAsync("Acme")).Single();

        var found = await _sut.GetByIdAsync(seeded.Id);
        var missing = await _sut.GetByIdAsync(Guid.Empty);

        found.Should().NotBeNull();
        found!.Name.Should().Be("Acme");
        missing.Should().BeNull();
    }

    [Fact]
    public async Task GetAllAsync_ReturnsEmptyList_ThenAllSeededEntities()
    {
        var empty = await _sut.GetAllAsync();
        await SeedAsync("Acme", "Globex", "Initech");

        var all = await _sut.GetAllAsync();

        empty.Should().BeEmpty();
        all.Should().HaveCount(3);
    }

    [Fact]
    public async Task GetPagedAsync_ReturnsRequestedPage_AndTotalIndependentOfPage()
    {
        await SeedAsync("A", "B", "C", "D", "E");

        var firstPage = await _sut.GetPagedAsync(1, 2);
        var lastPage = await _sut.GetPagedAsync(3, 2);
        var beyondEnd = await _sut.GetPagedAsync(10, 2);

        firstPage.items.Should().HaveCount(2);
        firstPage.total.Should().Be(5);
        lastPage.items.Should().HaveCount(1);
        lastPage.total.Should().Be(5);
        beyondEnd.items.Should().BeEmpty();
        beyondEnd.total.Should().Be(5);
    }

    [Fact]
    public async Task FindAsync_AndFindFirstAsync_FilterByPredicate_AndNull_WhenNoMatch()
    {
        await SeedAsync("Acme", "Apex", "Globex");

        var matches = await _sut.FindAsync(o => o.Name.StartsWith("A"));
        var first = await _sut.FindFirstAsync(o => o.Name == "Globex");
        var noMatch = await _sut.FindFirstAsync(o => o.Name == "Nope");

        matches.Should().HaveCount(2);
        first!.Name.Should().Be("Globex");
        noMatch.Should().BeNull();
    }

    [Fact]
    public async Task FindAsync_AndFindFirstAsync_WithNullPredicate_ThrowArgumentNullException()
    {
        Func<Task> find = () => _sut.FindAsync(null!);
        Func<Task> findFirst = () => _sut.FindFirstAsync(null!);

        await find.Should().ThrowAsync<ArgumentNullException>();
        await findFirst.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task AddAsync_AndAddRangeAsync_PersistEntities_AndRejectNullInput()
    {
        var added = await _sut.AddAsync(NewOrganization("Solo"));
        var range = await _sut.AddRangeAsync(new[] { NewOrganization("Pair1"), NewOrganization("Pair2") });
        var emptyRange = await _sut.AddRangeAsync(Array.Empty<Organization>());

        await using var verify = new TenantDbContext(_options);
        var persisted = await verify.Organizations.CountAsync();

        added.Name.Should().Be("Solo");
        range.Should().HaveCount(2);
        emptyRange.Should().BeEmpty();
        persisted.Should().Be(3);

        Func<Task> addNull = () => _sut.AddAsync(null!);
        Func<Task> addRangeNull = () => _sut.AddRangeAsync(null!);
        await addNull.Should().ThrowAsync<ArgumentNullException>();
        await addRangeNull.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task UpdateAsync_PersistsChanges_AndDeleteAsync_RemovesOnlyExistingEntities()
    {
        var org = (await SeedAsync("Original")).Single();

        org.Name = "Renamed";
        var updated = await _sut.UpdateAsync(org);
        var deletedById = await _sut.DeleteAsync(org.Id);
        var deletedAgain = await _sut.DeleteAsync(org.Id);

        await using var verify = new TenantDbContext(_options);
        var remaining = await verify.Organizations.CountAsync();

        updated.Name.Should().Be("Renamed");
        deletedById.Should().BeTrue();
        deletedAgain.Should().BeFalse();
        remaining.Should().Be(0);
    }

    [Fact]
    public async Task DeleteAsync_ByEntity_RemovesEntity_AndNullThrows()
    {
        var org = (await SeedAsync("Doomed")).Single();

        var deleted = await _sut.DeleteAsync(org);
        Func<Task> deleteNull = () => _sut.DeleteAsync((Organization)null!);

        await using var verify = new TenantDbContext(_options);
        var remaining = await verify.Organizations.CountAsync();

        deleted.Should().BeTrue();
        remaining.Should().Be(0);
        await deleteNull.Should().ThrowAsync<ArgumentNullException>();
    }

    private async Task<List<Organization>> SeedAsync(params string[] names)
    {
        var entities = names.Select(NewOrganization).ToList();
        var result = await _sut.AddRangeAsync(entities);
        return result.ToList();
    }

    private static Organization NewOrganization(string name) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = Guid.NewGuid(),
        Name = name,
        ContactEmail = $"{name.ToLowerInvariant()}@example.com"
    };

    private sealed class TestOrganizationRepository : Repository<Organization>
    {
        public TestOrganizationRepository(ITenantDbContextFactory<TenantDbContext> contextFactory)
            : base(contextFactory)
        {
        }
    }
}
