# Phase 1 Foundation Implementation Plan

> **Historical plan, already implemented.** This plan describes the original
> combined repository. Do not replay its migration or removal commands in this
> standalone snapshot. Use the current API and web READMEs for setup and tooling.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deliver a runnable PostgreSQL-backed .NET API and statically exported Next.js application with Clerk organisation access, integration keys, a generated API client, and automated foundation checks.

**Architecture:** One .NET modular monolith owns persistence and authorisation; a static Next.js application calls it with Clerk session tokens. Clerk owns organisations, memberships, and roles; PostgreSQL stores organisation configuration, credential hashes, lifecycle tombstones, and audit events. This phase implements no ledger, monetary calculations, reporting jobs, financial migration, or production deployment.

**Tech Stack:** .NET 10, ASP.NET Core minimal APIs, EF Core/Npgsql, PostgreSQL 18, xUnit, Testcontainers, Next.js App Router, React, TypeScript, Material UI, Clerk, TanStack Query, Vitest, Playwright, and swagger-typescript-api.

**Spec:** `docs\superpowers\specs\2026-10-07-alizep-rewrite-design.md`

## Global Constraints

- "Keep the existing `Api` directory casing."
- "Frontend hosting | Cloudflare Pages. No Workers, OpenNext, or vinext."
- "Backend | .NET 10 / ASP.NET Core modular monolith in `Api`."
- "Use current stable, mutually compatible dependencies and framework conventions."
- "Use official documentation and public package registries instead of Context7, as explicitly approved by the user."
- "Clerk owns memberships and role assignments."
- "Membership and roles | Clerk Organizations; Admin has full financial access, Member is read-only."
- "Financial rules must not be duplicated in frontend calculations or Next.js server features."
- "Financial mutation requests include idempotency keys."
- "Every money-holding account allows unlimited negative balances."
- "This is an explicit final implementation task, not an optional follow-up." This refers to production CI/CD in phase 5; this phase establishes checks without deploying the rewrite.
- Preserve `frontend` and `AlizepApi`. Remove obsolete files only inside the replacement `web` and `Api` stacks, using the explicit inventory below.
- Execute from the repository root in PowerShell unless a command says otherwise. Never depend on directory/environment state from a previous tool call.
- Do not provision Clerk applications, production infrastructure, accounts, or credentials without user approval.
- Do not start implementation until the user accepts this plan and chooses execution mode.

---

## Phase-1 technical contract

The choices in this section make the foundation executable. Review them with the
plan before implementation; they do not change the approved financial rules.

### Version baseline and compatibility

These versions were checked against public registries on 2026-10-07. Recheck
before execution; update compatible patches together rather than installing
whatever an unpinned command resolves. A compatibility change must update this
table, manifests, and locks together.

| Dependency | Baseline |
| --- | --- |
| Node.js / Node type definitions | 24.21.0 LTS / `@types/node` 24.19.1 |
| pnpm | 12.10.1 |
| .NET SDK / Microsoft .NET packages / dotnet-ef | 10.0.401 / 10.0.12 / 10.0.12 |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.3 |
| PostgreSQL development/test image | `postgres:18.6` |
| xunit.v3 / runner.visualstudio / Microsoft.NET.Test.Sdk | 4.0.1 / 4.0.0 / 18.10.1 |
| Testcontainers.PostgreSql / Svix | 4.15.0 / 2.7.0 |
| Next.js / eslint-config-next | 16.4.0 / 16.4.0 |
| React / React DOM / their type definitions | 19.3.0 |
| TypeScript / ESLint | 7.0.2 / 10.12.0 |
| MUI material, icons-material, material-nextjs | 9.4.0 |
| Emotion react, cache / styled | 11.14.0 / 11.14.1 |
| Clerk Next.js / Clerk testing | 7.9.11 / 2.2.43 |
| TanStack React Query | 5.104.1 |
| swagger-typescript-api | 13.13.0 |
| Vitest / Vite / Vite React plugin | 5.0.3 / 8.3.3 / 6.1.2 |
| Testing Library react / dom / jest-dom | 16.3.3 / 10.4.2 / 7.0.1 |
| jsdom / Playwright / serve | 30.1.2 / 1.64.0 / 14.2.6 |
| Prettier | 3.9.9 |

Use swagger-typescript-api rather than openapi-typescript: the latter's checked
release declares a TypeScript 5-only peer dependency. The selected generator
uses its own TypeScript dependency and does not constrain the application's
TypeScript peer version. Its emitted code must still pass the application's
TypeScript 7 check.

Export OpenAPI 3.0 explicitly for this generator's documented support, using
.NET 10's built-in OpenAPI implementation. This is an interoperability choice,
not a downgrade of the runtime. Do not add a separate direct Microsoft.OpenApi
package version that conflicts with the ASP.NET Core package's dependency range.

The machine inspected during planning had Node 24.16.0, pnpm 11.3.0, and .NET
SDKs 8.0.422 and 10.0.301. Those are observations, not guarantees about execution.
Only install/restore tooling after a manifest change or a missing-tool failure;
do not change global toolchains as a planning action.

### Authentication and freshness

- Browser: Clerk v2 session JWT, `sub`, optional active organisation `o.id`, and
  compact role `o.rol`. Normalise only `admin` and `member`; unknown roles receive
  no financial permissions.
- Require the configured HTTPS issuer, RS256 signature, `exp`, `nbf`, and `iat`.
  Reject issued tokens with lifetime over 60 seconds; allow at most five seconds
  clock skew. Configure the Clerk development/production instances accordingly.
- Require `azp` to match an exact configured frontend origin. Requests without
  it are rejected by this application's browser-session policy.
- This bounds acceptance of an already-issued JWT to its expiry plus skew; it
  does not promise that Clerk propagates membership changes instantaneously.
- JWKS refresh must support key rotation. Never fetch a public-key URL from an
  unverified token's `iss`; use only the configured issuer.
- Check organisation existence through Clerk's Backend API, with a successful
  result cached for at most 60 seconds per instance. After cache expiry, a Clerk
  outage fails closed with HTTP 503 rather than using stale results.
- A verified deletion webhook writes a persistent tombstone immediately.
  Tombstones are checked before cached existence, including during onboarding.
- API-key revocation is checked in PostgreSQL on every request. Keys require an
  active mapped organisation; they cannot bypass Clerk-organisation deletion.
- Reject requests containing both a bearer credential and `X-Api-Key`, or
  multiple values of either credential header, with HTTP 400.

No local membership or role mirror becomes an alternate authority. A later
phase may improve cache/reconciliation operations without weakening this policy.

### Persistence and endpoint contracts

All tables use explicit EF mappings, UTC timestamps, indexes, and restrictive
foreign-key deletion. There is no startup call to `EnsureCreated` or `Migrate`.

| Entity | Fields and constraints |
| --- | --- |
| `Organisation` | UUID `Id`; unique `ClerkOrganisationId`; `BaseCurrency`; IANA `TimeZone`; `CreatedAt`; nullable `DisabledAt`. |
| `ApiKey` | UUID `Id`; `OrganisationId`; `Name`; 32-byte `SecretHash`; `Scopes` text array; `CreatedAt`; `CreatedBy`; nullable `RevokedAt`. |
| `AuditEvent` | UUID `Id`; `OrganisationId`; `ActorId`; `Action`; `TargetId`; `RecordedAt`. No request bodies, tokens, or secrets. |
| `ClerkDeletion` | Clerk organisation ID primary key and `RecordedAt`; preserves deletion even before a local organisation exists. |
| `WebhookReceipt` | Svix message ID primary key, event type, and processed timestamp; committed with the event effects. |

Initial currency codes are `XAF`, `NGN`, `USD`, and `EUR`; `FCFA` is a legacy
display/encoding alias, not a second currency. No money conversion occurs in
this phase. Organisation settings cannot be edited in this phase; phase 2 must
define their relationship to the first financial posting before adding edits.

| Method and route | Access | Result |
| --- | --- | --- |
| `GET /health/live` | Anonymous | 200; no database dependency. |
| `GET /health/ready` | Anonymous | 200 or 503 depending on database connectivity; no connection details. |
| `GET /openapi/v1.json` | Development/Testing only | Generated public `/v1` contract. |
| `GET /v1/me` | Clerk user | `MeResponse`, including optional active organisation/role. |
| `POST /v1/organisations/current` | Clerk Admin | Configure accounting: 201; identical existing settings: 200; different settings: 409. |
| `GET /v1/organisations/current` | Clerk Admin/Member | Organisation; 404 with `organisation_not_initialised` if not configured. |
| `GET /v1/organisations/{organisationId}` | Matching Clerk member or key with `financial:read` | Organisation; inaccessible/missing IDs both return 404. |
| `GET /v1/organisations/{organisationId}/api-keys` | Matching Clerk Admin | Metadata only, including revoked keys. |
| `POST /v1/organisations/{organisationId}/api-keys` | Matching Clerk Admin | 201; raw credential returned once. |
| `DELETE /v1/organisations/{organisationId}/api-keys/{keyId}` | Matching Clerk Admin | 204 on initial/repeated revocation; unknown key 404. |
| `POST /internal/clerk/webhook` | Valid Svix signature only | 204 after durable processing; not in the public OpenAPI document. |

Typed DTOs, using camelCase JSON:

