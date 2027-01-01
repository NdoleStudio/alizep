# Copilot Instructions

## Start every Copilot session

Before answering the first repository question or making changes, read
[the engineering handoff](../docs/architecture.md) and then
[the algorithms and worked examples](../docs/algorithms.md) in full from
the current checkout. Do this once per session without waiting for the
user to request it. Read long files in sections if necessary. If either
file is unavailable, say which one; do not substitute prior chat history.

Check `git status -sb` and recent commits against the handoff baseline.
For continuation work, also check `git worktree list`, open and recently
merged PRs, and current CI. Treat historical plans as context, not a task
queue. Start only the work the user requested.

## Before architectural changes

Follow the handoff's change checklist and relevant source/test map.
Verify the current implementation and tests against the approved specifications
linked there. Flag discrepancies rather than silently inventing financial rules.
In the same PR, update the affected guide, regression examples and contracts
when changing an invariant, storage boundary, algorithm or operational limit.
Check [cutover gates](../docs/cutover.md) before any release work.

## UI design review

After creating or changing each user-facing UI element, run the `unslop`
skill on it in context before considering it complete. Inspect the rendered
desktop and mobile views, refine the design, and verify the result. Keep
Alizep's branding, keyboard access, financial precision and review steps.
If the skill is unavailable, say so and perform the visual review manually.

## Repository boundaries

Alizep implements the foundation, ledger, reporting and financial UI; it is
not a completed production migration or deployment. The previous applications
live in `NdoleStudio/alizep-legacy`.

| Path            | Implemented stack                                                                                   |
| --------------- | --------------------------------------------------------------------------------------------------- |
| `api\Api`       | .NET 10 minimal APIs, EF Core/Npgsql, PostgreSQL 18.6, Clerk sessions and scoped API keys           |
| `api\Api.Tests` | xUnit v3/Microsoft.Testing.Platform, Testcontainers PostgreSQL, controlled Clerk transport          |
| `web`           | Next.js 16.4 static export, React 19.3, TypeScript 7, MUI 9, public Clerk React SDK, TanStack Query |

Phase 1 implements identity, organisation onboarding/reads, lifecycle tombstones,
scoped integration-key management, generated contracts and checks. Phase 2B adds
the account chart and versioned rate administration. Forward journal posting
supports opening balances, collections, expenses, transfers, exchanges,
funding and liability repayments. Phase 3A publishes daily
movement snapshots. Statements, wallet valuations and bounded journal correction
replay are implemented. Daily reporting has opt-in Cloud Tasks delivery and
recovery. Queued corrections, historical insertions and rate previews require
the additional `ReportJobs__CorrectionsEnabled` setting. Read valuation history
through `PublishedValuations`, never the private staging rows. Resolve published
entry quotes with `RatePointId ?? ProposedRateId`. Only the initiating Admin
can confirm a queued rate preview. Offline migration evidence tools
and the gated Pages workflow do not constitute live migration or deployment.

## Rewrite conventions

- Keep both projects in lowercase `api` alongside `api\Api.slnx`. Preserve the
  project names `Api` and `Api.Tests`. The modular minimal API owns persistence and authorisation.
  Do not copy the legacy Controller/Service/Repository architecture into it.
- Use `ConnectionStrings__Postgres`; explicitly apply EF migrations, never
  `EnsureCreated` or startup `Migrate`. Direct/session-affine PostgreSQL is
  required for lifecycle advisory locks.
- Clerk owns memberships/roles. v2 RS256 sessions require the configured HTTPS
  issuer/JWKS origin, exact `azp`, `iat`/`nbf`/`exp`, <=60-second lifetime and
  five-second clock skew. Admin can write; Member is read-only; unknown roles
  fail closed. Do not introduce a local membership authority.
- API keys use `X-Api-Key`, are scoped to one organisation, and cannot administer
  keys. Store only the SHA-256 digest; plaintext exists only in the creation
  response and transient UI reveal, never logs/storage/query caches.
- Public `/v1` contract: OpenAPI 3.0, typed camelCase DTOs and ProblemDetails
  (`code`, `traceId`, validation `errors`), not legacy response wrappers.
  OpenAPI is available only in Development/Testing.
- Static `web\out` is built with `output: "export"` and `trailingSlash: true`.
  No Next server, Server Actions, middleware, Workers, OpenNext or vinext.
