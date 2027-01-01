# Alizep engineering handoff

**Baseline: 1 January 2027, `main` at `10d26a5` (through #69).**
This is a description of shipped repository code, not evidence that it has
been deployed. Start by checking what changed since this baseline. Do not
assume a previous terminal, running database, signed-in browser or chat history.

## Start a new session

Paste the following into a new coding session at the repository root:

> Read `.github/copilot-instructions.md`, `docs/architecture.md` and the
> relevant sections of `docs/algorithms.md`. Check `git status -sb`,
> `git worktree list`, the latest merged and open PRs and the current CI
> results. Compare the requested change with the approved spec, current
> code and tests. Identify the organisation, revision and publication
> boundaries it touches. Preserve user changes, local data and Clerk
> settings. Work on a feature branch, add a regression, verify it, open a PR
> to main and request Copilot review. Do not provision, deploy, migrate
> production data or run live acceptance without explicit approval. My task is:
> **[describe the change and its acceptance example]**.

Use this guide for orientation and [the algorithm reference](algorithms.md)
for behavioural detail. The [rewrite design](superpowers/specs/2026-10-07-alizep-rewrite-design.md)
and [ledger design](superpowers/specs/2026-12-19-phase-2-ledger-and-currency-design.md)
describe intent. The plans under `docs/superpowers/plans` are historical,
not a current backlog. For example, background replay has moved beyond
the original synchronous-only phase. When intent and implementation differ,
document the discrepancy and obtain a decision on financial semantics.

## What is implemented

| Area | Current behaviour | Where to begin |
| --- | --- | --- |
| Identity and access | Clerk sign-in, one organisation per business, Admin/Member, scoped integration keys, deletion tombstones, audit history | [Identity](../api/Api/Identity), [Organisations](../api/Api/Organisations), [API keys](../api/Api/ApiKeys) |
| Ledger | Account hierarchy, signed wallet positions, versioned rates, all posting templates, linked refunds, corrections, historical groups and appends | [Ledger](../api/Api/Ledger), [posting algorithms](algorithms.md#posting-templates) |
| Reporting | Pinned statements, wallet valuations, daily publications, complete-month operating summaries and trends | [Reporting](../api/Api/Reporting), [report calculations](algorithms.md#statements-and-valuation) |
| Jobs | Opt-in Cloud Tasks dispatch, recovery, daily and month jobs, staged corrections, historical inserts and private rate previews | [Job protocol](algorithms.md#durable-jobs), [configuration](../api/README.md#optional-asynchronous-daily-publication) |
| Web | Static Next.js app, responsive organisation navigation, dashboard, accounts, transactions, rates, reports, settings and audit | [Routes](../web/app), [components](../web/components), [web guide](../web/README.md) |
| Rehearsal and release | Synthetic examples, offline comparison tools, Docker smoke checks, manual gated Pages workflow and rollback runbook | [Migration evidence](../scripts/migration/README.md), [cutover](cutover.md) |

### Milestones to inspect in Git history

Use `git log --first-parent --oneline` or `gh pr view NUMBER` to recover
design discussions. These are useful starting points, not an exhaustive log.

- #31, #32, #35, #42, #51 and #56: durable daily publication, status,
  operating totals, complete months, month dispatch and trends.
- #36, #37, #41, #45, #47, #50, #52 and #57: corrections, historical
  insertions, publication races, linked changes and bounded replay shortcuts.
- #38, #39 and #48: Admin audit history, portfolio overview and historical valuation.
- #58 through #62: private valuation batches, correction executor, historical
  job submissions, progress UI and staged rate previews. #64 through #67:
  rate and insertion UI, downgrade guard and recoverable job IDs.
- #33, #34, #40, #43, #46, #49, #53, #54 and #63: container checks,
  reconciliation, cutover, gated Pages, source coverage, sale rehearsal and
  independent native/checkpoint evidence.
- #68 and #69: organisation-only setup, code, audit and failure names.
  `OrganisationEventNames` updates existing labels. Do not add a second
  tenant entity, selector, compatibility API or local membership table.

## System boundaries

```text
Browser -> static web export -> public /v1 API -> scoped storage ports -> PostgreSQL
   |                                  |                                      ^
   +-> Clerk React                    +-> Clerk JWKS / directory              |
Clerk -> signed webhook -------------> lifecycle + tombstone transaction -----+
API -> durable job row -> Cloud Tasks -> internal process route -> same API + DB
Cloud Scheduler ----------------------> internal recovery route -> redispatch
```

The web host serves files. The API owns financial rules, persistence,
authorisation and background processing. PostgreSQL owns durable state;
neither the queue nor a React cache is a ledger. The intended production
split is Cloudflare Pages for `web/out` and a separately operated Google
Cloud Run API. A proposed domain is not a configured deployment.

### Identity, configuration and revocation

1. A user managing two businesses creates two Clerk organisations. The
   active Clerk ID is a string from the verified session. The local
   `Organisation.Id` is a different UUID used in financial URLs and keys.
   `UX_Organisations_ClerkOrganisationId` prevents duplicate mappings.
   Before first setup the local row may not exist.
2. `GET /v1/me` is a session probe, not proof of database access.
   `GET /v1/organisations/current` resolves the active organisation.
   Only `404 organisation_not_initialised` offers accounting setup. An
   Admin saves base currency and IANA time zone through `POST` on that
   route. The body cannot choose the Clerk tenant. First save returns 201;
   an identical retry returns 200; different settings return 409
   `organisation_conflict`. The UI does not edit these after setup.
3. Validate Clerk v2 RS256 signing keys, issuer, authorised party and
   temporal claims; maximum token lifetime 60 seconds, clock skew five
   seconds. Use the configured HTTPS issuer/JWKS origin, not a token-provided
   URL. `ClerkDirectory` coalesces checks per ID, caches only confirmed
   existence for up to 60 seconds and checks tombstones before trusting
   cached or in-flight results. An unavailable dependency is not permission.
4. The signed deletion webhook writes a durable receipt, tombstone and
   local disablement together. Deletion can precede onboarding. Replayed
   deliveries do not recreate financial data. Onboarding holds a session
   advisory lock around the tombstone check and atomic save; deletion uses
   transaction locks. Keep direct or session-affine PostgreSQL connections.
   See [lifecycle details](../api/README.md#organisation-lifecycle-and-concurrency).
5. Admin can administer the chart, rates, keys and jobs. Member is
   read-only. Unknown roles fail closed. Integration credentials use
   `X-Api-Key`, one organisation and explicit `financial:read` and/or
   `financial:write` scopes. A write scope is not an Admin role or an
   implicit read scope. Ordinary posting and synchronous corrections use
   financial write; queuing them is Clerk Admin only. A rate preview is
   private to its initiating Admin. Verify route policies, not button visibility.
6. Store only the key digest and metadata. Plaintext is returned once at
   creation and held only for transient reveal. Never persist it in logs,
   browser storage, query/mutation caches, test artifacts or PR descriptions.
   Check ownership, scopes, revocation and active organisation; do not leak
   other tenants via object lookups. See [credential handling](../api/README.md#integration-credentials).

### Persistence and provider changes

Start at [Program.cs](../api/Api/Program.cs), [storage registration](../api/Api/Data/StorageRegistration.cs)
and [AlizepDbContext](../api/Api/Data/AlizepDbContext.cs). The modular minimal
API uses operation-specific interfaces, not a generic CRUD repository or
the old controller/service/repository stack. The legacy source is in
`NdoleStudio/alizep-legacy`, not in this checkout.

| Boundary | What an alternative adapter must preserve |
| --- | --- |
| `IOrganisationRepository`, `IApiKeyRepository` | Cross-instance lifecycle ordering, uniqueness races, receipt deduplication, atomic audit, revocation and tenant isolation |
| `ILedgerStore` | Consistent snapshots, serialised organisation writes, in-lock authorisation and receipt checks, atomic commit or rollback across repositories |
| `IAccountRepository`, `IRateRepository` | Hierarchy and system accounts, scoped cursors, effective and recorded rate history, active dependency queries |
| `IJournalRepository`, `IPostingRepository`, `IReplayRepository` | Stable IDs and sequences, external-ID uniqueness, typed facts, exact amounts, ordered history, active links and published valuations |
| `IStatementRepository`, `IDailyMovementRepository` | Revision-pinned reads, invalidation of restated checkpoints, consistent page totals, immutable report identity |
| `IReportJobRepository`, `ICorrectionJobRepository` | Atomic reserve/claim/apply, lease fencing, outbox recovery, isolated staging, publication and bounded cleanup |

PostgreSQL is the implemented provider. A connection-string change does
not make Couchbase or CockroachDB compatible. The adapter relies on advisory
locks, repeatable reads, unique constraints, JSONB, SQL ordering, views,
deferred triggers and row locks including `SKIP LOCKED`. Design equivalent
semantics before changing providers. Run the same repository contracts,
concurrency, deletion, replay, publication and retry scenarios against
the new adapter. A passing in-memory CRUD test is insufficient.

### Browser and API contracts

- `web` is a static export with trailing slashes. Keep public `@clerk/react`
  with modal/hash routing, not server actions, middleware, Workers or
  server-dependent providers. `AppShell` places organisation selection in
  navigation, sign-out at the bottom and the user control in the header.
- [Providers](../web/components/Providers.tsx) remounts the query subtree
  on load, sign-in, user, session, organisation or role changes. Cancel
  old requests and clear query and mutation state. `OrganisationBoundary`
  verifies the returned Clerk ID. Do not derive the active tenant from a
  draft or URL. Setup is inline on Dashboard and Settings; `/onboarding/`
  also supports direct navigation.
- [useApi](../web/lib/use-api.ts) obtains fresh session tokens for the
  captured organisation. [createApi](../web/lib/api.ts) wraps the generated
  fetch client, abort handling and typed errors. Keep identity-scoped query
  keys. Do not use raw clients, Axios or client-side financial calculations.
- Money and rates are decimal **strings**. Keep exact input through review
  and submit. A generated `int64` can be `number | string`; do not round
  revision IDs through floating point. Check response shape before dropping
  a pending command. A lost response is not a failed posting.
- `Transactions` requests newest-first or oldest-first ordering from the
  API and displays the first journal's effective time in the organisation's
  time zone. It captures the selected page's ledger revision when opening
  a group. Both group and journal requests and cache keys use that revision;
  refresh the list and reopen to inspect newer activity.
- `TransactionEditor`, `JournalActionDialog` and `CorrectionProgress` separate
  review, posting, queue acceptance, progress and publication. `RateSchedule`
  separates preview from confirmation. `DailyReport`, `MonthlyReport` and
  `OperatingTrend` display API publications. `AuditHistory` labels job IDs
  for recovery; an audit entry is not evidence of current job status.
- Public `/v1` uses typed camelCase DTOs and ProblemDetails (`code`, `traceId`,
  field `errors`). OpenAPI 3.0 is exposed only in Development/Testing.
  Regenerate [schema](../api/Api/openapi.json) and [client](../web/lib/generated/api.ts)
  together; never hand-edit generated output. The schema does not enumerate
  every semantic error string. Search consumers, audit labels, persisted
  failures, tests and docs when renaming a code.

## Architectural change checklist

Before editing, write down the existing behaviour, proposed difference and
one counterexample that would detect a regression. For a substantial change
record the decision, alternatives, data/rollback impact and acceptance
criteria with the relevant spec. For a small change keep this in the PR.

1. **Trace both paths.** Follow route policy, DTO parsing, command,
   calculator, repository, database constraint, reader, generated client
   and screen. Check interactive **and** queued paths. Find the exact
   source revision and transaction where the result becomes visible.
2. **Decide who may act.** Test wrong organisation, revoked key, Member,
   role change, stale session and cross-Admin confirmation as applicable.
   Do not infer permission from an ID or a queue payload.
3. **Protect history.** Explain ordering, rounding, deduplication, locks,
   retry keys, late deliveries, partial progress and old-revision reads.
   If changing valuation policy, decide how existing policy versions will
   replay. Do not silently reinterpret published money.
4. **Plan compatibility and recovery.** Use explicit EF migrations, never
   `EnsureCreated` or startup migration. Check both clean install and
   upgrade with populated data. Test guarded downgrade or document the
   forward recovery plan. Do not delete financial rows to get past a guard.
5. **Prove the change.** Start with a failing example, then test the
   smallest affected suites and expand to integrated checks for shared
   contracts or financial changes. Update this guide and the appropriate
   [algorithm](algorithms.md), API, web or release guide together.

| Change | Read first | Regression evidence |
| --- | --- | --- |
| Organisation access or credentials | `Identity`, `Organisations`, `ApiKeys`, `Data/PostgresOrganisationRepository` | `AuthenticationTests`, `AuthorizationTests`, `OrganisationConcurrencyTests`, `ClerkWebhookTests`, `ApiKeyConcurrencyTests`, `web/tests/organisation.test.tsx`, `api-keys.test.tsx` |
| New event, fee, quote or precision | `JournalContracts`, `JournalEndpoints`, `JournalCalculator`, `WalletPosition`, `LedgerMath`, `JournalModel` | `LedgerMathTests`, `WalletPositionTests`, `JournalPostingTests`, `RateScheduleTests` |
| Repricing or database adapter | `LedgerAdministration`, `CorrectionReplay`, `CorrectionWorker`, `Postgres*Repository`, migrations | `RepositoryContractTests`, `LedgerAdministrationTests`, `ValuationPublicationTests`, `AdvisoryLockWaitTests` |
| New report or background work | `DailyMovementEndpoints`, `ReportJobRunner`, `CloudReportQueue`, statement and job repositories | `DailyMovementTests`, `ReportJobTests`, `web/e2e/foundation.spec.ts` |
| Contract or UI | `OpenApiTests`, `web/lib`, `web/components`, `web/app` | `HttpContractTests`, `web/tests`, offline desktop/mobile and static-export projects |

Backend tests live in [Api.Tests](../api/Api.Tests), [Ledger](../api/Api.Tests/Ledger)
and [Reporting](../api/Api.Tests/Reporting). Search by class/method rather
than relying on old line numbers or test counts.

## Run and verify

PowerShell from the repository root. Use pinned SDKs from `global.json`,
`.node-version` and `web/package.json`. See [toolchain](../api/README.md#toolchain)
and [web checks](../web/README.md#toolchain-and-checks). The app and ESLint
use different TypeScript toolchains; preserve the isolated lint install,
strict peers, release-age quarantine and frozen lockfiles.

```powershell
git status -sb
git worktree list
git log --first-parent --oneline -10
gh pr list --state open
gh run list --branch main --limit 3

# Existing restored checkout; Docker with Linux containers for PostgreSQL tests.
dotnet test --solution api\Api.slnx -c Release --no-restore -- --filter-class '*WalletPositionTests' --filter-class '*JournalPostingTests'
corepack pnpm@12.10.1 --dir web run test tests/organisation.test.tsx
node --test scripts\migration\*.test.mjs
node --test scripts\pages\verify.test.mjs
```

For missing assets or changed manifests use `dotnet restore api\Api.slnx --locked-mode`
and `corepack pnpm@12.10.1 --dir web install --frozen-lockfile` as applicable.
For an intentional HTTP contract change:

```powershell
$env:ALIZEP_OPENAPI_OUTPUT = Join-Path $PWD 'api\Api\openapi.json'
try {
  dotnet test --solution api\Api.slnx -c Release --no-restore -- --filter-class '*OpenApiTests'
  if ($LASTEXITCODE) { throw 'OpenAPI export failed' }
  corepack pnpm@12.10.1 --dir web run api:generate
  if ($LASTEXITCODE) { throw 'Client generation failed' }
} finally { Remove-Item Env:ALIZEP_OPENAPI_OUTPUT -ErrorAction SilentlyContinue }
git diff -- api\Api\openapi.json web\lib\generated\api.ts
```

Run the [root offline verification](../README.md#development) with the
synthetic public values in a separate shell. The script checks generated
drift against HEAD, including staged changes. Review and commit intentional
generated changes together on the feature branch before the clean-HEAD check.
The [foundation workflow](../.github/workflows/foundation.yml) additionally
runs the evidence tools, release guards, mapped-port redirect check and API
container smoke test. A synthetic build cannot sign in.

### Existing local demo, if still present

At the last shutdown the demo was stopped and Docker Desktop was quit.
The database volume was preserved. These are local container names, not
a Compose deployment or proof the images still match the current branch.
Only start them when local verification is requested. Inspect names and
image tags first. Do not start older backup containers alongside the API.

```powershell
docker desktop start
docker ps -a --filter 'name=alizep-demo' --format '{{.Names}} {{.Image}} {{.Status}}'
docker start alizep-demo-db
docker exec alizep-demo-db pg_isready
# Wait for accepting connections before starting the API.
docker start alizep-demo-api alizep-demo-web
curl.exe -fsS http://localhost:8080/health/ready
curl.exe -fsS -o NUL -w '%{http_code}\n' http://localhost:3000/
```

Browse `http://localhost:3000/` (not a different origin). API: port 8080.
If the containers are absent or stale, follow [local API setup](../api/README.md#database-and-local-execution)
and [static demo](../web/README.md#docker-demo). Preserve the database and
existing local configuration. Verify the database target, back it up and
inspect migration history before applying any approved local upgrade.
Readiness tests connectivity, not schema parity. The demo last used
`20261230061908_OrganisationEventNames`; verify it rather than assuming it.

The local frontend previously hung on **Loading sign-in** because an offline
test publishable key had been compiled in. Use matching approved development
Clerk settings and the exact API origin at build time. Rebuild the static
export after changing either public value. Relative nginx redirects must
preserve the mapped port. Neither a working sign-in modal nor an anonymous
401 proves that a real Admin and Member can access the correct organisations.
Do not dump container environments or copy secrets into this guide.

## Remaining work and evidence needed

### Legacy workflow comparison

Source review against `NdoleStudio/alizep-legacy` at `293e6f2`. These are
workflow comparisons, not evidence of live acceptance or import parity.

| Legacy workflow | Rewrite coverage and differences |
| --- | --- |
| Login and organisation selection | Clerk sign-in and organisation switching replace legacy auth. Live membership, renewal and webhook checks remain separate. |
| Account hierarchy and balances | Account chart, statements and valuations preserve native and book amounts separately. Archiving replaces removal. |
| Grouped transactions | `MongoTransactionRepository` sorts parent timestamps. Use first-journal effective time, not the most recent child. Keep the list revision through details (#71, #72). |
| Transaction entry and search | Create a described group or append one event. Search group text, versioned journal notes, published statement references and accounts. Fee references are independent. Legacy `TransactionFilter` displayed a grouped switch without a change handler; the old API returned groups. |
| Historical edits and deletion | Detailed versioned replacements, quick amount corrections, linked changes and voids replace destructive edits. Preserve group identity, provider IDs, return links and the original revision. |
| Income, expenses and profit charts | Dashboard all-time totals use active published entries at the wallet revision. Complete-month trends use daily publications in the organisation zone. Neither uses browser-local legacy arithmetic. |
| Currency pairs | Effective-dated base quotes, previews and explicit confirmation replace direct pair edits. Do not import a quote without verifying direction and basis. |

### External gates

The repository has working offline examples, not a completed cutover.
These are separate gates; passing one does not imply another.

| Gate | Next action and acceptance evidence |
| --- | --- |
| Legacy feature coverage | Confirm the differences above with operators using representative workflows. Verify source notes and descriptions against approved migration mappings. |
| Live identity and UI | Follow [deferred acceptance](../web/README.md#deferred-live-clerk-acceptance). Obtain approved existing development resources, distinct Admin/Member identities and two mapped organisations; verify renewal, switching, denied operations and webhook effects. Do not create resources implicitly. |
| Scale | Run the [explicit workload](../api/README.md#explicit-ledger-workload) on an isolated host. The earlier one-day smoke seeded 1,000 sales per organisation in two organisations. It is not an annual capacity result. Capture hardware, dataset, percentiles, lock time, rows, plans, database size and resource use. The 365-day option seeds 730,000 sales; do not run it on a shared laptop. |
| Migration | Obtain an approved consistent backup, account/identity/rate mappings and accounting decisions for missing basis, ambiguous groups and exceptions. Implement additional verified shapes, rerun twice, independently reconcile and record recovery times. Only one narrow sale shape is demonstrated. See [evidence algorithms](algorithms.md#offline-migration-evidence). |
| Production | Confirm producer readiness, protected Pages environment, separate Cloud Run service, PostgreSQL, approved origins, IAM, queue limits, Scheduler, secrets and monitoring. Exercise failure visibility and recovery. Follow [cutover and rollback](cutover.md) with explicit approval before any live operation. |

The [Pages workflow](../.github/workflows/pages.yml) is manually dispatched,
disabled by default and checks the verified main SHA before uploading only
the static export. The API container smoke check is not a Cloud Run deployment.
No production credentials, live import, freeze, DNS switch or release are
authorised by this document.

### Repository delivery convention

Use a feature branch and a PR to `main`. Request GitHub Copilot review,
inspect the actual diff including generated changes, batch fixes locally,
reply in each fixed thread and resolve it. Check that the review applies to
the current head and that CI passed on that SHA. For this repository merge
the ready reviewed head without another confirmation (`gh pr merge NUMBER
--merge --match-head-commit SHA`). Verify the merge, fast-forward local
`main` and remove only verified merged branches and clean worktrees. Never
discard local changes, merge unrelated work or equate merging with deployment.