```csharp
public sealed record MeResponse(
    string ClerkUserId, string? ActiveClerkOrganisationId, string? Role);
public sealed record OrganisationResponse(
    Guid Id, string ClerkOrganisationId, string BaseCurrency, string TimeZone);
public sealed record CreateOrganisationRequest(string BaseCurrency, string TimeZone);
public sealed record CreateApiKeyRequest(string Name, string[] Scopes);
public sealed record ApiKeySummary(
    Guid Id, string Name, string[] Scopes,
    DateTimeOffset CreatedAt, DateTimeOffset? RevokedAt);
public sealed record CreatedApiKeyResponse(ApiKeySummary Key, string Token);
```

Use ProblemDetails with stable `code` and `traceId` extensions. Validation
responses include field errors. Unauthenticated is 401, insufficient role is
403, cross-organisation resource lookup is 404, dependency outage is 503.

API-key scopes in this phase are `financial:read` and `financial:write`, neither
implying the other. A write scope prepares the authorisation policy for phase 2;
do not create fake financial endpoints to demonstrate it. API keys cannot
manage keys or Clerk memberships.

### Files and responsibilities

| Area | Paths |
| --- | --- |
| Toolchain | `global.json`, `.config\dotnet-tools.json`, `.node-version`, `.gitignore` |
| API composition | `Api\Api.csproj`, `Api\Api.slnx`, `Api\Program.cs` |
| HTTP concerns | `Api\Http\ApiExceptionHandler.cs`, `Api\Http\DependencyUnavailableException.cs`, `Api\Http\CredentialHeadersMiddleware.cs`, `Api\Http\OpenApiSecurityTransformer.cs` |
| Persistence | `Api\Data\AlizepDbContext.cs`, `Api\Data\Entities.cs`, `Api\Migrations\*InitialFoundation*.cs`, generated snapshot |
| Identity | `Api\Identity\AuthConstants.cs`, `Api\Identity\ClerkOptions.cs`, `Api\Identity\ClerkJwksRetriever.cs`, `Api\Identity\ClerkAuthentication.cs`, `Api\Identity\IdentityEndpoints.cs` |
| Organisation boundary | `Api\Organisations\OrganisationContracts.cs`, `Api\Organisations\ClerkDirectory.cs`, `Api\Organisations\OrganisationAccess.cs`, `Api\Organisations\OrganisationEndpoints.cs`, `Api\Organisations\ClerkWebhookEndpoint.cs` |
| Keys | `Api\ApiKeys\ApiKeyContracts.cs`, `Api\ApiKeys\ApiKeyMaterial.cs`, `Api\ApiKeys\ApiKeyService.cs`, `Api\ApiKeys\ApiKeyAuthenticationHandler.cs`, `Api\ApiKeys\ApiKeyEndpoints.cs` |
| Backend tests | `Api.Tests\Api.Tests.csproj`, `Api.Tests\Support\FoundationFactory.cs`, `Api.Tests\Support\PostgresFixture.cs`, plus task-specific test files |
| Static frontend configuration | `web\package.json`, `web\pnpm-lock.yaml`, `web\next.config.ts`, `web\tsconfig.json`, `web\eslint.config.mjs`, `web\vitest.config.ts` |
| Frontend providers | `web\app\layout.tsx`, `web\components\Providers.tsx`, `web\components\OrganisationBoundary.tsx`, `web\components\ThemeRegistry\theme.ts` |
| API client | `Api\openapi.json`, `web\scripts\generate-api.mjs`, `web\lib\generated\api.ts`, `web\lib\api.ts`, `web\lib\use-api.ts` |
| Working foundation UI | `web\app\page.tsx`, `web\app\onboarding\page.tsx`, `web\app\dashboard\page.tsx`, `web\app\settings\page.tsx`, `web\components\ApiKeyManager.tsx` |
| Frontend tests | `web\tests\setup.ts`, `web\tests\api.test.ts`, `web\tests\organisation.test.tsx`, `web\tests\api-keys.test.tsx`, `web\e2e\foundation.spec.ts`, `web\e2e\clerk.spec.ts`, `web\playwright.config.ts` |
| Checks/documentation | `.github\workflows\foundation.yml`, `.github\workflows\ci.yml`, `scripts\verify-foundation.ps1`, `Api\README.md`, `web\README.md`, `.github\copilot-instructions.md`, `.pre-commit-config.yaml` |

Keep small entity/DTO declarations together; split files when behaviour grows.
Do not introduce unused repository interfaces or empty modules for future phases.

## Task 1: Replace the obsolete API bootstrap with a tested .NET 10 host

**Depends on:** nothing.

**Files:**
- Create: `global.json`, `.config\dotnet-tools.json`, `Api\Api.slnx`,
  `Api.Tests\Api.Tests.csproj`, `Api.Tests\Support\FoundationFactory.cs`,
  `Api.Tests\HealthTests.cs`.
- Replace: `Api\Api.csproj`, `Api\Program.cs`.
- Modify: `Api\Dockerfile` to use SDK 10.0.401 and ASP.NET runtime 10.0.12.
- Modify: `.gitignore`.
- Remove obsolete replacement-stack files: `Api\Api.sln`, `Api\Api.http`,
  `Api\Controllers\UserController.cs`, `Api\Services\UserService.cs`,
  `Api\Contracts\Services\IUserService.cs`,
  `Api\Contracts\Repositories\IUserRepository.cs`,
  `Api\Repositories\UserRepository.cs`, `Api\Repositories\ApiContext.cs`,
  `Api\Models\User.cs`, `Api\Extensions\ClaimsPrincipalExtensions.cs`,
  all three files in `Api\Middlewares` listed in the existing repository,
  `Api\Migrations\20231226141334_CreateUsersTable.cs`,
  `Api\Migrations\20231226141334_CreateUsersTable.Designer.cs`,
  `Api\Migrations\ApiContextModelSnapshot.cs`.

**Interfaces:**
- Produces: public partial `Program` for `WebApplicationFactory<Program>`.
- Produces: `GET /health/live` returning `{ "status": "ok" }`.
- Produces: `FoundationFactory(string? connectionString = null)`.

- [ ] **1. Confirm the worktree and pin the toolchain.**

Inspect `git status --short` and integrate any user changes before removal.
Use explicit files, not recursive deletion of `Api` or a repository root.

```json
{
  "sdk": {
    "version": "10.0.401",
    "rollForward": "latestPatch",
    "allowPrerelease": false
  }
}
```

Set `Api.csproj` to `Microsoft.NET.Sdk.Web`, `net10.0`, nullable/implicit usings
enabled, and a new local-development `UserSecretsId` of `alizep-api-v2`.
Remove Firebase, SQL Server, and Swashbuckle dependencies from this project.
Add pinned `Microsoft.AspNetCore.OpenApi` 10.0.12.
Create the xUnit project using the selected test packages and a project
reference to `Api\Api.csproj`. Use SDK templates for project boilerplate,
then replace their package versions with the baseline. Commit package lock
files and enable `RestorePackagesWithLockFile`.

Align the existing Dockerfile's base images with these versions, keeping the
existing non-root user and port 8080. Do not deploy or start a production
container in this task. Production container configuration remains in phase 5.

```powershell
dotnet --version
dotnet new sln --format slnx --name Api --output Api
dotnet new xunit --framework net10.0 --output Api.Tests --no-restore
dotnet add Api.Tests\Api.Tests.csproj reference Api\Api.csproj
dotnet new tool-manifest
dotnet tool install dotnet-ef --version 10.0.12
dotnet sln Api\Api.slnx add Api\Api.csproj Api.Tests\Api.Tests.csproj
```

If a manifest already exists, update it rather than overwrite it. A missing
pinned SDK is a setup failure: install that supported SDK using the official
.NET installer before proceeding, not by loosening `global.json`.
Replace the test template's xUnit package with the selected `xunit.v3` package,
set its output type to `Exe`, and remove the generated empty `UnitTest1.cs`.
Add its project reference before adding both projects to the solution.

Ignore `**/bin/`, `**/obj/`, `artifacts/`, and test-result folders. Do not unignore
the repository's secret configuration files.

- [ ] **2. Add a failing health test.**

```csharp
public sealed class HealthTests
{
    [Fact]
    public async Task Live_does_not_require_authentication_or_a_database()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ok", body.GetProperty("status").GetString());
    }
}
```

`FoundationFactory` initially only sets the Testing environment:

```csharp
public sealed class FoundationFactory(string? connectionString = null)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    connectionString ?? "Host=127.0.0.1;Database=unused",
                ["Cors:Origins:0"] = "https://app.alizep.test"
            }));
    }
}
```

Run `dotnet test Api.Tests\Api.Tests.csproj --filter FullyQualifiedName~HealthTests`.
Expect failure because the new live endpoint is absent.

- [ ] **3. Implement the minimal host.**

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi(options =>
{
    options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_0;
    options.ShouldInclude = description =>
        description.RelativePath?.StartsWith("v1/", StringComparison.Ordinal) == true;
});
var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }))
    .AllowAnonymous().ExcludeFromDescription();
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
    app.MapOpenApi();