- For frontend branding, use `assets\04-accounting.svg` for the full logo and
  `assets\04-accounting-mark.svg` for compact spaces. Follow the
  [logo and static export guidance](../web/README.md#alizep-logos).
- Use public `@clerk/react` 6.17.6 throughout. The Next provider imports Server
  Actions and fails static export. Clerk controls use modal/hash routing.
  For Clerk MCP lookups use the `alizep.com` project.
- Use `useApi`/`createApi` and the generated fetch client, not Axios or raw
  generated-client instances. Preserve abort/lifecycle handling, fresh session
  tokens, organisation-keyed queries and identity-change cache clearing.
- Financial rules belong in the API, not frontend calculations. Future financial
  mutations require idempotency keys; do not invent financial behavior here.

## Toolchain and commands

PowerShell commands below run from the repository root. Do not assume a previous
tool call's directory or environment survives.

Pins: .NET SDK 10.0.401, Node 24.21.0, pnpm 12.10.1. ESLint 9.39.5 uses the
isolated `web\tooling\eslint` TypeScript 6.0.3 workspace; app/build use TS 7.0.2.
Keep strict peers, 24-hour strict release-age quarantine and the narrow
`unrs-resolver@1.12.2` build allowance. Playwright is 1.63.0, not quarantined
1.64.0. Do not bypass peers or supply-chain checks. Commit manifest/lock changes
together; only restore/install dependencies after manifest changes or a missing
dependency failure (the verification script intentionally validates locked installs).

```powershell
# Explicit offline public values; cannot authenticate to Clerk:
$env:NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY = 'pk_test_' + [Convert]::ToBase64String(
  [Text.Encoding]::UTF8.GetBytes('clerk.alizep.test$'))
$env:NEXT_PUBLIC_API_URL = 'https://api.alizep.test'
pwsh -NoProfile -File scripts\verify-foundation.ps1
```

This discovers existing Windows `.tools` installations without global changes.
Requires Docker/Linux containers; CI uses pinned setup actions instead.
It runs locked restore/build/all backend tests, frozen pnpm install, deterministic
schema/client regeneration with independent worktree/index-to-HEAD drift detection,
lint/type/unit/format/build and actual default offline Playwright.
It returns nonzero on failure.

With pinned tools on PATH in the current process:

```powershell
dotnet restore api\Api.slnx --locked-mode
dotnet build api\Api.slnx -c Release --no-restore
dotnet test --solution api\Api.slnx -c Release --no-build --no-restore
dotnet tool restore
dotnet ef database update --project api\Api\Api.csproj
dotnet run --project api\Api\Api.csproj --no-launch-profile -- --urls http://localhost:8080
corepack pnpm@12.10.1 --dir web install --frozen-lockfile
corepack pnpm@12.10.1 --dir web run dev
```

MTP requires `--project`/`--solution`, not positional `dotnet test` paths.
xUnit selectors follow `--`, e.g. `-- --filter-class '*OpenApiTests'`.
pnpm 12 script selectors do **not** need an extra `--`.
Web scripts: `lint`, `typecheck`, `test`, `format`, `format:check`, `build`,
`api:generate`, `test:e2e`, and separately `test:e2e:clerk`.
Export schema through `OpenApiTests` with `ALIZEP_OPENAPI_OUTPUT` set, then run
`api:generate`. Commit `api\Api\openapi.json` and `web\lib\generated\api.ts` together;
never hand-edit or reformat generated output.

## Configuration and live acceptance

API runtime: `ConnectionStrings__Postgres`, `Clerk__Issuer`,
`Clerk__AuthorizedParties__0`, `Clerk__BackendSecret`, `Clerk__WebhookSecret`,
`Cors__Origins__0`. Optional `Clerk__BackendApiUrl` defaults to
`https://api.clerk.com/v1/`. See `api\README.md` for migration/JWKS/webhook policy.

Frontend build: `NEXT_PUBLIC_API_URL`, `NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY`.
Only public values may use `NEXT_PUBLIC_`; rebuilding is required to change them.

Live acceptance is **blocked** without approved existing development resources.
Never provision them automatically or describe mock/offline success as real auth.
The separate live config requires `ALIZEP_E2E_APPROVED=development`,
`CLERK_SECRET_KEY`, real public build values, distinct `ALIZEP_E2E_EMAIL` and
`ALIZEP_E2E_MEMBER_EMAIL`, and two mapped organisations:
`ALIZEP_E2E_ORGANISATION_ID`, `ALIZEP_E2E_OTHER_ORGANISATION_ID`.
Read `web\README.md` before any live run. Never run live tests on untrusted PRs.

## Hooks and CI safety

Pre-commit runs the pinned workspace lint/format checks for `web`.
`foundation.yml` is read-only verification on PR/main using synthetic build
values, no credentials/deployments/uploads.
Phase 5 must implement approved production configuration before enabling v2.
