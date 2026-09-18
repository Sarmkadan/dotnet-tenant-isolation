# CLAUDE.md

Multi-tenancy isolation framework for ASP.NET Core (.NET 10, EF Core 10): tenant resolved once per request, then scoped DbContext, caching, feature toggles and metering.

## Build

```bash
dotnet restore
dotnet build --configuration Release --no-restore   # whole solution (dotnet-tenant-isolation.sln)
make build                                          # src project only, Release
dotnet run --project src/TenantIsolation/TenantIsolation.csproj   # demo host
```

## Test

```bash
dotnet test --configuration Release --no-build     # after build; same as CI and `make test`
dotnet test                                        # build + test
dotnet test --filter "FullyQualifiedName~TenantServiceTests"
make test-coverage                                 # XPlat Code Coverage
dotnet run -c Release --project benchmarks/dotnet-tenant-isolation.Benchmarks   # BenchmarkDotNet
```

Stack: xunit 2.9, FluentAssertions 8, Moq, EF Core InMemory. Test project has `InternalsVisibleTo`.

## Lint / format

```bash
dotnet format                        # apply .editorconfig
dotnet format --verify-no-changes    # CI check (.github/workflows/build.yml)
```

`Nullable` and `ImplicitUsings` enabled, `GenerateDocumentationFile` on (missing XML docs on public API produce warnings).

## Layout

- `src/TenantIsolation/` - library + runnable host; `Program.cs` is the entry point (`AddTenantIsolationSqlServer`, `AddTenantFeatureToggle`, `UseTenantResolution`)
  - `Middleware/` - `TenantResolutionMiddleware`, rate limiting, error handling, request context/logging
  - `Services/` - `TenantResolutionService`, `TenantService`, `ConfigurationService`, `DataIsolationService`, `DynamicTenantStore`, metering
  - `Data/` - `TenantDbContext`, `TenantDbContextFactory`, `Repository<T>` and typed repositories
  - `Models/` - `Tenant`, `Organization`, `User`, `TenantConfiguration`, `DataIsolationPolicy`, etc.
  - `Configuration/` - DI registration extensions and options classes
  - `Controllers/`, `Events/`, `Caching/`, `BackgroundTasks/`, `Integration/` (webhooks, external API), `Utilities/`, `Exceptions/`, `Constants/`
- `tests/dotnet-tenant-isolation.Tests/` - flat xunit project, one file per type under test
- `benchmarks/dotnet-tenant-isolation.Benchmarks/` - BenchmarkDotNet suites
- `docs/` - per-type reference docs; `docs/ARCHITECTURE.md` is the authoritative design doc (code wins on conflict)
- `Makefile` - wraps dotnet/docker/ef commands; `docker-compose.yml` runs API + SQL Server

## Conventions

- Namespaces mirror folders: `TenantIsolation.<Folder>`; tests in `TenantIsolation.Tests`.
- Interfaces prefixed `I`, types PascalCase, private fields `_camelCase` (enforced via `.editorconfig`, 4-space indent).
- Every file starts with `#nullable enable`; source files carry the author header block.
- Async for all I/O, suffix `Async`, accept `CancellationToken`.
- Partial-style splitting by concern: `<Type>Extensions.cs`, `<Type>Validation.cs`, `<Type>JsonExtensions.cs` beside the main type.
- Tests: `<Type>Tests.cs` (plus `<Type>ValidationTests.cs` / `<Type>ExtensionsTests.cs`), class per SUT, `_sut` field, `_mockX` Moq fields, FluentAssertions `Should()`.
- Tenant resolution priority is fixed: header -> claims -> route -> subdomain; resolved tenant lives in `HttpContext.Items`.
- Public API requires XML doc comments.