app.Run();
public partial class Program { }
```

- [ ] **4. Run the health test and build, then commit this deliverable.**

```powershell
dotnet test Api.Tests\Api.Tests.csproj --filter FullyQualifiedName~HealthTests
dotnet build Api\Api.slnx --no-restore
```

Expected: health succeeds without PostgreSQL; both projects build. Commit only
the task's files with `build(api): establish dotnet 10 host`.

## Task 2: Add PostgreSQL persistence and migration-controlled readiness

**Depends on:** Task 1.

**Files:**
- Create: `Api\Data\Entities.cs`, `Api\Data\AlizepDbContext.cs`,
  `Api.Tests\Support\PostgresFixture.cs`, `Api.Tests\PersistenceTests.cs`,
  generated foundation migration/snapshot in `Api\Migrations`.
- Modify: `Api\Api.csproj`, `Api\Program.cs`, `Api.Tests\Api.Tests.csproj`,
  `Api.Tests\Support\FoundationFactory.cs`.

**Interfaces:**
- Produces: `AlizepDbContext(DbContextOptions<AlizepDbContext>)` and DbSets named
  `Organisations`, `ApiKeys`, `AuditEvents`, `ClerkDeletions`, `WebhookReceipts`.
- Produces: `PostgresFixture.ConnectionString`, `InitializeAsync()` and
  `DisposeAsync()` using xUnit's current `ValueTask` lifetime interface.
- Produces: `GET /health/ready`, 200/503.

- [ ] **1. Define entities exactly as the contract table and failing constraints tests.**

Use `Guid.CreateVersion7()` for application-generated UUIDs, required strings,
`DateTimeOffset`, and a `byte[]` secret hash. Map explicit maximum lengths:
Clerk IDs 128, key names 100, currency 3, timezone 128, actions 100, target/actor
IDs 256. Hash length is exactly 32. Disable cascade deletion.

```csharp
public sealed class AlizepDbContext(DbContextOptions<AlizepDbContext> options)
    : DbContext(options)
{
    public DbSet<Organisation> Organisations => Set<Organisation>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<ClerkDeletion> ClerkDeletions => Set<ClerkDeletion>();
    public DbSet<WebhookReceipt> WebhookReceipts => Set<WebhookReceipt>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Organisation>().HasIndex(x => x.ClerkOrganisationId).IsUnique()
            .HasDatabaseName("UX_Organisations_ClerkOrganisationId");
        model.Entity<ApiKey>().HasOne<Organisation>().WithMany()
            .HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<AuditEvent>().HasOne<Organisation>().WithMany()
            .HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<ApiKey>().HasIndex(x => new { x.OrganisationId, x.CreatedAt });
        model.Entity<AuditEvent>().HasIndex(x => new { x.OrganisationId, x.RecordedAt });
        model.Entity<ClerkDeletion>().HasKey(x => x.ClerkOrganisationId);
        model.Entity<WebhookReceipt>().HasKey(x => x.Id);
        model.Entity<ApiKey>().ToTable("ApiKeys", table =>
            table.HasCheckConstraint("CK_ApiKeys_SecretHashLength",
                "octet_length(\"SecretHash\") = 32"));
    }
}
```

Add the listed length mappings to this method. The database constraint test
must use PostgreSQL, not EF's in-memory provider:

```csharp
[Fact]
public async Task Clerk_organisation_mapping_is_unique()
{
    var options = new DbContextOptionsBuilder<AlizepDbContext>()
        .UseNpgsql(database.ConnectionString).Options;
    await using var db = new AlizepDbContext(options);
    var clerkId = $"org_{Guid.NewGuid():N}";
    db.Organisations.AddRange(
        new Organisation { Id = Guid.CreateVersion7(), ClerkOrganisationId = clerkId,
            BaseCurrency = "XAF", TimeZone = "Africa/Douala", CreatedAt = DateTimeOffset.UtcNow },
        new Organisation { Id = Guid.CreateVersion7(), ClerkOrganisationId = clerkId,
            BaseCurrency = "XAF", TimeZone = "Africa/Douala", CreatedAt = DateTimeOffset.UtcNow });
    await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
}
```

Use `[Collection("Postgres")]` with a collection fixture; each test creates
unique IDs and must not depend on test order.

- [ ] **2. Add the real database fixture and run the failing test.**

```csharp
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer database = new PostgreSqlBuilder()
        .WithImage("postgres:18.6").Build();
    public string ConnectionString => database.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await database.StartAsync();
        var options = new DbContextOptionsBuilder<AlizepDbContext>()
            .UseNpgsql(ConnectionString).Options;
        await using var db = new AlizepDbContext(options);
        await db.Database.MigrateAsync();
    }
    public async ValueTask DisposeAsync() => await database.DisposeAsync();
}

[CollectionDefinition("Postgres")]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture> { }
```

Add Npgsql 10.0.3, EF Design 10.0.12 with private assets, and Testcontainers
4.15.0 to their respective projects. Run:

```powershell
dotnet test Api.Tests\Api.Tests.csproj --filter FullyQualifiedName~PersistenceTests
```

Expect failure before the migration creates the tables. Docker must be running;
an unavailable Docker daemon is a reported infrastructure failure, not a reason
to replace this test with an in-memory database.

- [ ] **3. Register persistence, readiness, and generate the migration.**

```csharp
builder.Services.AddDbContext<AlizepDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")
        ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required.")));
```

```csharp
app.MapGet("/health/ready", async (AlizepDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct)
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { status = "unavailable" }, statusCode: 503))
    .AllowAnonymous().ExcludeFromDescription();
```

```powershell
dotnet ef migrations add InitialFoundation --project Api\Api.csproj --output-dir Migrations
```

Use a design-time `IDesignTimeDbContextFactory<AlizepDbContext>` only if tooling
cannot instantiate the context without starting the authenticated host. If
needed, create `Api\Data\DesignTimeDbContextFactory.cs`; it must require
`ConnectionStrings__Postgres` explicitly and return options using `UseNpgsql`,
with no production default connection or database connection during creation.

- [ ] **4. Run constraints/readiness tests and commit.**

Add assertions that readiness is 200 with the fixture, 503 against an
unreachable configured database, and liveness remains 200 in both cases.
Run the two test classes together; commit `feat(api): add postgres foundation`.

## Task 3: Validate Clerk sessions and enforce role policies

**Depends on:** Tasks 1-2.

**Files:**
- Create: all five `Api\Identity` files from the file map,
  `Api\Http\CredentialHeadersMiddleware.cs`, `Api\Http\ApiExceptionHandler.cs`,
  `Api\Http\DependencyUnavailableException.cs`, `Api.Tests\AuthenticationTests.cs`.
- Modify: `Api\Program.cs`, both project manifests, `FoundationFactory.cs`.

**Interfaces:**
- Produces: scheme `"Clerk"`; policies `"ClerkUser"`, `"ClerkAdmin"`,
  `"FinancialRead"`, `"FinancialWrite"`.
- Produces: normalised claims `alizep:clerk-org`, `alizep:role`;
  original `sub` remains the Clerk actor ID.
- Produces: `GET /v1/me`, operation ID `GetMe`, tag `Identity`.
- Produces: typed `DependencyUnavailableException(string message)`.

- [ ] **1. Add a local JWT signing fixture and failing request tests.**

Extend `FoundationFactory` with an RSA test key and a token issuer. This key is
generated in the test process, never committed as a credential:

```csharp
private readonly RSA rsa = RSA.Create(2048);
public const string Issuer = "https://clerk.alizep.test";
public const string Origin = "https://app.alizep.test";

public string IssueToken(string? orgId = null, string role = "admin",
    string issuer = Issuer, string origin = Origin, int lifetimeSeconds = 60)
{
    var now = DateTimeOffset.UtcNow;
    var payload = new JwtPayload
    {
        ["iss"] = issuer, ["sub"] = "user_foundation", ["v"] = 2,
        ["azp"] = origin, ["iat"] = now.ToUnixTimeSeconds(),
        ["nbf"] = now.ToUnixTimeSeconds(),
        ["exp"] = now.AddSeconds(lifetimeSeconds).ToUnixTimeSeconds()
    };
    if (orgId is not null)
        payload["o"] = new Dictionary<string, object> { ["id"] = orgId, ["rol"] = role };
    var key = new RsaSecurityKey(rsa) { KeyId = "foundation" };
    return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
        new JwtHeader(new SigningCredentials(key, SecurityAlgorithms.RsaSha256)), payload));
}

public HttpClient ClerkClient(string? orgId = null, string role = "admin")
{
    var client = CreateClient();
    client.DefaultRequestHeaders.Authorization =
        new AuthenticationHeaderValue("Bearer", IssueToken(orgId, role));
    return client;
}
```

In test-only `ConfigureTestServices`, configure the Clerk JWT scheme's
`ConfigurationManager` with a `StaticConfigurationManager<OpenIdConnectConfiguration>`
containing that issuer/public key. Keep production token validation and events
enabled; do not replace authentication with a "signed-in" fake handler.

Extend the factory's in-memory configuration with `Clerk:Issuer`,
`Clerk:AuthorizedParties:0`, a synthetic `Clerk:BackendSecret`, and a generated
`Clerk:WebhookSecret`. Store the latter in a public test-only `WebhookSecret`
property so webhook tests can sign requests with the same value:

```csharp
public string WebhookSecret { get; } =
    "whsec_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
```

The key override uses the existing factory RSA instance's public parameters:

```csharp
builder.ConfigureTestServices(services =>
    services.PostConfigure<JwtBearerOptions>("Clerk", options =>
    {
        var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
        configuration.SigningKeys.Add(
            new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = "foundation" });
        options.ConfigurationManager =
            new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
    }));
