#nullable enable

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;
using TenantIsolation.Constants;
using TenantIsolation.Middleware;
using TenantIsolation.Models;
using Xunit;

namespace TenantIsolation.Tests;

public class RateLimitingMiddlewareTests
{
    private readonly Mock<ILogger<RateLimitingMiddleware>> _loggerMock = new();

    [Fact]
    public async Task InvokeAsync_RequestUnderLimit_CallsNextAndSetsRateLimitHeaders()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>()))
            .Returns(Task.CompletedTask)
            .Verifiable();
        var options = new RateLimitOptions { RequestsPerMinute = 3 };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);
        var context = CreateContext("tenant-a", IPAddress.Parse("192.0.2.1"));

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        nextMock.Verify();
        context.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("3");
        context.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("2");
        DateTime.TryParse(context.Response.Headers["X-RateLimit-Reset"].ToString(), out _).Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_RequestsPerMinuteExceeded_ReturnsTooManyRequestsResponse()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>())).Returns(Task.CompletedTask);
        var options = new RateLimitOptions
        {
            RequestsPerMinute = 1,
            RetryAfterSeconds = 45
        };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);

        await middleware.InvokeAsync(CreateContext("tenant-a", IPAddress.Parse("192.0.2.1")));
        var rejectedContext = CreateContext("tenant-a", IPAddress.Parse("192.0.2.1"));

        // Act
        await middleware.InvokeAsync(rejectedContext);

        // Assert
        rejectedContext.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        rejectedContext.Response.ContentType.Should().Be("application/json");
        rejectedContext.Response.Headers.RetryAfter.ToString().Should().Be("45");
        nextMock.Verify(x => x.Invoke(It.IsAny<HttpContext>()), Times.Once);

        rejectedContext.Response.Body.Position = 0;
        using var responseJson = await JsonDocument.ParseAsync(rejectedContext.Response.Body);
        responseJson.RootElement.GetProperty("code").GetString().Should().Be("RATE_LIMIT_EXCEEDED");
        responseJson.RootElement.GetProperty("message").GetString()
            .Should().Be("Too many requests. Please try again later.");
    }

    [Fact]
    public async Task InvokeAsync_HealthPath_BypassesRateLimiting()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>())).Returns(Task.CompletedTask);
        var options = new RateLimitOptions { RequestsPerMinute = 1 };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);
        var firstContext = CreateContext("tenant-a", IPAddress.Parse("192.0.2.1"), "/health");
        var secondContext = CreateContext("tenant-a", IPAddress.Parse("192.0.2.1"), "/health/ready");

        // Act
        await middleware.InvokeAsync(firstContext);
        await middleware.InvokeAsync(secondContext);

        // Assert
        nextMock.Verify(x => x.Invoke(It.IsAny<HttpContext>()), Times.Exactly(2));
        firstContext.Response.Headers.ContainsKey("X-RateLimit-Limit").Should().BeFalse();
        secondContext.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task InvokeAsync_DistinctTenantOrIpKeys_UseIndependentBuckets()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>())).Returns(Task.CompletedTask);
        var options = new RateLimitOptions { RequestsPerMinute = 1 };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);
        var originalKey = CreateContext("tenant-a", IPAddress.Parse("192.0.2.1"));
        var sameKey = CreateContext("tenant-a", IPAddress.Parse("192.0.2.1"));
        var distinctTenant = CreateContext("tenant-b", IPAddress.Parse("192.0.2.1"));
        var distinctIp = CreateContext("tenant-a", IPAddress.Parse("192.0.2.2"));

        // Act
        await middleware.InvokeAsync(originalKey);
        await middleware.InvokeAsync(sameKey);
        await middleware.InvokeAsync(distinctTenant);
        await middleware.InvokeAsync(distinctIp);

        // Assert
        sameKey.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        distinctTenant.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        distinctIp.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        nextMock.Verify(x => x.Invoke(It.IsAny<HttpContext>()), Times.Exactly(3));
    }

    [Fact]
    public async Task InvokeAsync_SameIpDifferentTenants_HaveIndependentBudgets()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>())).Returns(Task.CompletedTask);
        var options = new RateLimitOptions { RequestsPerMinute = 2 };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);
        var ip = IPAddress.Parse("192.0.2.10");

        var tenantAFirst = CreateContext("tenant-a", ip);
        var tenantASecond = CreateContext("tenant-a", ip);
        var tenantAThird = CreateContext("tenant-a", ip);
        var tenantBFirst = CreateContext("tenant-b", ip);

        // Act
        await middleware.InvokeAsync(tenantAFirst);
        await middleware.InvokeAsync(tenantASecond);
        await middleware.InvokeAsync(tenantAThird);
        await middleware.InvokeAsync(tenantBFirst);

        // Assert
        tenantAThird.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        tenantBFirst.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        tenantBFirst.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("1");
        nextMock.Verify(x => x.Invoke(It.IsAny<HttpContext>()), Times.Exactly(3));
    }

    [Fact]
    public async Task InvokeAsync_RateLimitingDisabled_NeverReturnsTooManyRequests()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>())).Returns(Task.CompletedTask);
        var options = new RateLimitOptions { RequestsPerMinute = 1, Enabled = false };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);
        var ip = IPAddress.Parse("192.0.2.20");
        var contexts = Enumerable.Range(0, 5).Select(_ => CreateContext("tenant-a", ip)).ToList();

        // Act
        foreach (var context in contexts)
        {
            await middleware.InvokeAsync(context);
        }

        // Assert
        contexts.Should().OnlyContain(c => c.Response.StatusCode == StatusCodes.Status200OK);
        contexts.Should().OnlyContain(c => !c.Response.Headers.ContainsKey("X-RateLimit-Limit"));
        nextMock.Verify(x => x.Invoke(It.IsAny<HttpContext>()), Times.Exactly(5));
    }

    [Fact]
    public async Task InvokeAsync_RemainingHeaderCountsDownToZero_ThenReturnsTooManyRequestsWithRetryAfter()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>())).Returns(Task.CompletedTask);
        var options = new RateLimitOptions { RequestsPerMinute = 3, RetryAfterSeconds = 30 };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);
        var ip = IPAddress.Parse("192.0.2.30");
        var remainingValues = new List<string>();

        // Act
        for (var i = 0; i < 3; i++)
        {
            var context = CreateContext("tenant-a", ip);
            await middleware.InvokeAsync(context);
            context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
            remainingValues.Add(context.Response.Headers["X-RateLimit-Remaining"].ToString());
        }

        var rejectedContext = CreateContext("tenant-a", ip);
        await middleware.InvokeAsync(rejectedContext);

        // Assert
        remainingValues.Should().Equal("2", "1", "0");
        rejectedContext.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        rejectedContext.Response.Headers.RetryAfter.ToString().Should().Be("30");
        nextMock.Verify(x => x.Invoke(It.IsAny<HttpContext>()), Times.Exactly(3));
    }

    [Fact]
    public async Task InvokeAsync_ConcurrentRequests_AdmitExactlyRequestsPerMinute()
    {
        // Arrange
        var nextCalls = 0;
        RequestDelegate next = _ =>
        {
            Interlocked.Increment(ref nextCalls);
            return Task.CompletedTask;
        };
        var options = new RateLimitOptions { RequestsPerMinute = 50 };
        var middleware = new RateLimitingMiddleware(next, _loggerMock.Object, options);
        var ip = IPAddress.Parse("192.0.2.40");
        var statusCodes = new ConcurrentBag<int>();

        // Act
        await Parallel.ForAsync(0, 200, async (_, _) =>
        {
            var context = CreateContext("tenant-a", ip);
            await middleware.InvokeAsync(context);
            statusCodes.Add(context.Response.StatusCode);
        });

        // Assert
        statusCodes.Count(code => code == StatusCodes.Status200OK).Should().Be(50);
        statusCodes.Count(code => code == StatusCodes.Status429TooManyRequests).Should().Be(150);
        Volatile.Read(ref nextCalls).Should().Be(50);
    }

    [Fact]
    public async Task InvokeAsync_TenantOverride_AdmitsOverrideLimitAndReportsItInHeader()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>())).Returns(Task.CompletedTask);
        var premiumTenantId = Guid.NewGuid();
        var options = new RateLimitOptions
        {
            RequestsPerMinute = 1,
            TenantOverrides = new Dictionary<Guid, int> { [premiumTenantId] = 3 }
        };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);
        var ip = IPAddress.Parse("192.0.2.50");
        var premiumContexts = Enumerable.Range(0, 4)
            .Select(_ => CreateTenantContext(premiumTenantId, ip))
            .ToList();
        var standardTenantId = Guid.NewGuid();
        var standardFirst = CreateTenantContext(standardTenantId, ip);
        var standardSecond = CreateTenantContext(standardTenantId, ip);

        // Act
        foreach (var context in premiumContexts)
        {
            await middleware.InvokeAsync(context);
        }
        await middleware.InvokeAsync(standardFirst);
        await middleware.InvokeAsync(standardSecond);

        // Assert
        premiumContexts.Take(3).Should().OnlyContain(c => c.Response.StatusCode == StatusCodes.Status200OK);
        premiumContexts.Take(3).Should().OnlyContain(c => c.Response.Headers["X-RateLimit-Limit"].ToString() == "3");
        premiumContexts[3].Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        standardFirst.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        standardFirst.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("1");
        standardSecond.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        nextMock.Verify(x => x.Invoke(It.IsAny<HttpContext>()), Times.Exactly(4));
    }

    [Fact]
    public async Task InvokeAsync_TenantLimitResolver_AppliesLimitDerivedFromTenantPlan()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>())).Returns(Task.CompletedTask);
        var options = new RateLimitOptions
        {
            RequestsPerMinute = 1,
            TenantLimitResolver = tenant => tenant.PlanId == "enterprise" ? 4 : null
        };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);
        var ip = IPAddress.Parse("192.0.2.60");
        var enterpriseContext = CreateTenantContext(Guid.NewGuid(), ip, planId: "enterprise");
        var basicContext = CreateTenantContext(Guid.NewGuid(), ip, planId: "basic");

        // Act
        await middleware.InvokeAsync(enterpriseContext);
        await middleware.InvokeAsync(basicContext);

        // Assert
        enterpriseContext.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("4");
        enterpriseContext.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("3");
        basicContext.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        basicContext.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("1");
    }

    [Fact]
    public async Task InvokeAsync_TenantOverrideAndResolver_OverrideWins()
    {
        // Arrange
        var nextMock = new Mock<RequestDelegate>();
        nextMock.Setup(x => x.Invoke(It.IsAny<HttpContext>())).Returns(Task.CompletedTask);
        var tenantId = Guid.NewGuid();
        var options = new RateLimitOptions
        {
            RequestsPerMinute = 1,
            TenantOverrides = new Dictionary<Guid, int> { [tenantId] = 2 },
            TenantLimitResolver = _ => 10
        };
        var middleware = new RateLimitingMiddleware(nextMock.Object, _loggerMock.Object, options);
        var context = CreateTenantContext(tenantId, IPAddress.Parse("192.0.2.70"));

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        context.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("2");
    }

    private static DefaultHttpContext CreateTenantContext(Guid tenantId, IPAddress remoteIp, string? planId = null)
    {
        var context = CreateContext(tenantId.ToString(), remoteIp);
        context.Items[TenantConstants.CurrentTenantContextKey] = new Tenant { Id = tenantId, PlanId = planId };
        return context;
    }

    private static DefaultHttpContext CreateContext(string tenantId, IPAddress remoteIp, string path = "/api/test")
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = remoteIp;
        context.Items["TenantId"] = tenantId;
        context.Response.Body = new MemoryStream();
        return context;
    }
}
