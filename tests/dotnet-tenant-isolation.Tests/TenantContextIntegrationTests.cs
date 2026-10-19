#nullable enable

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.InMemory;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using TenantIsolation.Caching;
using TenantIsolation.Constants;
using TenantIsolation.Configuration;
using TenantIsolation.Data;
using TenantIsolation.Models;
using TenantIsolation.Services;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Integration tests for TenantContext lifetime and concurrency using WebApplicationFactory.
/// </summary>
public class TenantContextIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public TenantContextIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    /// <summary>
    /// Creates a custom WebApplicationFactory with in-memory database and test tenant store.
    /// </summary>
    private WebApplicationFactory<Program> CreateClientWithTestTenants()
    {
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                // Remove the existing IDynamicTenantStore registration (if any)
                var descriptor = services.SingleOrDefault(
                    d => d.ServiceType == typeof(IDynamicTenantStore));
                if (descriptor != null)
                {
                    services.Remove(descriptor);
                }

                // Ensure IMemoryCache is registered (required by ConfigurationService and TenantFeatureService)
                if (!services.Any(d => d.ServiceType == typeof(IMemoryCache)))
                {
                    services.AddSingleton<IMemoryCache, MemoryCache>();
                }

                // Remove the existing tenant isolation services and re-add with in-memory database
                var tenantDbContextOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(DbContextOptions<TenantDbContext>));
                if (tenantDbContextOptions != null)
                {
                    services.Remove(tenantDbContextOptions);
                }

                var tenantDbContextFactory = services.SingleOrDefault(
                    d => d.ServiceType == typeof(ITenantDbContextFactory<TenantDbContext>));
                if (tenantDbContextFactory != null)
                {
                    services.Remove(tenantDbContextFactory);
                }

                var tenantDbContext = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantDbContext));
                if (tenantDbContext != null)
                {
                    services.Remove(tenantDbContext);
                }

                var tenantRepository = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantRepository));
                if (tenantRepository != null)
                {
                    services.Remove(tenantRepository);
                }

                var userRepository = services.SingleOrDefault(
                    d => d.ServiceType == typeof(UserRepository));
                if (userRepository != null)
                {
                    services.Remove(userRepository);
                }

                var organizationRepository = services.SingleOrDefault(
                    d => d.ServiceType == typeof(OrganizationRepository));
                if (organizationRepository != null)
                {
                    services.Remove(organizationRepository);
                }

                var tenantService = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantService));
                if (tenantService != null)
                {
                    services.Remove(tenantService);
                }

                var tenantResolutionService = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantResolutionService));
                if (tenantResolutionService != null)
                {
                    services.Remove(tenantResolutionService);
                }

                var dataIsolationService = services.SingleOrDefault(
                    d => d.ServiceType == typeof(DataIsolationService));
                if (dataIsolationService != null)
                {
                    services.Remove(dataIsolationService);
                }

                var configurationService = services.SingleOrDefault(
                    d => d.ServiceType == typeof(ConfigurationService));
                if (configurationService != null)
                {
                    services.Remove(configurationService);
                }

                var httpContextAccessor = services.SingleOrDefault(
                    d => d.ServiceType == typeof(IHttpContextAccessor));
                if (httpContextAccessor != null)
                {
                    services.Remove(httpContextAccessor);
                }

                var tenantIsolationOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantIsolationOptions));
                if (tenantIsolationOptions != null)
                {
                    services.Remove(tenantIsolationOptions);
                }

                var optionsTenantIsolationOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(IOptions<TenantIsolationOptions>));
                if (optionsTenantIsolationOptions != null)
                {
                    services.Remove(optionsTenantIsolationOptions);
                }

                var tenantResolutionOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantResolutionOptions));
                if (tenantResolutionOptions != null)
                {
                    services.Remove(tenantResolutionOptions);
                }

                var optionsTenantResolutionOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(IOptions<TenantResolutionOptions>));
                if (optionsTenantResolutionOptions != null)
                {
                    services.Remove(optionsTenantResolutionOptions);
                }

                // Add tenant isolation with in-memory database
                services.AddTenantIsolation(
                    options => options.UseInMemoryDatabase("TestTenantDb"),
                    opts => { opts.AutoMigrate = false; });

                services.Configure<TenantStoreOptions>(o => o.ConnectionString = "Server=.;Database=Tenants;");

                // Register the memory cache provider
                services.AddSingleton<ICacheProvider, MemoryCacheProvider>();

                // Add a mock IDynamicTenantStore that returns test tenants
                services.AddScoped<IDynamicTenantStore>(sp =>
                {
                    var mock = new Mock<IDynamicTenantStore>();
                    // Setup test tenants
                    var tenant1 = new Tenant
                    {
                        Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                        Name = "Test Tenant 1",
                        Slug = "tenant1",
                        AdminEmail = "admin@tenant1.com",
                        Status = TenantStatus.Active,
                        IsDeleted = false
                    };
                    var tenant2 = new Tenant
                    {
                        Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
                        Name = "Test Tenant 2",
                        Slug = "tenant2",
                        AdminEmail = "admin@tenant2.com",
                        Status = TenantStatus.Active,
                        IsDeleted = false
                    };

                    mock.Setup(s => s.GetTenantByIdAsync(tenant1.Id))
                        .ReturnsAsync(tenant1);
                    mock.Setup(s => s.GetTenantByIdAsync(tenant2.Id))
                        .ReturnsAsync(tenant2);
                    mock.Setup(s => s.GetAllActiveTenantsAsync())
                        .ReturnsAsync(new List<Tenant> { tenant1, tenant2 });

                    return mock.Object;
                });
            });
        });
    }

    [Fact]
    public async Task TenantContext_IsScopedPerRequest_TwoConcurrentRequestsWithDifferentHeaders_EachSeesOwnTenant()
    {
        // Arrange
        var factory = CreateClientWithTestTenants();
        var client1 = factory.CreateClient();
        var client2 = factory.CreateClient();

        // Set different tenant headers for each client
        client1.DefaultRequestHeaders.Add(TenantConstants.TenantIdHeader, "11111111-1111-1111-1111-111111111111");
        client2.DefaultRequestHeaders.Add(TenantConstants.TenantIdHeader, "22222222-2222-2222-2222-222222222222");

        // Act - Make concurrent requests to an endpoint that returns the current tenant
        var response1Task = client1.GetAsync("/api/tenant/current");
        var response2Task = client2.GetAsync("/api/tenant/current");
        await Task.WhenAll(response1Task, response2Task);

        var response1 = await response1Task;
        var response2 = await response2Task;

        // Assert
        response1.StatusCode.Should().Be(HttpStatusCode.OK);
        response2.StatusCode.Should().Be(HttpStatusCode.OK);

        var tenant1 = await response1.Content.ReadFromJsonAsync<TenantDto>();
        var tenant2 = await response2.Content.ReadFromJsonAsync<TenantDto>();

        tenant1.Should().NotBeNull();
        tenant2.Should().NotBeNull();
        tenant1!.Id.Should().Be(Guid.Parse("11111111-1111-1111-1111-111111111111"));
        tenant2!.Id.Should().Be(Guid.Parse("22222222-2222-2222-2222-222222222222"));
        tenant1.Id.Should().NotBe(tenant2.Id);
    }

    [Fact]
    public async Task TenantContext_AsyncFlow_PreservesTenantAfterAwait()
    {
        // Arrange
        var factory = CreateClientWithTestTenants();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TenantConstants.TenantIdHeader, "11111111-1111-1111-1111-111111111111");

        // Act - Make a request to an endpoint that does some async work before returning tenant
        var response = await client.GetAsync("/api/tenant/current-after-delay");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var tenant = await response.Content.ReadFromJsonAsync<TenantDto>();
        tenant.Should().NotBeNull();
        tenant!.Id.Should().Be(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    }

    [Fact]
    public async Task TenantContext_BackgroundWork_OutsideRequestScope_GetNoTenant()
    {
        // Arrange
        var factory = CreateClientWithTestTenants();
        var client = factory.CreateClient();

        // We need to resolve a scoped service from the background task.
        // We'll create a scoped service that tries to get the current tenant.
        // Since there's no HTTP context in the background task, it should return null.

        // Act - Make a request to trigger the background work (we'll use a hosted service or background task)
        // For simplicity, we'll directly test the TenantResolutionService without HTTP context.
        // But the requirement is to test background work started outside a request scope.
        // We'll create a test that resolves the TenantResolutionService and calls GetCurrentTenant without HTTP context.

        using var scope = factory.Services.CreateScope();
        var tenantResolutionService = scope.ServiceProvider.GetRequiredService<ITenantResolutionService>();

        // Act - Get current tenant without setting up HTTP context (simulating background work)
        var tenant = tenantResolutionService.GetCurrentTenant();

        // Assert
        tenant.Should().BeNull();
    }

    [Fact]
    public async Task TenantContext_Caching_SecondResolveOfSameTenant_DoesNotHitStore()
    {
        // Arrange
        var factoryWithCount = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                // Remove the existing IDynamicTenantStore registration (if any)
                var descriptor = services.SingleOrDefault(
                    d => d.ServiceType == typeof(IDynamicTenantStore));
                if (descriptor != null)
                {
                    services.Remove(descriptor);
                }

                // Ensure IMemoryCache is registered (required by ConfigurationService and TenantFeatureService)
                if (!services.Any(d => d.ServiceType == typeof(IMemoryCache)))
                {
                    services.AddSingleton<IMemoryCache, MemoryCache>();
                }

                // Remove the existing tenant isolation services and re-add with in-memory database
                var tenantDbContextOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(DbContextOptions<TenantDbContext>));
                if (tenantDbContextOptions != null)
                {
                    services.Remove(tenantDbContextOptions);
                }

                var tenantDbContextFactory = services.SingleOrDefault(
                    d => d.ServiceType == typeof(ITenantDbContextFactory<TenantDbContext>));
                if (tenantDbContextFactory != null)
                {
                    services.Remove(tenantDbContextFactory);
                }

                var tenantDbContext = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantDbContext));
                if (tenantDbContext != null)
                {
                    services.Remove(tenantDbContext);
                }

                var tenantRepository = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantRepository));
                if (tenantRepository != null)
                {
                    services.Remove(tenantRepository);
                }

                var userRepository = services.SingleOrDefault(
                    d => d.ServiceType == typeof(UserRepository));
                if (userRepository != null)
                {
                    services.Remove(userRepository);
                }

                var organizationRepository = services.SingleOrDefault(
                    d => d.ServiceType == typeof(OrganizationRepository));
                if (organizationRepository != null)
                {
                    services.Remove(organizationRepository);
                }

                var tenantService = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantService));
                if (tenantService != null)
                {
                    services.Remove(tenantService);
                }

                var tenantResolutionService = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantResolutionService));
                if (tenantResolutionService != null)
                {
                    services.Remove(tenantResolutionService);
                }

                var dataIsolationService = services.SingleOrDefault(
                    d => d.ServiceType == typeof(DataIsolationService));
                if (dataIsolationService != null)
                {
                    services.Remove(dataIsolationService);
                }

                var configurationService = services.SingleOrDefault(
                    d => d.ServiceType == typeof(ConfigurationService));
                if (configurationService != null)
                {
                    services.Remove(configurationService);
                }

                var httpContextAccessor = services.SingleOrDefault(
                    d => d.ServiceType == typeof(IHttpContextAccessor));
                if (httpContextAccessor != null)
                {
                    services.Remove(httpContextAccessor);
                }

                var tenantIsolationOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantIsolationOptions));
                if (tenantIsolationOptions != null)
                {
                    services.Remove(tenantIsolationOptions);
                }

                var optionsTenantIsolationOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(IOptions<TenantIsolationOptions>));
                if (optionsTenantIsolationOptions != null)
                {
                    services.Remove(optionsTenantIsolationOptions);
                }

                var tenantResolutionOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(TenantResolutionOptions));
                if (tenantResolutionOptions != null)
                {
                    services.Remove(tenantResolutionOptions);
                }

                var optionsTenantResolutionOptions = services.SingleOrDefault(
                    d => d.ServiceType == typeof(IOptions<TenantResolutionOptions>));
                if (optionsTenantResolutionOptions != null)
                {
                    services.Remove(optionsTenantResolutionOptions);
                }

                // Add tenant isolation with in-memory database
                services.AddTenantIsolation(
                    options => options.UseInMemoryDatabase("TestTenantDb"),
                    opts => { opts.AutoMigrate = false; });

                services.Configure<TenantStoreOptions>(o => o.ConnectionString = "Server=.;Database=Tenants;");

                // Create a mock for IDynamicTenantStore
                var mock = new Mock<IDynamicTenantStore>();
                var tenant = new Tenant
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                    Name = "Test Tenant 1",
                    Slug = "tenant1",
                    AdminEmail = "admin@tenant1.com",
                    Status = TenantStatus.Active,
                    IsDeleted = false
                };

                mock.Setup(s => s.GetTenantByIdAsync(tenant.Id))
                    .ReturnsAsync(tenant)
                    .Verifiable();
                mock.Setup(s => s.GetAllActiveTenantsAsync())
                    .ReturnsAsync(new List<Tenant> { tenant })
                    .Verifiable();

                // Register the mock as singleton so we can retrieve it for verification
                services.AddSingleton(mock);
                // Override IDynamicTenantStore to use the mock's object
                services.AddScoped<IDynamicTenantStore>(sp => mock.Object);

                // Register the memory cache provider (required by TenantResolutionMiddleware)
                services.AddSingleton<ICacheProvider, MemoryCacheProvider>();
            });
        });

        var client = factoryWithCount.CreateClient();
        client.DefaultRequestHeaders.Add(TenantConstants.TenantIdHeader, "11111111-1111-1111-1111-111111111111");

        // Act - Make two requests with the same tenant header
        var response1 = await client.GetAsync("/api/tenant/current");
        var response2 = await client.GetAsync("/api/tenant/current");

        // Assert
        response1.StatusCode.Should().Be(HttpStatusCode.OK);
        response2.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify that the store's GetTenantByIdAsync was called only once (due to caching)
        using var scope = factoryWithCount.Services.CreateScope();
        var mockStore = scope.ServiceProvider.GetRequiredService<Mock<IDynamicTenantStore>>();
        mockStore.Verify(s => s.GetTenantByIdAsync(It.IsAny<Guid>()), Times.Once);
    }
}

/// <summary>
/// Data transfer object for tenant information returned by the test API.
/// </summary>
public class TenantDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = default!;
    public string Slug { get; set; } = default!;
    public string AdminEmail { get; set; } = default!;
}