```

```csharp
[Theory]
[InlineData("https://wrong-issuer.test", FoundationFactory.Origin, 60)]
[InlineData(FoundationFactory.Issuer, "https://wrong-origin.test", 60)]
[InlineData(FoundationFactory.Issuer, FoundationFactory.Origin, 600)]
[InlineData(FoundationFactory.Issuer, FoundationFactory.Origin, -60)]
public async Task Invalid_tokens_are_rejected(string issuer, string origin, int seconds)
{
    await using var factory = new FoundationFactory();
    using var client = factory.CreateClient();
    client.DefaultRequestHeaders.Authorization = new("Bearer",
        factory.IssueToken(issuer: issuer, origin: origin, lifetimeSeconds: seconds));
    Assert.Equal(HttpStatusCode.Unauthorized,
        (await client.GetAsync("/v1/me")).StatusCode);
}
```

Also test missing `azp`, missing `iat`, incorrect signature/algorithm, absent
credentials, and valid sessions with/without an active organisation.
Run `dotnet test Api.Tests\Api.Tests.csproj --filter FullyQualifiedName~AuthenticationTests`;
expect failure before the identity endpoint/validation exists.

- [ ] **2. Implement configured JWKS retrieval and validation.**

`ClerkOptions` holds `Issuer`, `AuthorizedParties`, `BackendSecret`,
`WebhookSecret`; bind from configuration and validate on startup. Test
configuration supplies synthetic secrets and exact test origins.

```csharp
public sealed class ClerkJwksRetriever(string issuer)
    : IConfigurationRetriever<OpenIdConnectConfiguration>
{
    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(
        string address, IDocumentRetriever retriever, CancellationToken cancel)
    {
        var json = await retriever.GetDocumentAsync(address, cancel);
        var configuration = new OpenIdConnectConfiguration { Issuer = issuer };
        foreach (var key in new JsonWebKeySet(json).GetSigningKeys())
            configuration.SigningKeys.Add(key);
        return configuration;
    }
}
```

Configure `ConfigurationManager<OpenIdConnectConfiguration>` with the
configured issuer's `/.well-known/jwks.json`, this retriever, and
`HttpDocumentRetriever { RequireHttps = true }`. Use automatic refresh and
unknown-key refresh; never cache a static production key forever.
Register the Clerk scheme through ASP.NET Core's `AddAuthentication` and
`AddJwtBearer`, both named `Clerk`. The options callback combines the configured
JWKS manager, the validation parameters below, and the token-validation event
described in this step. Task 5 changes only the default forwarding scheme and
adds API-key authentication.

```csharp
options.MapInboundClaims = false;
options.TokenValidationParameters = new TokenValidationParameters
{
    ValidateIssuer = true, ValidIssuer = clerk.Issuer,
    ValidateIssuerSigningKey = true, RequireSignedTokens = true,
    ValidateLifetime = true, RequireExpirationTime = true,
    ValidateAudience = false,
    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
    ClockSkew = TimeSpan.FromSeconds(5)
};
```

`ValidateAudience = false` is deliberate for the selected default Clerk session
contract, which does not require `aud`; issuer and authorised-party validation
are mandatory. Do not repurpose this scheme for arbitrary third-party JWTs.

In `OnTokenValidated`, require integer `iat`/`exp`, lifetime at most 60 seconds,
`v == 2`, nonempty `sub`, and exact allowed `azp`. Parse `o` as JSON when present;
reject malformed organisation data. Add the two normalised claims only after
verification. Use `context.Fail` for invalid tokens; never throw an unhandled
JSON parse exception or accept malformed claims as "no organisation".

- [ ] **3. Add policies, identity endpoint, CORS, and explicit errors.**

```csharp
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("ClerkUser", p => p.AddAuthenticationSchemes("Clerk")
        .RequireAuthenticatedUser())
    .AddPolicy("ClerkAdmin", p => p.AddAuthenticationSchemes("Clerk")
        .RequireAuthenticatedUser().RequireClaim("alizep:role", "admin"))
    .AddPolicy("FinancialRead", p => p.RequireAuthenticatedUser().RequireAssertion(c =>
        c.User.HasClaim("alizep:role", "admin") ||
        c.User.HasClaim("alizep:role", "member") ||
        c.User.HasClaim("alizep:scope", "financial:read")))
    .AddPolicy("FinancialWrite", p => p.RequireAuthenticatedUser().RequireAssertion(c =>
        c.User.HasClaim("alizep:role", "admin") ||
        c.User.HasClaim("alizep:scope", "financial:write")));
```

```csharp
app.MapGet("/v1/me", (ClaimsPrincipal user) => new MeResponse(
    user.FindFirstValue("sub")!,
    user.FindFirstValue("alizep:clerk-org"),
    user.FindFirstValue("alizep:role")))
    .RequireAuthorization("ClerkUser").WithName("GetMe").WithTags("Identity");
```

Reject ambiguous credential headers before `UseAuthentication`. Allow only
configured CORS origins/methods/headers; do not allow credentialed wildcard CORS.
Never log Authorization, `X-Api-Key`, Clerk secrets, or webhook signatures.

`ApiExceptionHandler` maps `DependencyUnavailableException` to a logged 503
ProblemDetails response; unexpected exceptions become logged 500 responses
without stack traces in the body. Add `code`/`traceId` consistently to auth,
validation, and other error responses. Do not convert request cancellation into
a successful response.

- [ ] **4. Verify policies, token rotation and CORS; commit.**

Use `IAuthorizationService.AuthorizeAsync` to assert Admin read/write, Member
read-only, and unknown-role denial. Exercise actual HTTP 401 responses above.
Test the JWKS retriever with an `IDocumentRetriever` test double returning two
different key sets and verify the production configuration enables refresh.
Test permitted and rejected CORS preflights.

Run authentication and health tests together. Commit
`feat(auth): validate clerk organisation sessions`.

## Task 4: Provision financial organisations and handle Clerk deletion safely

**Depends on:** Tasks 2-3.

**Files:**
- Create: all five `Api\Organisations` files from the file map,
  `Api.Tests\OrganisationTests.cs`, `Api.Tests\ClerkWebhookTests.cs`.
- Modify: `Api\Program.cs`, `Api\Api.csproj`, `FoundationFactory.cs`.

**Interfaces:**
- `ClerkDirectory.IsActiveAsync(string clerkOrganisationId, CancellationToken)` returns `Task<bool>`.
- `OrganisationAccess.FindAsync(Guid id, ClaimsPrincipal actor, CancellationToken)` returns `Task<Organisation?>`.
- Produces: organisation endpoints from the contract, tags `Organisations`,
  operation IDs `CreateCurrentOrganisation`, `GetCurrentOrganisation`, `GetOrganisation`.

- [ ] **1. Add failing organisation boundary tests.**

```csharp
[Fact]
public async Task Member_cannot_initialise_an_organisation()
{
    await using var factory = new FoundationFactory(database.ConnectionString);
    using var member = factory.ClerkClient($"org_{Guid.NewGuid():N}", "member");
    var response = await member.PostAsJsonAsync("/v1/organisations/current",
        new CreateOrganisationRequest("XAF", "Africa/Douala"));
    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
}

[Fact]
public async Task A_different_active_organisation_cannot_read_the_organisation()
{
    await using var factory = new FoundationFactory(database.ConnectionString);
    using var owner = factory.ClerkClient($"org_{Guid.NewGuid():N}");
    var created = await owner.PostAsJsonAsync("/v1/organisations/current",
        new CreateOrganisationRequest("XAF", "Africa/Douala"));
    var organisation = (await created.Content.ReadFromJsonAsync<OrganisationResponse>())!;
    using var other = factory.ClerkClient($"org_{Guid.NewGuid():N}");
    Assert.Equal(HttpStatusCode.NotFound,
        (await other.GetAsync($"/v1/organisations/{organisation.Id}")).StatusCode);
}
```

In `FoundationFactory`, replace only the Clerk directory HTTP transport with a
test `HttpMessageHandler`: return `{"id": requestedId}` for existing test IDs,
404 for explicitly deleted IDs, and 503 for a simulated outage. Keep
`ClerkDirectory` itself real so cache/failure behaviour is tested.

Run `dotnet test Api.Tests\Api.Tests.csproj --filter FullyQualifiedName~OrganisationTests`.
Expect endpoint failures before implementation.

- [ ] **2. Implement directory verification, organisation access and onboarding.**

Use a typed HttpClient against `https://api.clerk.com/v1/` with the backend
secret in its Authorization header. `GET organizations/{escapedId}` returning
200 with matching `id` means active; 404 means absent. Other failures, including
invalid successful JSON, raise `DependencyUnavailableException`.

Cache successful checks for 60 seconds using `TimeProvider` and a per-ID
concurrency gate; do not cache failures as "active". Query the deletion
tombstone before using a cache entry. Inject `TimeProvider.System` in production
and a mutable test subclass for expiry tests.

`OrganisationAccess.FindAsync` loads the requested local ID, rejects
`DisabledAt`, checks the Clerk active-org claim or API-key organisation claim,
then calls the directory. Return null for missing/mismatched/deleted resources;
let explicit dependency errors propagate to the 503 handler.

For organisation creation, validate a supported currency and a valid IANA timezone.
For the timezone check, accept `UTC` or a value for which
`TimeZoneInfo.TryConvertIanaIdToWindowsId(value, out _)` succeeds; do not
accidentally accept a Windows timezone ID merely because the development OS can
resolve it. Keep the supplied IANA identifier in the database.
Use the authenticated organisation ID, never one supplied in the body.
Insert via a transaction with a unique-index conflict handled narrowly:

```csharp
catch (DbUpdateException error) when (
    error.InnerException is PostgresException
    {
        SqlState: PostgresErrorCodes.UniqueViolation,
        ConstraintName: "UX_Organisations_ClerkOrganisationId"
    })
{
    db.ChangeTracker.Clear();
    var existing = await db.Organisations.SingleAsync(
        x => x.ClerkOrganisationId == clerkId, ct);
    return existing.BaseCurrency == request.BaseCurrency && existing.TimeZone == request.TimeZone
        ? Results.Ok(ToResponse(existing))
        : Results.Problem(statusCode: 409, title: "Organisation settings already exist",
            extensions: new Dictionary<string, object?> { ["code"] = "organisation_conflict" });
}
```

`ToResponse(Organisation value)` returns the four-field `OrganisationResponse`
declared above. Only catch the named Clerk-ID uniqueness violation in the
finished implementation; unrelated constraint failures remain errors.
Save an `AuditEvent` with actor `clerk:{sub}` on first creation.
Use one `SaveChangesAsync` call for the organisation and its audit event so EF owns
the implicit transaction. Handle a uniqueness exception only after that failed
transaction has rolled back; do not issue the recovery query inside an aborted
PostgreSQL transaction.

Attach explicit response metadata where a handler returns `IResult`:
creation has `Produces<OrganisationResponse>(201)` and
`Produces<OrganisationResponse>(200)`, plus validation/409 responses; reads have
`Produces<OrganisationResponse>(200)` and 404/503 ProblemDetails. Do not expect
OpenAPI to infer DTO schemas through untyped `Results` branches.

- [ ] **3. Add signature-verified idempotent deletion handling.**

Add Svix 2.7.0. Read the raw body with a size limit of 1 MiB, verify it before
deserialising, and reject malformed/oversized input explicitly:

```csharp
var headers = new WebHeaderCollection
{
    ["svix-id"] = request.Headers["svix-id"].ToString(),
    ["svix-timestamp"] = request.Headers["svix-timestamp"].ToString(),
    ["svix-signature"] = request.Headers["svix-signature"].ToString()
};
new Svix.Webhook(options.WebhookSecret).Verify(rawBody, headers);
```

Catch only `Svix.Exceptions.WebhookVerificationException` for invalid signatures
and return 400 without echoing the payload/signature. Duplicate message IDs
return 204 after confirming the already-committed receipt.

For `organization.deleted`, persist the Clerk-ID tombstone and set the local
organisation's `DisabledAt` if it exists. Commit these effects and the receipt
atomically. Repeated or older create/update notifications must never resurrect
a deleted ID. Other verified event types return 204 without creating a
membership mirror. Never delete organisation rows.

Use the same SDK to sign synthetic payloads in tests:

```csharp
var timestamp = DateTimeOffset.UtcNow;
var id = $"msg_{Guid.NewGuid():N}";
var signature = new Svix.Webhook(testSecret).Sign(id, timestamp, body);
```

- [ ] **4. Verify lifecycle edge cases and commit.**

Test duplicate delivery, invalid signature, deletion before onboarding,
deletion after onboarding, stale updates after deletion, and failure before
transaction commit followed by retry. Assert expired directory-cache entries
do not grant access during an outage; a fresh verified deletion overrides cache.
Verify identical concurrent onboarding creates one organisation.

Run both organisation test classes; commit
`feat(orgs): add clerk-backed organisations`.

## Task 5: Add scoped API-key creation, authentication and revocation

**Depends on:** Tasks 2-4.

**Files:**
- Create: all five `Api\ApiKeys` files from the file map,
  `Api.Tests\ApiKeyTests.cs`.
- Modify: `Api\Program.cs`, `Api\Identity\AuthConstants.cs`,
  `Api\Organisations\OrganisationAccess.cs`.

**Interfaces:**
- `ApiKeyMaterial.Create(Guid id)` returns `(string Token, byte[] Hash)`.
- `ApiKeyMaterial.TryReadId(string token, out Guid id)` validates credential shape.
- `ApiKeyService.CreateAsync(Guid organisationId, CreateApiKeyRequest request, string actorId, CancellationToken)` returns `Task<CreatedApiKeyResponse>`.
- `ApiKeyService.AuthenticateAsync(string token, CancellationToken)` returns `Task<ClaimsPrincipal?>`.
- `ApiKeyService.RevokeAsync(Guid organisationId, Guid keyId, string actorId, CancellationToken)` returns `Task<bool>`; false means not found.
- Produces: scheme `"ApiKey"` and forwarding default scheme `"Alizep"`.

- [ ] **1. Add failing credential boundary tests.**

```csharp
[Fact]
public void Generated_key_contains_256_bits_of_random_secret_and_only_a_hash_is_stored()
{
    var id = Guid.CreateVersion7();
    var first = ApiKeyMaterial.Create(id);
    var second = ApiKeyMaterial.Create(id);
    Assert.StartsWith($"alizep_{id:N}.", first.Token);
    Assert.NotEqual(first.Token, second.Token);
    Assert.Equal(32, first.Hash.Length);
    Assert.True(ApiKeyMaterial.TryReadId(first.Token, out var parsed));
    Assert.Equal(id, parsed);
    Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(first.Token)), first.Hash);
}
```

Add HTTP tests creating an organisation/key as Admin, authenticating an organisation
read with `X-Api-Key`, then revoking and confirming 401. Add Member/key attempts
to create/revoke keys and confirm denial. Run
`dotnet test Api.Tests\Api.Tests.csproj --filter FullyQualifiedName~ApiKeyTests`.

- [ ] **2. Implement key material and persistence.**

```csharp
public static (string Token, byte[] Hash) Create(Guid id)
{
    var secret = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
    var token = $"alizep_{id:N}.{secret}";
    return (token, SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
```

`TryReadId` accepts exactly the prefix, a 32-character `N` format UUID, one dot,
and 43 base64url characters decoding to 32 bytes. Reject excess lengths,
whitespace, malformed encoding and extra separators without querying the DB.

Create requires a trimmed 1-100 character name and a nonempty distinct subset
of the two declared scopes. Save the hash/key and a `key.created` audit event
atomically; return plaintext only in the creation response. Listing maps only
to `ApiKeySummary`. Never put the token/hash into audit metadata.

Authentication loads the ID, rejects revoked keys, and compares hashes using
`CryptographicOperations.FixedTimeEquals`. Validate the organisation and Clerk
organisation through the access rules before returning identity claims:

```csharp
var claims = new List<Claim>
{
    new("sub", $"api-key:{key.Id}"),
    new("alizep:organisation", key.OrganisationId.ToString()),
    new("alizep:key-id", key.Id.ToString())
};
claims.AddRange(key.Scopes.Select(scope => new Claim("alizep:scope", scope)));
return new ClaimsPrincipal(new ClaimsIdentity(claims, "ApiKey"));
```

Revocation updates only a key belonging to the requested organisation. Use a
transaction and conditional `RevokedAt == null` update so concurrent repeated
revocations create at most one `key.revoked` event. Return 204 for an already
revoked matching key; do not physically delete it.

- [ ] **3. Wire scheme selection and admin-only management endpoints.**

```csharp
builder.Services.AddAuthentication("Alizep")
    .AddPolicyScheme("Alizep", null, options =>
        options.ForwardDefaultSelector = context =>
            context.Request.Headers.ContainsKey("X-Api-Key") ? "ApiKey" : "Clerk")
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>("ApiKey", null);
```

Retain Task 3's Clerk scheme registration. The custom handler returns NoResult
when no key header exists, Fail for invalid/revoked credentials, and Success
only for the principal produced above. Dependency outages remain 503.

Map management routes with `RequireAuthorization("ClerkAdmin")`; resolve
organisation access before touching keys. Tag them `ApiKeys`, with operation IDs
`ListApiKeys`, `CreateApiKey`, and `RevokeApiKey`.
Declare `Produces<ApiKeySummary[]>(200)` on the list,
`Produces<CreatedApiKeyResponse>(201)` on creation, and `Produces(204)` on
revocation, with their documented error responses. Never expose entity models
as response schemas.

- [ ] **4. Verify scope/tenant boundaries and commit.**

Assert a read key can read only its organisation; a write-only key cannot read;
both credentials together produce 400; malformed/revoked keys produce 401;
keys cannot invoke management endpoints; and deleted Clerk organisations deny
key access. Query the DB to assert no plaintext credential was persisted.
Commit `feat(auth): add organisation api keys`.

## Task 6: Establish the static frontend and generated API boundary

**Depends on:** Tasks 1-5.

**Files:**
- Replace: `web\package.json`, `web\tsconfig.json`.
- Create: `.node-version`, `web\next.config.ts`, `web\eslint.config.mjs`,
  `web\vitest.config.ts`, `web\tests\setup.ts`, `web\scripts\generate-api.mjs`,
  `web\lib\api.ts`, `web\lib\generated\api.ts`, `web\tests\api.test.ts`,
  `Api\Http\OpenApiSecurityTransformer.cs`, `Api.Tests\OpenApiTests.cs`,
  generated `Api\openapi.json`, `web\app\layout.tsx`, `web\app\page.tsx`.
- Remove: `web\package-lock.json`, `web\.eslintrc.json`, `web\next.config.js`,
  obsolete Firebase/store/API files and old route-group pages listed below.
- Modify: `web\pnpm-lock.yaml`, `Api\Program.cs`.

**Interfaces:**
- Produces: generated `Api` class and contract DTOs in `web\lib\generated\api.ts`.
- Produces: `createApi(baseUrl: string, getToken: () => Promise<string | null>): Api<unknown>`.
- Produces: `ApiError` with numeric `status`, safe `message`, and optional `code`.
- Produces: validated `ApiError.fieldErrors: Record<string, string[]>`.
- Produces: scripts `lint`, `typecheck`, `test`, `build`, `api:generate`, `test:e2e`.

- [ ] **1. Remove only the obsolete replacement frontend and establish manifests.**

Remove these inspected files, preserving public logos/favicon:

```text
web\app\(auth)\layout.tsx
web\app\(auth)\login\page.tsx
web\app\(dashboard)\layout.tsx
web\app\(dashboard)\page.tsx
web\app\(dashboard)\globals.css
web\app\page.module.css
web\components\AuthStateLoader.tsx
web\components\FirebaseAuth.tsx
web\components\LogoutListItem.tsx
web\components\ThemeRegistry\ThemeRegistry.tsx
web\plugins\axios.ts
web\plugins\firebase.ts
web\store\auth-slice.ts
web\store\bound-store.ts
web\store\types.ts
web\store\user-slice.ts
web\models\api.ts
```

Do not read or copy secrets from old environment files. Remove obsolete
Firebase/legacy public settings by name when configuring the new build, and
document only the new environment variable names.

Set `.node-version` to `24.21.0` and `packageManager` to `pnpm@12.10.1`.
Use the exact package table, a single pnpm lock, strict TypeScript, bundler
module resolution, and `@/*` mapped to `./*` because this app uses root folders.
Do not add Firebase, Axios, Redux or Zustand without a demonstrated requirement.

Use these scripts; the two browser-test commands deliberately separate offline
static checks from tests requiring live development Clerk resources:

```json
{
  "scripts": {
    "dev": "next dev",
    "build": "next build",
    "lint": "eslint .",
    "typecheck": "tsc --noEmit",
    "test": "vitest run",
    "api:generate": "node scripts/generate-api.mjs",
    "test:e2e": "playwright test foundation.spec.ts",
    "test:e2e:clerk": "playwright test clerk.spec.ts",
    "format": "prettier --write .",
    "format:check": "prettier --check ."
  }
}
```

```ts
import type { NextConfig } from "next";
const config: NextConfig = { output: "export", trailingSlash: true };
export default config;
```

```js
import { defineConfig, globalIgnores } from "eslint/config";
import nextVitals from "eslint-config-next/core-web-vitals";
import nextTypescript from "eslint-config-next/typescript";
export default defineConfig([
  ...nextVitals, ...nextTypescript,
  globalIgnores([".next/**", "out/**", "lib/generated/**"]),
]);
```

Use `eslint .`, not removed `next lint`. Pin the baseline package versions before
`corepack pnpm@12.10.1 --dir web install`; resolve any peer conflict rather than suppress
it with legacy-peer or force options.

Use the explicit `pnpm@12.10.1` Corepack selector when invoking from the
repository root: Corepack otherwise resolves its version before pnpm processes
`--dir web`, so the nested `packageManager` field alone is insufficient.

- [ ] **2. Add the OpenAPI contract test and export.**

```csharp
[Fact]
public async Task Public_contract_can_be_exported_without_live_clerk_credentials()
{
    await using var factory = new FoundationFactory();
    using var client = factory.CreateClient();
    var response = await client.GetAsync("/openapi/v1.json");
    response.EnsureSuccessStatusCode();
    var json = await response.Content.ReadAsStringAsync();
    using var document = JsonDocument.Parse(json);
    Assert.StartsWith("3.0.", document.RootElement.GetProperty("openapi").GetString());
    Assert.True(document.RootElement.GetProperty("paths").TryGetProperty("/v1/me", out _));
    Assert.False(document.RootElement.GetProperty("paths")
        .TryGetProperty("/internal/clerk/webhook", out _));
    if (Environment.GetEnvironmentVariable("ALIZEP_OPENAPI_OUTPUT") is { Length: > 0 } path)
        await File.WriteAllTextAsync(path, json + Environment.NewLine);
}
```

The optional output path selects export mode; the schema assertions run on
every test invocation. Add assertions for operation IDs, DTO properties, error
schemas, and authentication alternatives. Expose no credential hash in any schema.

Register ClerkBearer and ApiKey security schemes using a document transformer.
Apply the Clerk-only requirement to all phase-1 operations except
`GetOrganisation`, which permits either scheme:

```csharp
OpenApiSecurityRequirement Requirement(string name) => new()
{
    [new OpenApiSecuritySchemeReference(name, document)] = []
};
foreach (var operation in document.Paths.Values
    .SelectMany(path => path.Operations?.Values.AsEnumerable()
        ?? Enumerable.Empty<OpenApiOperation>()))
{
    operation.Security = operation.OperationId == "GetOrganisation"
        ? [Requirement("ClerkBearer"), Requirement("ApiKey")]
        : [Requirement("ClerkBearer")];
}
```

Use `IOpenApiDocumentTransformer`, `document.Components.SecuritySchemes`,
HTTP bearer for Clerk and header API-key for `X-Api-Key`; security alternatives
are separate requirements, not a requirement for both credentials.

Run with explicit export destination:

```powershell
$env:ALIZEP_OPENAPI_OUTPUT = Join-Path (Get-Location) 'Api\openapi.json'
dotnet test Api.Tests\Api.Tests.csproj --filter FullyQualifiedName~OpenApiTests
```

- [ ] **3. Generate the client and add failing authenticated-request tests.**

```js
import path from "node:path";
import { generateApi } from "swagger-typescript-api";
await generateApi({
  input: path.resolve(import.meta.dirname, "../../Api/openapi.json"),
  output: path.resolve(import.meta.dirname, "../lib/generated"),
  name: "api.ts",
  httpClientType: "fetch",
  generateClient: true,
  modular: false,
  moduleNameFirstTag: true,
});
```

```ts
it("does not send a request without a Clerk token", async () => {
  const transport = vi.spyOn(globalThis, "fetch");
  const api = createApi("https://api.alizep.test", async () => null);
  await expect(api.identity.getMe()).rejects.toThrow("Sign in is required");
  expect(transport).not.toHaveBeenCalled();
});
```

Also test bearer header injection, caller abort-signal preservation, 401/403/503
ProblemDetails, malformed error responses, and no automatic mutation retries.
The generated method names must match operation IDs/tags; correct generator
configuration rather than hand-edit generated code.

- [ ] **4. Implement the authenticated transport and minimal static shell.**

```ts
export function createApi(
  baseUrl: string, getToken: () => Promise<string | null>,
): Api<unknown> {
  return new Api({
    baseUrl,
    customFetch: async (input, init) => {
      const token = await getToken();
      if (!token) throw new Error("Sign in is required");
      const headers = new Headers(init?.headers);
      headers.set("Authorization", `Bearer ${token}`);
      const response = await fetch(input, { ...init, headers });
      if (!response.ok) {
        let body: unknown;
        try {
          body = await response.json();
        } catch (error) {
          if (error instanceof SyntaxError)
            throw new ApiError(response.status, "The API returned an invalid error response");
          throw error;
        }
        if (typeof body !== "object" || body === null ||
            !("title" in body) || typeof body.title !== "string")
          throw new ApiError(response.status, "The API returned an invalid error response");
        throw new ApiError(response.status, body.title,
          "code" in body && typeof body.code === "string" ? body.code : undefined,
          readFieldErrors(response.status, "errors" in body ? body.errors : undefined));
      }
      return response;
    },
  });
}
```

Define the error and field validation helper in `web\lib\api.ts`:

```ts
export class ApiError extends Error {
  constructor(
    public readonly status: number,
    message: string,
    public readonly code?: string,
    public readonly fieldErrors: Record<string, string[]> = {},
  ) { super(message); }
}

function readFieldErrors(status: number, value: unknown): Record<string, string[]> {
  if (value === undefined) return {};
  if (typeof value !== "object" || value === null || Array.isArray(value))
    throw new ApiError(status, "The API returned invalid field errors");
  const result: Record<string, string[]> = {};
  for (const [field, messages] of Object.entries(value)) {
    if (!Array.isArray(messages) ||
        !messages.every((item): item is string => typeof item === "string"))
      throw new ApiError(status, "The API returned invalid field errors");
    result[field] = messages;
  }
  return result;
}
```

A JSON parse failure
must surface as an explicit invalid-response error, not be mistaken for a
successful API response. Preserve network/abort failures without relabelling
them as authentication errors.

For this task's independent build, create a minimal root `app\layout.tsx`
and `app\page.tsx` displaying the application name and a foundation heading.
Task 7 replaces that shell with working authentication; do not add fake
financial totals or nonfunctional ledger screens.

Configure Vitest with the React plugin, jsdom, test globals, and jest-dom setup.
The setup file calls Testing Library `cleanup()` and `vi.restoreAllMocks()` in
`afterEach`; tests must not leak fetch spies or authentication state.
Keep Playwright specs out of Vitest:

```ts
import { fileURLToPath } from "node:url";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";
export default defineConfig({
  plugins: [react()],
  resolve: { alias: { "@": fileURLToPath(new URL(".", import.meta.url)) } },
  test: {
    globals: true,
    environment: "jsdom",
    include: ["tests/**/*.test.{ts,tsx}"],
    setupFiles: ["./tests/setup.ts"],
  },
});
```

Run:

```powershell
corepack pnpm@12.10.1 --dir web run api:generate
corepack pnpm@12.10.1 --dir web run test -- tests/api.test.ts
corepack pnpm@12.10.1 --dir web run typecheck
corepack pnpm@12.10.1 --dir web run build
```

Expected: generated client compiles under TypeScript 7, tests pass, and `out`
contains a static root page. Commit `feat(web): add static typed api foundation`.

## Task 7: Add Clerk organisation onboarding and organisation-isolated UI state

**Depends on:** Tasks 3-4 and 6.

**Files:**
- Create: `web\components\Providers.tsx`, `web\components\OrganisationBoundary.tsx`,
  `web\lib\use-api.ts`, onboarding/dashboard/settings pages,
  `web\tests\organisation.test.tsx`.
- Replace: root layout/page and `web\components\ThemeRegistry\theme.ts`.

**Interfaces:**
- `useApi(): Api<unknown>` obtains tokens through Clerk's `getToken`.
- `OrganisationBoundary({ children }: { children: React.ReactNode })` gates
  loading/signed-out/no-organisation/uninitialised/error states.
- Dashboard shows an actual `OrganisationResponse`, not financial placeholders.

- [ ] **1. Add failing UI state tests with mocked Clerk hooks.**

Use Vitest module mocks only in tests. Cover each state explicitly:

```ts
it("does not grant members organisation-creation controls", async () => {
  authState.isLoaded = true;
  authState.isSignedIn = true;
  authState.orgId = "org_member";
  authState.orgRole = "org:member";
  mockGetCurrentOrganisation.mockRejectedValue(
    new ApiError(404, "Organisation not initialised", "organisation_not_initialised"),
  );
  render(<Providers><DashboardPage /></Providers>);
  expect(await screen.findByText("An admin must set up accounting for this organisation."))
    .toBeInTheDocument();
  expect(screen.queryByRole("button", { name: "Save accounting settings" })).not.toBeInTheDocument();
});
```

Define `authState` in `vi.hoisted` with the fields above, a test `userId`, and
`getToken: vi.fn(async () => "test-session")`. Mock `useApi` to return the
generated method surface used by the page, with `mockGetCurrentOrganisation`
declared as `vi.fn`. Do not add authentication bypasses to application code.

Run `corepack pnpm@12.10.1 --dir web run test -- tests/organisation.test.tsx`; expect
missing-component/behaviour failures before implementation.

- [ ] **2. Implement static-compatible providers and lifecycle cleanup.**

Root server layout wraps content in ClerkProvider (without `dynamic`) and MUI's
Next.js 16 AppRouterCacheProvider. Version 9.4.0 was checked to export
`@mui/material-nextjs/v16-appRouter`; use that entry and recheck it if the
selected package version changes.

Use MUI theme/CssBaseline and an organisation-keyed query subtree:

```tsx
function QueryScope({ children }: { children: React.ReactNode }) {
  const [client] = useState(() => new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  }));
  useEffect(() => () => {
    void client.cancelQueries();
    client.clear();
  }, [client]);
  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}

export function Providers({ children }: { children: React.ReactNode }) {
  const { userId, orgId } = useAuth();
  return (
    <ThemeProvider theme={theme}>
      <CssBaseline />
      <QueryScope key={`${userId ?? "signed-out"}:${orgId ?? "no-org"}`}>
        {children}
      </QueryScope>
    </ThemeProvider>
  );
}
```

The root layout places this component inside ClerkProvider. Keep theme on
local/system fonts in the foundation to avoid a build-time remote font fetch.

`useApi` memoises `createApi` with `getToken`, the public API URL, and active
user/organisation identity. Require a valid configured API URL; no localhost
production fallback. Query functions pass TanStack's AbortSignal to the
generated request and include the active Clerk organisation ID in query keys.

- [ ] **3. Implement real onboarding, dashboard and organisation controls.**

Public root offers Clerk sign-in and user controls. Use modal/hosted sign-in
without server routes. Use Clerk's organisation switcher/create/profile
components with static-compatible routing; embedded profile/create views use
hash routing, not unexportable catch-all Next.js pages.

Onboarding shows currency (`XAF`, `NGN`, `USD`, `EUR`) and timezone inputs.
Submit `CreateCurrentOrganisation`; handle 201/200 success and visible 409
conflict without silently replacing settings.

Dashboard fetches `GetCurrentOrganisation` only after Clerk is loaded and an
organisation is active. Display the real organisation ID, base currency and
timezone. An Admin with `organisation_not_initialised` can open onboarding;
a Member gets the message tested above. Other 404/errors do not masquerade as
onboarding.

Settings expose Clerk organisation management and a slot for Task 8's key
manager. Never rely on `orgRole` in the browser as the sole access check.
If query parameters are read, wrap the client subtree in Suspense with a
visible loading fallback so static export succeeds.

- [ ] **4. Verify state isolation and static export; commit.**

Add tests for signed-out/loading states, missing active organisation, successful
Admin onboarding, Member read-only dashboard, real API errors, and A-to-B
organisation switching while A's request is pending. After switching, neither
late responses nor cached data from A may appear in B.

Run organisation tests, typecheck and static build using a development Clerk
publishable key. Do not put a Clerk backend secret in a `NEXT_PUBLIC_` variable.
Commit `feat(web): add clerk organisation onboarding`.

## Task 8: Expose safe integration-key management and verify real static auth

**Depends on:** Tasks 5-7.

**Files:**
- Create: `web\components\ApiKeyManager.tsx`, `web\tests\api-keys.test.tsx`,
  `web\playwright.config.ts`, `web\e2e\foundation.spec.ts`,
  `web\e2e\clerk.spec.ts`.
- Modify: `web\app\settings\page.tsx`, `web\package.json`.

**Interfaces:**
- `ApiKeyManager({ organisationId }: { organisationId: string })` is rendered
  only for a Clerk Admin; the API independently enforces that role.
- Create/list/revoke use the generated `apiKeys` operations.
- Raw key appears only in local component state after creation.

- [ ] **1. Add failing tests for one-time secret display and role restrictions.**

```tsx
it("clears the newly created key when the organisation changes", async () => {
  const view = render(<ApiKeyManager organisationId={firstOrganisationId} />);
  fireEvent.change(screen.getByLabelText("Key name"), { target: { value: "Order sender" } });
  fireEvent.click(screen.getByLabelText("Read financial data"));
  fireEvent.click(screen.getByRole("button", { name: "Create API key" }));
  expect(await screen.findByLabelText("New API key")).toHaveValue(createdToken);
  view.rerender(<ApiKeyManager organisationId={secondOrganisationId} />);
  expect(screen.queryByLabelText("New API key")).not.toBeInTheDocument();
});
```

Use fixed noncredential test strings for `createdToken`, UUID strings for the
organisation IDs, and mocks returning the declared `CreatedApiKeyResponse`.
Wrap the test component in a fresh QueryClientProvider if its list uses
TanStack Query; reuse that wrapper when rerendering so the test exercises a
changed organisation rather than unrelated provider teardown.
Test that list responses expose no secret and failed creation never displays
success. Run the key UI test before implementing the component.

- [ ] **2. Implement creation/list/revocation with explicit secret lifetime.**

Require a name and at least one scope; show server field errors. Disable the
submit button while pending and do not automatically retry credential creation.

```tsx
const [createdKey, setCreatedKey] = useState<{
  organisationId: string; token: string;
} | null>(null);
const newToken = createdKey?.organisationId === organisationId ? createdKey.token : null;
useEffect(() => {
  setCreatedKey(null);
}, [organisationId]);
```

On successful creation, store the organisation ID captured when the request
started with the returned token. The synchronous ownership check above prevents
a late response from exposing the old organisation's key in a new organisation.

Do not cache the raw creation response in TanStack Query, browser storage,
URLs, logs or analytics. Keep it in the component only; clearing/unmounting
removes it. Copy to clipboard only after an explicit user action and surface
clipboard failures. Revocation requires confirmation and refreshes metadata.
No delete button physically removes credential history.

Show "Copy this key now. It will not be shown again." and provide a dismissal
action. Member settings omit key-management controls; a crafted request still
fails at the API.

- [ ] **3. Add browser checks against exported files, not `next dev`.**

```ts
export default defineConfig({
  testDir: "./e2e",
  use: { baseURL: "http://127.0.0.1:4173" },
  webServer: {
    command: "pnpm exec serve out -l 4173",
    url: "http://127.0.0.1:4173",
    reuseExistingServer: false,
  },
});
```

A public smoke test checks HTTP 200 for `/`, `/dashboard/`, `/onboarding/`,
and `/settings/`, and reloads a URL with a query parameter without a 404.
It does not claim successful authentication when using a synthetic build key.

Put real Clerk tests in a separately selected `clerk.spec.ts`:

```ts
test("authenticates against the static export", async ({ page }) => {
  test.setTimeout(120_000);
  const emailAddress = process.env.ALIZEP_E2E_EMAIL;
  const organisationId = process.env.ALIZEP_E2E_ORGANISATION_ID;
  if (!emailAddress || !organisationId || !process.env.CLERK_SECRET_KEY)
    throw new Error("A development Clerk test user, organisation and backend key are required");
  await page.goto("/");
  await clerk.signIn({ page, emailAddress });
  await page.evaluate(async (id) => {
    const client: unknown = Reflect.get(window, "Clerk");
    if (typeof client !== "object" || client === null ||
        !("setActive" in client) || typeof client.setActive !== "function")
      throw new Error("Clerk did not initialise");
    await client.setActive({ organization: id });
  }, organisationId);
  await page.goto("/dashboard/");
  await expect(page.getByRole("heading", { name: "Dashboard" })).toBeVisible();
  await page.waitForTimeout(70_000);
  await page.reload();
  await expect(page.getByRole("heading", { name: "Dashboard" })).toBeVisible();
  await clerk.signOut({ page });
  await expect(page.getByRole("button", { name: "Sign in" })).toBeVisible();
});
```

The development test user must belong to the configured mapped organisation.
The deliberate 70-second wait exercises renewal beyond the 60-second token
lifetime and five-second validation skew; it is not a generic UI timing delay.
Use Clerk testing setup as documented and obtain user approval before creating
test identities or changing memberships. Never run this against production.
Add a second scenario for Member denial and session renewal beyond the selected
60-second JWT lifetime; verify API requests acquire refreshed tokens.

- [ ] **4. Run UI and available browser checks; record any live-auth blocker.**

Run unit/type/static checks, then `playwright test foundation.spec.ts`.
Run `playwright test clerk.spec.ts` only with the approved development resources.
If those are unavailable, explicitly leave live-auth acceptance incomplete;
mocked hooks and successful static builds are not substitutes.
Commit `feat(web): add integration key management`.

## Task 9: Add reproducible foundation checks without deploying the rewrite

**Depends on:** Tasks 1-8.

**Files:**
- Create: `.github\workflows\foundation.yml`, `scripts\verify-foundation.ps1`,
  `Api\README.md`.
- Modify: `.github\workflows\ci.yml`, `.pre-commit-config.yaml`,
  `web\README.md`, `.github\copilot-instructions.md`.

**Interfaces:**
- Produces: `pwsh -File scripts\verify-foundation.ps1`, returning nonzero on
  any failed backend, generated-contract, frontend or static-build check.
- Produces: pull-request/push checks, not production deployment.
- Preserves the approved phase-5 final CI/CD task.

- [ ] **1. Add the local check script and verify it detects a failure.**

```powershell
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $env:ALIZEP_OPENAPI_OUTPUT = Join-Path $repo 'Api\openapi.json'
    dotnet restore Api\Api.slnx --locked-mode
    if ($LASTEXITCODE) { throw 'Backend restore failed' }
    dotnet test Api\Api.slnx -c Release --no-restore
    if ($LASTEXITCODE) { throw 'Backend tests failed' }
    corepack pnpm@12.10.1 --dir web install --frozen-lockfile
    if ($LASTEXITCODE) { throw 'Frontend restore failed' }
    foreach ($script in @('api:generate', 'lint', 'typecheck', 'test', 'build')) {
        corepack pnpm@12.10.1 --dir web run $script
        if ($LASTEXITCODE) { throw "Frontend $script failed" }
    }
    git diff --exit-code -- Api/openapi.json web/lib/generated/api.ts
    if ($LASTEXITCODE) { throw 'Generated contract differs; regenerate and review it' }
}
finally {
    Pop-Location
}
```

Do not put secrets in this script. Require the documented public frontend
configuration for the build. Test failure propagation using a deliberately
failing temporary test created inside the execution worktree, then remove only
that named temporary file and verify the normal check passes.

- [ ] **2. Add foundation CI with pinned actions and no deployment permissions.**

Use pull_request and push-to-main triggers, `permissions: contents: read`,
Ubuntu with Docker for Testcontainers, and the same pinned SDK/Node/pnpm as
local execution. Resolve these verified action tags to the recorded commits:

```yaml
steps:
  - uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
  - uses: actions/setup-node@820762786026740c76f36085b0efc47a31fe5020 # v7.0.0
    with:
      node-version: 24.21.0
  - uses: pnpm/action-setup@ea17c68df8912ef543352723c149a84f56e3d413 # v6.1.0
    with:
      version: 12.10.1
  - uses: actions/setup-dotnet@a98b56852c35b8e3190ac28c8c2271da59106c68 # v6.0.0
    with:
      dotnet-version: 10.0.401
  - name: Configure offline build values
    shell: pwsh
    run: |
      $key = 'pk_test_' + [Convert]::ToBase64String(
        [Text.Encoding]::UTF8.GetBytes('clerk.alizep.test$'))
      "NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY=$key" >> $env:GITHUB_ENV
      "NEXT_PUBLIC_API_URL=https://api.alizep.test" >> $env:GITHUB_ENV
  - name: Verify foundation
    shell: pwsh
    run: ./scripts/verify-foundation.ps1
```

Supply a nonproduction public API URL and either an approved development Clerk
publishable key or a syntactically valid synthetic build-only key. The latter
supports offline build checks only. Live Clerk browser checks run only in a
separate trusted environment with approved secrets; never expose secrets to
untrusted pull-request code.

Gate the existing `web` deployment job in `.github\workflows\ci.yml` behind
`vars.ALIZEP_V2_RELEASE_ENABLED == 'true'`, disabled until phase-5 approval.
This prevents a foundation merge from deploying an incomplete rewrite.
Leave the legacy `firebase` job's behaviour unchanged.

Do not upload raw API credentials, test authentication state, or environment
files as artifacts. If uploading build/test artifacts, use
`actions/upload-artifact@cf430e030ddbb5b0abf93d22962f4752f3646cd9` (v7.0.2)
with explicit paths and a short retention policy.

- [ ] **3. Align hooks and documentation with the new stack.**

Scope the existing ESLint 8 pre-commit hook away from `web`; add a local hook
that runs the workspace's `corepack pnpm@12.10.1 --dir web run lint` for web changes,
with `pass_filenames: false`. Do not silently change legacy frontend linting.
Scope the old Prettier hook away from `web` too, and add a local hook using
workspace Prettier 3.9.9. Add `format`/`format:check` scripts and
`web\.prettierignore` entries for `.next`, `out`, `node_modules`, and
`lib/generated` so generated API output is not hand-reformatted.

Document:

```text
API runtime:
  ConnectionStrings__Postgres
  Clerk__Issuer
  Clerk__AuthorizedParties__0
  Clerk__BackendSecret
  Clerk__WebhookSecret
  Cors__Origins__0

Static frontend build:
  NEXT_PUBLIC_API_URL
  NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY

Trusted development browser tests only:
  CLERK_SECRET_KEY
  ALIZEP_E2E_EMAIL
  ALIZEP_E2E_ORGANISATION_ID
```

Include exact setup/migration/test commands; explain that local development
requires PostgreSQL/Docker and a development Clerk organisation, with Admin and
Member roles. Document OIDC/JWKS origin assumptions, 60-second session policy,
webhook registration, API-key plaintext lifetime, and static routing.

Update contributor instructions to describe the implemented phase-1 stack
without pretending ledger/reporting/migration phases already exist.

- [ ] **4. Run the full foundation check and commit.**

Run the local verification script and the static browser smoke test. Inspect
the workflow diff to confirm no production deploy was added and the Firebase
job remains unchanged. Record live Clerk tests separately if credentials were
not available. Commit `ci: verify rewrite foundation without deployment`.

## Self-review and phase boundary

Before presenting this plan for execution:

- Confirm task dependencies, produced method names and generated operation IDs
  agree across backend, client, tests and UI.
- Confirm each removed path belongs to the replacement stack, not the legacy
  applications or user environment.
- Confirm Clerk roles are not mirrored as application-owned memberships,
  API keys cannot administer themselves, and deleted organisations fail closed.
- Confirm the selected package peers and exact MUI Next.js export resolve;
  do not hide incompatibility with compiler casts or disabled checks.
- Confirm no task implements financial balances, FIFO, credit limits, Cloud Run
  Jobs, or a Next.js server.
- Confirm phase-1 build success is not described as production readiness.

Phase-1 acceptance requires working real Clerk sign-in/session renewal against
the static export, organisation isolation, Admin/Member policy enforcement,
scoped key lifecycle, PostgreSQL migrations and the foundation checks. If live
development resources are unavailable, report that acceptance as blocked.

The next phase is ledger/currency specification and implementation. The approved
final CI/CD, Cloud Run/Tasks/Scheduler provisioning verification, migration
rehearsal, production smoke checks, and cutover gates remain in phase 5; this
plan does not authorise them.

## Commit and execution conventions

Each task ends in a focused Conventional Commit after its checks pass.
Include the required trailers in every execution commit:

```text
Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>
Copilot-Session: c2fb5ad1-66ab-4b29-9ce9-75bf189a1fc5
```

Execution in a future session uses that session's required trailer. Do not
amend existing commits or push without instruction. Create an isolated worktree
at execution time through the worktree skill if isolation is chosen.
