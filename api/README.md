# Alizep API foundation

The .NET 10 minimal API host includes PostgreSQL foundation persistence, health
probes, Clerk session validation, database-free `GET /v1/me`, organisation
provisioning/reads, Clerk existence checks, verified deletion webhooks, and
organisation-scoped API-key creation, metadata listing, authentication and
revocation. The sibling `web` is the static Next.js/Clerk React foundation.
The API also exposes the ledger's account chart, versioned rate schedule, and
forward journal posting for opening balances, collections and expenses.
The API publishes daily movements and supports bounded journal corrections,
account statements and wallet valuations. Daily publication can optionally use
Cloud Tasks. Journal corrections have a separately gated background executor.
Legacy imports have not been performed. This is not a production-ready deployment.

## Accounts and exchange rates

These routes are scoped to `/v1/organisations/{organisationId}`. Clerk Admins
can change the chart or rate schedule. Admins, Members and integration keys
with `financial:read` can read them. Access to another organisation returns 404.

- `POST /accounts` creates a `group`, `wallet` or `category`. Use a unique
  account code and the explicit classification. A wallet requires a supported
  currency (`XAF`, `NGN`, `USD` or `EUR`) and starts at zero; a category uses the
  organisation's base currency. The first account creation also installs the
  opening equity, realised FX and rounding accounts.
- `POST /accounts/{id}/archive` and `/restore` preserve account identity.
  System accounts, nonempty wallets and groups with active children cannot
  be archived. Restore an archived parent before restoring a child.
- `GET /accounts` returns `items`, `revision` and an opaque `next` ID. For
  the next page, send that ID as `after` along with the same revision. If the
  chart changed, restart on `409 stale_revision`. `GET /accounts/{id}` reads
  one account. Wallet amounts are decimal strings.
- `POST /rates/preview` takes a supported foreign `currency`, `effectiveFrom`
  with an explicit ISO 8601 offset, and a positive decimal-string `rate`.
  The rate is base units per foreign unit. An explicit `rate: null` previews
  retirement of an existing point at that exact instant. The response shows
  the interval and rates before and after the change; no schedule is changed.
- `POST /rates/confirm` takes the returned `previewId`. Only the previewing
  administrator can confirm it. If the ledger revision changed, preview again.
  `GET /rates` reads a published revision and uses the same pagination fields.
  To select the effective rate, pass both `currency` and `at`, for example
  `?currency=NGN&at=2026-10-01T00:00:00Z`. Earlier revisions remain readable
  after a rate is replaced or retired.

Send a nonempty UUID in `Idempotency-Key` for every POST, including preview.
Use a new UUID for confirmation and for any changed command. Retry an identical
command with the same key to obtain the original response. A scheduled rate
change affecting posted journals previews the evaluated journal count, changes
in operating profit and realised FX, and signed native and book deltas per wallet.
Confirmation recomputes and checks the preview before atomically publishing the
rate point, valuations and wallet positions. Explicit deal rates take precedence.
Retiring a necessary quote without a predecessor returns `409 missing_rate`.

For example, send this body to `POST /accounts` to create an NGN wallet:

```json
{
  "code": "PROVIDER",
  "name": "Provider wallet",
  "kind": "wallet",
  "classification": "asset",
  "currency": "NGN"
}
```

In an XAF organisation, send `{"currency":"NGN","effectiveFrom":"2026-10-01T00:00:00Z","rate":"0.5"}`
to `POST /rates/preview` to propose half an XAF per NGN. Confirm with
`{"previewId":"<previewId from the response>"}`. The confirmation returns the
published point's `id`, `currency`, `effectiveFrom`, `rate` and `revision`.

## Forward journal posting

`POST /groups` accepts a `reference` and 1 to 50 `journals`, applied in array
order. A group and all its balanced journals publish in a single transaction.
Clerk Admins and keys with `financial:write` can post. An integration can retry
the same command with the same UUID after rotating to another write key in the
same organisation. Optionally pair a `source` with an `externalId` on the group
or on individual events to reject duplicate provider identities. An event
without its own `source` inherits the group's source.

`POST /groups/{id}/journals` accepts one journal object and a new idempotency
key to append a confirmed event to an existing group. The receipt identifies
the existing group, the new revision and only the new journal.

For a `customerRefund` of a collection or `providerRefund` of an expense, append
`refundOf` (the original journal ID in this group), `walletId`, `effectiveAt`
and the returned `amount`. Use the original currency. The API derives the
original category, even if archived. A separate `feeRecovery` needs `refundOf`
and the original zero-based `feeIndex`. Each principal and fee has its own
remaining refundable quantity. The refund uses its own effective quote.

- `openingFunds` and `openingDebt` require `walletId`, `effectiveAt` with an
  explicit offset, and a positive decimal-string `amount`. A foreign opening
  needs an explicit base-currency `baseValue`. Opening must be the first event
  for the wallet; it does not count as income or expense.
- `collection` credits gross `amount` to an income `categoryId` and debits the
  wallet for the net deposit in its native currency. `expense` deducts the
  principal from the wallet and debits an expense `categoryId`. Both can specify
  up to 16 fees with expense `categoryId`, `amount` and `statementReference`.
  An explicit `rate` overrides the effective schedule for a foreign event.
- `transfer` moves `amount` from `walletId` to a distinct `destinationWalletId`
  in the same currency. Owned funds move at their source book cost. New debt
  and separate source-wallet fees use the event quote. An owned-only transfer
  without fees does not need a rate.
- `exchange` moves the sold `amount` into a wallet of another currency for
  the actual `destinationAmount`. A base-currency leg sets the consideration.
  For two foreign currencies supply either `baseValue` or a source `rate`.
  Fees are separate deductions in the sold currency. Each fee uses the explicit
  quote when provided, never a rate inferred from the rounded principal. For
  example, selling 0.03 at 0.5 produces 0.02 in base units, while a fee of
  1 costs 0.50. Without a quote, use the actual base consideration divided by
  the quantity sold, rounding only the resulting fee.
- `funding` credits a named equity or liability category and increases the
  wallet. `repayment` debits a liability and reduces the wallet. Record
  interest separately as an expense in `fees`, never as principal.
- `GET /groups`, `GET /groups/{id}` and `GET /journals/{id}` require financial
  read permission. All three accept an optional `revision` (default: current).
  Carry the list revision through group and journal reads. Groups created later
  return 404; later appends are excluded. Voids remain in group history.
  Filter the group list by its exact `reference`. Optional `search` narrows
  results to literal, case-sensitive substrings (1–512 characters) in group
  references, descriptions, active journal notes, published statement references or posting account
  names/codes, or an exact account UUID. Both filters apply when supplied.
  Keep both filters unchanged across pages. Optional `order=newest`
  or `order=oldest` sorts by the first journal's effective time and includes
  `effectiveAt` on each item. Omit `order` for the original ID order.
  Keep the same order, reference and revision when passing `after`.
  Entry `book` amounts are signed base-currency values (debit positive), and
  `native` and `economic` values are preserved separately.

Journal requests, including replacements and appended refunds, accept optional
`notes` (1–512 trimmed characters without control characters). Read them in
`facts.notes`. Notes belong to a version, unlike the group's `description`.
Omit the field on older commands; absent notes do not change their fingerprints.
For a replacement, send the full intended facts including any notes to keep.
Each fee can carry a separate `statementReference` of up to 128 characters.

Future-effective events are rejected. Posting before existing activity in the same wallet returns
`409 replay_required` for new events by default. To insert a historical group,
explicitly use `POST /groups?replay=true` with a fresh idempotency key. Keep
the same query and key on retries. This prepares the connected history outside
the write lock, counts new and existing journals against the 1,000-event cap
and publishes the group, new valuations and positions together. Event sequence
follows request order; calculation follows effective instant then sequence.
`POST /groups/{id}/journals?replay=true` also supports historical appends,
including linked refunds and fee recovery. The original group, currency,
effective ordering and refundable quantity are validated at the source
revision. The default append remains forward-only. To replace or void existing events,
send `POST /corrections` with an `Idempotency-Key`, a nonempty `reason`, and
`changes` containing 1 to 50 distinct `journalId` values. Each change includes
`expectedVersion` (the journal's `version`, not its valuation `revision`) and
either `void: true` or a full `replacement` journal object. Provider identity
and sequence remain fixed. Retained or revised refunds must still match the
original currency, category, ordering and refundable quantity. Correct or
void dependent refunds in the same command when necessary.

After validating linked refunds, a correction that changes only the principal
categories of collections, expenses or their linked refunds can reuse the
original valuation amounts. It records new versions and category entries
without scanning later wallet activity. This requires unchanged timestamps,
wallets, fees, rates and references, with no fee sharing the original principal
category. Ambiguous or economic changes still require replay.

For a single opening book-value correction with the same wallet, instant,
kind and native quantity, replay can stop when both the published and revised
positions reach exactly zero at the same journal boundary. A transfer or
exchange before depletion requires the full connected replay. This does not
raise the synchronous limit.

The API prepares the connected wallet history in a revision-pinned snapshot
outside the write lock and publishes balances, audit and new versions together.
It conservatively includes later activity on both sides of transfers. If more
than 1,000 journals are involved, `409 replay_requires_background` leaves the
ledger unchanged. Read the old revision to inspect a voided posting.

### Background correction jobs

The report queue configuration and `ReportJobs__CorrectionsEnabled=true` are
both required. Leave the latter off until all readers support batch publication.
With jobs disabled the API returns `503 jobs_unavailable` instead of a receipt.
A Clerk Admin can explicitly submit the same correction body to
`POST /correction-jobs` with a new `Idempotency-Key` after a synchronous
rejection. Retry an uncertain submission with its original key. The `202`
receipt identifies a job and source revision, **not** a published correction.
Financial readers can use `GET /correction-jobs/{id}` to see state, processed
events, completed chunks, failure code and the eventual published revision.

The shared authenticated worker recalculates up to 128 chronological journals
per delivery and stops at newly connected wallets to refresh the next page.
It checkpoints private valuations and positions. A competing ledger write
invalidates this attempt (`stale_revision`); read the latest journals and
review a fresh command instead of blindly retrying. No partial result becomes
visible. Recovery removes abandoned private valuations in batches of up to
128. Only `delivery_exhausted` jobs on the current revision can be resumed via
`POST /correction-jobs/{id}/resume` by an Admin with a new command key.
For historical inserts, an Admin can explicitly submit a group body to
`POST /correction-jobs/groups` or one journal to
`POST /correction-jobs/groups/{groupId}/journals` using a new command key.
These share the worker, status and resume routes. The returned group and
journal IDs are reserved in private progress, not published until completion.
A competing ledger change invalidates the job, including its proposed IDs.
External IDs are checked against published data, not reserved across queued
requests. Only one job at a source revision can publish. Synchronous
linked-refund validation remains bounded.

### Asynchronous rate previews

For a large rate change, the initiating Clerk Admin can send the same
rate proposal to `POST /rates/preview-jobs` with a fresh idempotency key.
The correction worker must be enabled. Use `GET /rates/preview-jobs/{id}`
to inspect progress and the resulting `preview`. A ready preview is not
a publication. It processes the currency's wallets from the effective
instant, follows connected transfers, preserves explicit deal terms and
reports the count of evaluated journals, including unchanged results.
Large wallet sets save opening positions in batches of 32 before replay.
These initialization checkpoints do not increase the journal count.
After `delivery_exhausted`, only the initiating Admin can use the shared
`POST /correction-jobs/{id}/resume` route. Its `Location` points back to
the private rate preview, not the general correction status route.

Only the initiating Admin can publish with `POST /rates/preview-jobs/{id}/confirm`
and a separate idempotency key. A later ledger revision invalidates the
proposal. The quote, balances and private valuations are published together;
the prior revision remains readable. Reuse the confirmation key if the
response is lost. Recovery removes superseded private proposals.

### Staged valuation visibility

`JournalValuations` is a write table. Read financial history through
`PublishedValuations`, which combines direct revisions with completed batches.
Private batch valuations reference existing journal versions and have no
direct revision. They use the same balanced-entry and non-void constraints
as immediate postings. Initial valuations for new journal versions are still
required in the transaction creating those versions.

Publish a batch only with its dedicated `journals.replayed` revision, one
above the pinned source. Published batches cannot be reassigned or extended.
The downgrade refuses to discard batches. The database visibility mechanism
does not itself execute background replay; the synchronous ceiling remains.
Apply the schema explicitly before rolling out readers that depend on the view.
Do not enable batched writes while older readers still serve requests.

## Explicit ledger workload

From the repository root with the pinned .NET SDK and Docker, run the
synthetic benchmark separately from normal CI:

```powershell
dotnet build api\Api.slnx -c Release --no-restore
$env:ALIZEP_BENCHMARK_DAYS = '1'
dotnet api\Api.Tests\bin\Release\net10.0\Api.Tests.dll -explicit only -class Api.Tests.Ledger.LedgerWorkloadTests -showLiveOutput -noColor
```

The explicit test creates two organisations in disposable PostgreSQL. Each day
per organisation seeds 1,000 sales as 40 groups of 25 sales, each with a
collection, provider expense and both fees. The measured phase uses two
writers per organisation posting individual sales, a concurrent account reader,
then one backdated sale per organisation. It verifies journal counts and both
wallet balances. HTTP samples include in-process API work; advisory-lock
command duration includes the database round trip, not just time waiting
for a lock. Both organisations finish seeding before measurements start;
replay and verification run in separate phases after all readers and writers
finish. After replay, both organisations browse five ten-group pages in
newest-first order, then repeat with a `FEES` account search. Record these
page timings separately from concurrent posting. The seed packs 25 sales
per group, not one group per sale. Two replay samples are not a latency budget.

The default is one day. Use `365` only on an isolated, adequately sized
benchmark host: this creates 730,000 historical sales across two organisations.
Record host resources, database size, query plans, rows read and resource
utilisation alongside results. Neither the small run nor a passing test
establishes a production SLA.

## Account statements

`GET /reports/all-time-operating` returns `revision`, `baseCurrency` and
`operating` (income, expenses, profit and separate realised FX) over all
active published entries, including today. Supply `revision` to match the
wallet overview, or omit it for the current ledger head. This financial-read
endpoint needs no daily publications and does not create a snapshot.

`GET /reports/wallet-overview` reads current active wallets at one organisation
revision. It values each signed position using the reporting quote at the API
clock instant and rounds each wallet before summing. A missing quote for a
nonzero balance leaves the affected currency and overall `marketValue` and
`unrealisedFx` null. Native and book amounts remain available. This is a
read-only snapshot; no FX posting is created.

`GET /accounts/{id}/statement?from=2026-10-01T00:00:00Z&until=2026-11-01T00:00:00Z`
requires financial read access. Supply offset timestamps for the exact range
`[from, until)`. Use the organisation time zone when selecting local boundaries.
The API returns opening and closing native and base book values for the full
range, with signed changes and running balances for each statement line.
Entries are ordered by effective instant, journal sequence, then line ordinal.
Groups are not posting accounts. Archived leaves retain their history.

Wallet writes persist a cumulative checkpoint with the final native and book
position for that revision, not one per posting line. A statement can start
from a checkpoint strictly before its range; a valuation can also use one at
the requested instant. A later revision affecting the same wallet at or before
the checkpoint invalidates it for later reads. Older pinned reads can still
use it. Checkpoints are derived data: missing checkpoints, including for
pre-migration history, fall back to the active journal entries.

For additional pages, keep the original range, pass `next` as `after` and
pin `revision` to the value on the first page. `limit` is 1 to 100. New
postings do not change a pinned statement. `recordedAt` identifies the ledger
revision's recording time, not a live exchange quote or a report publication.

`GET /accounts/{id}/valuation?at=2026-10-01T00:00:00Z` values a wallet up to
and including the given instant. Optional `revision` pins both balances and
rate history. `marketValue` is the signed base equivalent and `unrealisedFx`
is its difference from the carrying value. This read never posts FX. An
unpriced nonzero foreign balance returns `409 missing_rate`; an empty one
is worth zero even if no quote exists.

## Daily movement reports

- A Clerk Admin sends `POST /reports/daily-movements` with `{"date":"2026-10-01"}`
  and an `Idempotency-Key` to publish a completed day in the organisation time zone.
  The snapshot uses one ledger revision and publishes all account totals
  together. It does not create a ledger revision or change any wallet. If the
  host lacks the organisation's time-zone data, publication returns `503` rather
  than substituting a zone with potentially different historical rules.
- `GET /reports/daily-movements?date=2026-10-01` returns the latest complete
  snapshot for that day, or `404` if no snapshot is available. The response
  includes the snapshot's `sourceRevision`, `sourceRecordedAt` and
  `publicationRecordedAt`, plus the current `ledgerRevision` so clients can
  see when the ledger is ahead. Use `revision` to cap the source revision or
  `publicationId` to reproduce exactly a previously observed snapshot. The
  publication timestamp is recorded inside the transaction, not a commit
  timestamp; the identifier pins visibility instead of a wall-clock lookup.
- For the next page, send `after` from `next` and `publicationId` from `id`.
  Each row reports positive debit and credit totals, and
  signed net amounts, in the account's currency and in the organisation's base
  currency. A published day with no movements returns an empty page.

These are movements, not running balances or market valuations.

## Optional asynchronous daily publication

The first daily movement page includes `operating` totals in the organisation
base currency across the entire selected publication. Income is credit less
debit, expenses are debit less credit, and profit excludes realised FX, which
is shown separately. Wallet transfers and equity are not operating income.
Continuation pages omit the calculation; retain the first page's totals.

`GET /reports/monthly-operating?month=YYYY-MM` returns the latest complete
month at one source revision. Every organisation-local day must have a published
snapshot, including empty days. Until a replacement is complete, the prior
month remains readable with its source revision and current ledger revision.
Pass `revision` for an exact revision, not an upper bound. An incomplete
selection returns 404. The response includes each day's publication ID,
operating amounts, separate realised FX and the latest publication timestamp
among the selected days. It does not publish missing days or mutate the ledger.

`POST /reports/jobs/month` takes `{"month":"YYYY-MM"}` and an idempotency
key from a Clerk Admin. For a completed organisation month, it atomically queues
only missing days at one ledger revision. Replaying the same command returns
the original receipt even after ledger changes. Existing failed jobs must be
resumed separately. One new day is dispatched immediately; Scheduler recovery
is required to dispatch the remaining durable intents. `GET /reports/jobs/month`
with `month` and optional `revision` returns published and pending counts and
failed job IDs, dates and source revisions. Omit `revision` to inspect the current ledger revision.

`POST /reports/jobs` accepts the same day as synchronous publication and an
`Idempotency-Key`. A Clerk Admin receives a `202` job receipt only when
dispatch is enabled. `GET /reports/jobs/{id}` uses financial read access.
`GET /reports/jobs?date=YYYY-MM-DD` uses the same access and returns dispatch
availability, the current ledger revision and the latest job for that organisation
day (or `null`). Clients can recover progress without storing receipt IDs.
`POST /reports/jobs/{id}/resume` allows an Admin to retry an exhausted job
with a new command UUID. Job receipts are not report publications.

The database job row is also the dispatch outbox. The API attempts enqueue
after commit. Each worker reads up to 512 journal candidates at the original
source revision and commits only if both the chunk and dispatch generation
still match. Subtotals stay private until the final transaction. Later ledger
changes are reflected by the report's distinct ledger and source revisions.
Recovery scans at most 20 due jobs per invocation. A missing dispatch is
retried after five minutes. A delayed delivery may still claim the current
chunk; the separate three-minute execution lease starts at worker claim.
Only rejected enqueues and expired worker leases count toward the eight
attempts per chunk. Waiting in the queue does not count. Completed rows are
published by reference, not copied under the organisation lock. If explicit
publication wins the race, recovery removes redundant private rows in batches
of at most 512.

Disabled by default. Only configure these for an approved deployment:

- `ReportJobs__Enabled=true`, `ReportJobs__Queue=projects/PROJECT/locations/REGION/queues/QUEUE`
  and `ReportJobs__Origin` set to the exact HTTPS service origin without a trailing slash.
- `ReportJobs__TaskIdentity` and `ReportJobs__RecoveryIdentity` are distinct
  Google service-account emails. The API uses Application Default Credentials
  to create tasks; grant enqueue permission on the specific queue and permission
  to act as the task identity. No service-account key belongs in the image.
- Cloud Tasks sends signed POSTs to `/internal/reports/process`. Configure
  Cloud Scheduler to POST `/internal/reports/recover` once per minute with the
  recovery identity. Both audiences are the service origin. Public credentials
  do not authorise these endpoints. Limit queue concurrency to protect interactive
  traffic. Task deadline is 120 seconds; worker cancellation is 90 seconds.

No queue, scheduler, service identity or live deployment is created by the API.

### Stateless Cloud Run execution

Use an HTTP **push** queue targeting the same Cloud Run service, not a
pull loop, a separate Cloud Run Job or a timer inside an API instance.
One instance may accept a command, another may process its first chunk
and a third may publish. Each request awaits its database work; no job
requires sticky sessions, a live process between requests or local disk.
The Cloud Tasks client and short-lived Clerk directory cache are disposable.
PostgreSQL must stay external and support the documented advisory locks.

Treat delivery as at least once. Keep the service request timeout above the
worker budget and configure the external recovery schedule even with retries:
an instance can stop after committing a job but before enqueueing its task.
Keep the queue and both job flags consistent across traffic-serving revisions
when correction processing is enabled. Test a restart between chunks and
duplicate delivery before rollout. `ReportJobTests` exercises this offline
with separate API hosts, controlled OIDC and disposable PostgreSQL; it
does not verify deployed IAM, Cloud Tasks or Scheduler.

## Toolchain

- .NET SDK: **10.0.401**, selected by the repository's `global.json`.
- ASP.NET Core packages/runtime and local `dotnet-ef`: **10.0.12**.
- xUnit v3: **4.0.1**, using Microsoft.Testing.Platform.
- EF Core: **10.0.12**, Npgsql provider: **10.0.3**.
- PostgreSQL: **18.6**; integration tests use Testcontainers **4.15.0**.
- Svix: **2.7.0** for Clerk webhook verification.

Run these commands from the repository root in PowerShell:

```powershell
dotnet tool restore
dotnet restore api\Api.slnx --locked-mode
dotnet build api\Api.slnx -c Release --no-restore
dotnet test --solution api\Api.slnx -c Release --no-build --no-restore
```

For a worktree-local SDK installation, set these variables in each new
PowerShell process before running the commands above:

```powershell
$env:DOTNET_ROOT = "$PWD\.tools\dotnet"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:DOTNET_CLI_HOME = "$PWD\.tools\cli-home"
$env:NUGET_PACKAGES = "$PWD\.tools\nuget-packages"
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
```

The selected xUnit package uses Microsoft.Testing.Platform v2. On .NET 10,
`dotnet test` requires the `test.runner` setting in `global.json` and the
`--project` (or `--solution`) option instead of a positional project path.
Package security checks remain enabled; both projects commit NuGet lock files.
The repository-wide `pwsh -NoProfile -File scripts\verify-foundation.ps1`
discovers the worktree-local SDK/CLI home/cache and Node without global changes;
it also checks the frontend and actual offline browsers. See
[`web\README.md`](../web/README.md) for its required public build values.

## Storage providers

`Storage__Provider` defaults to `Postgres`, the only implemented provider.
Unregistered names fail at startup rather than silently using the wrong database.
`Api\Data\StorageRegistration.cs` is the composition point. The API works
through scoped organisation, API key, account, rate, journal, posting and report
repositories. The adapters share a request-scoped unit of work. Do not expose
`IQueryable`, provider transactions or SQL through repository contracts.

Another provider needs its own adapter implementations, readiness probe,
transient-error classification, schema setup and integration fixture. It must:

- Serialize lifecycle deletion, provisioning, API key mutation and posting for
  one organisation, with revocation and receipt rechecks inside the write boundary.
- Commit wallet positions, journal versions, balanced valuations, entries,
  revisions, command receipts and audit records together, or discard all of them.
- Provide stable snapshot reads, exact decimal arithmetic, tenant isolation,
  deterministic ordering and uniqueness of external identities and receipts.
- Pass the repository contracts and HTTP integration suite against the actual
  engine, including concurrent writers, full rollback and historical reports.

CockroachDB requires transaction retries and an alternative to PostgreSQL
advisory locks and deferred triggers. Couchbase requires a document model and
transactional equivalents for cross-record constraints. Neither is enabled
by pointing the PostgreSQL connection string at a different host.

## Database and local execution

Start Docker Desktop before running the solution tests. They start an isolated
`postgres:18.6` container, apply the committed migrations, and remove the container
afterwards. No shared development database is used. To run only persistence and
readiness checks:

```powershell
dotnet test --project api\Api.Tests\Api.Tests.csproj -- --filter-class '*PersistenceTests' --filter-class '*ReadinessTests'
```

For the API, supply a connection to your local PostgreSQL 18.6 instance (replace
the placeholder password). Apply migrations explicitly before starting the host:

```powershell
$env:ConnectionStrings__Postgres = 'Host=localhost;Port=5432;Database=alizep;Username=alizep;Password=<local-password>'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
# Supply all required Clerk/CORS settings below in this same process.
dotnet ef database update --project api\Api\Api.csproj
dotnet run --project api\Api\Api.csproj --no-launch-profile -- --urls http://localhost:8080
```

The host never calls `EnsureCreated` or applies migrations at startup. Migration
generation also requires the connection setting but does not connect to the database:
`dotnet ef migrations add <Name> --project api\Api\Api.csproj --output-dir Migrations`.
Persisted timestamps use PostgreSQL `timestamp with time zone`; supply UTC
`DateTimeOffset` values. UUIDs are generated by the application using version 7.

## Clerk and browser configuration

Server environment placeholders are in `api\Api\.env.example`. From the worktree
root, copy them only when you do not have a local file already:

```powershell
if (!(Test-Path api\Api\.env.local)) {
  Copy-Item api\Api\.env.example api\Api\.env.local
}
```

Fill in your Clerk issuer, backend key, webhook signing secret and PostgreSQL
connection before real integration. The sample Clerk values are nonfunctional
placeholders; they do not bypass token or webhook verification. Keep backend
secrets out of `web\.env.local` and all `NEXT_PUBLIC_` variables.

ASP.NET Core does **not** automatically read `.env.local`. For container-based
local development, Docker injects its values as real environment variables:

```powershell
docker build -t alizep-api:local api\Api
docker run --rm --env-file api\Api\.env.local -p 127.0.0.1:8080:8080 alizep-api:local
```

The sample database host is `host.docker.internal` for Docker Desktop; use a
reachable database host for your environment. Apply migrations separately as
described above. When using `dotnet run` directly, export the settings into that
process or use user secrets instead. Git ignores local env files, and the
Docker build excludes every `.env.*` file so credentials cannot enter an image.
Live Clerk acceptance is deferred until you supply real development settings;
offline tests and further development do not require them.

Supply these settings through environment variables or local user secrets before
starting the API; do not commit real credentials:

| Setting                                             | Contract                                                                                                                                           |
| --------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------- |
| `ConnectionStrings__Postgres`                       | Local PostgreSQL connection string. Required for persistence and migrations; never commit it.                                                      |
| `Clerk__Issuer`                                     | Exact HTTPS Clerk issuer origin; keys come only from its `/.well-known/jwks.json`.                                                                 |
| `Clerk__AuthorizedParties__0` (and further indices) | Exact browser origins permitted in the session's `azp`; HTTP localhost is permitted for development. No wildcards, paths, or trailing slashes.     |
| `Clerk__BackendSecret`                              | Required Clerk Backend API secret, sent only in the server-side bearer header.                                                                     |
| `Clerk__BackendApiUrl`                              | Optional HTTPS base URL; defaults to `https://api.clerk.com/v1/`. Must end in `/`, without credentials, query or fragment. Redirects are disabled. |
| `Clerk__WebhookSecret`                              | Required Svix signing secret for the Clerk webhook endpoint.                                                                                       |
| `Cors__Origins__0` (and further indices)            | Exact allowed browser origins, normally matching authorized parties.                                                                               |

For interactive local development use the already approved development Clerk
application and an existing organisation with Admin and Member users. Match
both origin lists to `http://localhost:3000` for Next dev, or
`http://127.0.0.1:4173` for exported-browser acceptance; these are different
origins. Use its real HTTPS issuer and matching development backend key.
Tests below do not require any of those live resources.

Invalid Clerk settings are tested directly through the production options
registration, with exact `OptionsValidationException` assertions. Real startup
rejection also runs in bounded child processes (three parallel settings, three
rounds, plus CORS cases), requiring exit 1 and the expected safe diagnostic.
The test assembly's explicit `--foundation-startup-probe` child mode invokes the
API entry point and catches its exception at the process boundary. This avoids
both WebApplicationFactory's deferred-host disposal race and native unhandled
exception crash reporting; it does not change production startup or skip tests.
No exception alternatives, retries, or live Clerk calls are used.

Register `organization.deleted` with the approved development application's
webhook configuration, targeting the API's `/internal/clerk/webhook` through
an approved reachable HTTPS development endpoint. Set its endpoint-specific
Svix signing secret as `Clerk__WebhookSecret`. A local loopback address is not
reachable from Clerk. Do not provision a tunnel, webhook, identity, organisation,
or production resources without approval.

Clerk options are validated at startup. The host therefore requires identity
configuration, but health probes make no Clerk network calls. Configure Clerk
to issue **v2 RS256 sessions with a lifetime of at most 60 seconds**. The API
requires integer `iat`, `nbf`, `exp`, version `2`, a nonempty `sub`, and exact
`azp`; clock skew is five seconds. Issuer, signature and lifetime are validated.
Default Clerk sessions do not require `aud`; this scheme deliberately validates
authorized parties instead and must not be reused for other JWT contracts.

An optional organisation object must contain nonempty string `o.id` and `o.rol`.
Only compact roles `admin` and `member` are normalized. Unknown roles may use
`/v1/me` but have no financial access. Incoming `alizep:` claims are rejected;
the API alone creates `alizep:clerk-org` and `alizep:role`.

Policies are `ClerkUser`, `ClerkAdmin`, `FinancialRead`, and `FinancialWrite`.
Admin can read/write; Member can only read. API-key identities use
authentication type `ApiKey`; their `alizep:scope` values `financial:read` and
`financial:write` are independent. Clerk identities cannot use API-key scopes,
and key identities cannot use Clerk roles or manage keys.

JWKS uses refreshable configuration and unknown-key refresh. This bounds JWT
acceptance to expiry plus skew; it does not guarantee instantaneous Clerk
membership-change propagation. No live Clerk app is needed for backend tests:
the factory generates RSA keys and a synthetic webhook secret, overrides JWKS
configuration, and controls the Backend API HTTP transport, preserving production
JWT validation, authorization, directory behavior, and cache checks.
Rotation tests use a refreshable manager and test document transport.

CORS permits only configured origins, methods `GET`, `POST`, `DELETE`, and
headers `Authorization`, `Content-Type`, `X-Api-Key`, `Idempotency-Key`.
It does not enable cookie credentials. Any simultaneous Authorization and
X-Api-Key headers, repeated credential headers, or comma-combined credential
values return `400` before authentication (including preflights).

Run identity/HTTP tests without PostgreSQL or live Clerk credentials:

```powershell
dotnet test --project api\Api.Tests\Api.Tests.csproj -- --filter-class '*AuthenticationTests' --filter-class '*AuthorizationTests' --filter-class '*ClerkConfigurationTests' --filter-class '*ErrorTests' --filter-class '*HttpContractTests' --filter-class '*HealthTests'
```

## Current HTTP contract

Run `pwsh -NoProfile -File scripts\test-api-container.ps1` from the repository
root to exercise the release image locally. CI uses the same check. It starts
the image on a random loopback port with synthetic settings and no database,
checks liveness, unavailable readiness and the absence of production OpenAPI,
then removes its container and image tag. It neither applies migrations nor
tests real authentication. Configure the Cloud Run container port as `8080`.

- `GET /health/live` is anonymous, returns `200` and `{"status":"ok"}`, and
  requires no database connection or identity-provider network access.
- `GET /health/ready` is anonymous: `200` with `{"status":"ready"}` when the
  configured database is reachable, or `503` with `{"status":"unavailable"}` when
  it is unreachable or its connection setting is missing. Missing configuration
  is logged without connection details; actual persistence consumers still
  require configuration. The response includes only the status. This is a connectivity
  check, not a migration/schema-version check; deploying migrations is a separate step.
- `GET /openapi/v1.json` exists only in `Development` and `Testing`. It uses
  OpenAPI 3.0 and includes only public routes beginning with `/v1/`; the
  identity operation declares its typed response, error statuses, and Clerk
  bearer security for the generated browser client. Health probes and test
  endpoints are excluded.
- `GET /v1/me` requires a Clerk session and returns only `clerkUserId`,
  `activeClerkOrganisationId`, and `role` (the last two may be null).
  OpenAPI operation ID: `GetMe`; tag: `Identity`. No organisation/database lookup occurs.
- `POST /v1/organisations/current` requires Clerk Admin. Supply
  `{"baseCurrency":"XAF","timeZone":"Africa/Douala"}`; the authenticated active
  Clerk organisation is the only authority for ownership. Creation returns `201`
  and a Location header; identical repeats return `200`; different settings return
  `409 organisation_conflict`. Supported currencies: `XAF`, `NGN`, `USD`, `EUR`
  (not `FCFA`). Timezones must be IANA identifiers or `UTC`, not Windows IDs.
  Settings are immutable in this phase.
- `GET /v1/organisations/{organisationId}/audit-events` is Clerk Admin only.
  It returns recorded action, actor and target identifiers, timestamp and event
  ID, newest first. Use `limit` (1–100, default 25) and the returned `next`
  event ID as `after`. A cursor from another organisation is invalid. No key
  material or request bodies are returned.
- `GET /v1/organisations/current` requires Clerk Admin/Member; a live Clerk
  organisation without accounting settings returns `404 organisation_not_initialised`.
- `GET /v1/organisations/{organisationId}` requires financial read permission
  and matching organisation ownership. Missing, disabled, deleted, and
  cross-organisation resources return indistinguishable `404 not_found`.
  Unknown Clerk roles have no financial access. All organisation responses contain
  `id`, `clerkOrganisationId`, `baseCurrency`, and `timeZone`.
  OpenAPI operation IDs are `CreateCurrentOrganisation`, `GetCurrentOrganisation`,
  and `GetOrganisation`, tagged `Organisations`; schemas and errors are explicit.
- `GET /v1/organisations/{organisationId}/api-keys` requires a matching Clerk
  Admin and returns metadata for all keys, including revoked ones: `id`, `name`,
  `scopes`, `createdAt`, `revokedAt`. It never returns hashes or credentials.
- `POST /v1/organisations/{organisationId}/api-keys` requires a matching Clerk
  Admin. Supply `{"name":"integration","scopes":["financial:read"]}`.
  Names are trimmed to 1–100 characters; scopes must be a nonempty distinct
  subset of `financial:read` and `financial:write`. Creation returns `201` with
  `{ "key": ApiKeySummary, "token": "..." }` and `Cache-Control: no-store`.
  The plaintext token is returned only here; store it securely immediately.
- `DELETE /v1/organisations/{organisationId}/api-keys/{keyId}` requires a
  matching Clerk Admin. Initial and repeated revocation return `204`; an unknown
  key or a key from another organisation returns `404`. Keys are never deleted.
  Management operation IDs are `ListApiKeys`, `CreateApiKey`, and `RevokeApiKey`,
  tagged `ApiKeys`, with typed success and explicit error schemas.
- `POST /internal/clerk/webhook` is authenticated only by Svix signature. It is
  excluded from public OpenAPI. Read at most 1 MiB of raw UTF-8 body, including
  requests with unknown content length; excess returns `413 invalid_request`.
  Bad signatures, timestamps, headers, JSON, or deletion IDs return `400`.
  `organization.deleted` accepts the Clerk DeletedObject shape, without requiring
  a full organisation profile. Verified other event types are acknowledged without
  creating memberships or changing roles.
- Errors use `application/problem+json`, including for non-JSON Accept headers,
  with stable `code` and `traceId` extensions. Codes include `unauthenticated`
  (401), `forbidden` (403), `ambiguous_credentials`/`invalid_request` (400),
  `validation_failed` (400, with field `errors`), `not_found` (404),
  `method_not_allowed` (405), `dependency_unavailable` (503), and `internal_error`
  (500). Health-probe bodies retain their deliberately minimal status-only format.
  Validation endpoints should return `Results.ValidationProblem` to preserve
  field errors. Request cancellation is not converted to success.
- Dependency/unexpected errors are logged with code, exception type, and trace,
  never exception messages or stack traces in responses. JWT framework logs
  containing token-derived values are suppressed in favor of safe diagnostics.
  Do not enable raw-header, token, secret, or webhook-signature logging.
  EF diagnostics containing provider exception details are suppressed; sanitized
  API failure logs retain error code, exception type, and trace. Transient PostgreSQL
  connection failures return `503`, while unrelated constraint/programming errors
  remain `500`.

## Organisation lifecycle and concurrency

Clerk remains the authority for organisation existence, membership, and roles.
The Backend API `GET organizations/{escapedId}` must return `200` with the exact
requested ID; `404` means absent. Other statuses, invalid JSON/IDs, transport
failures and timeouts return `503 dependency_unavailable`. Successful existence
checks alone are cached for at most 60 seconds per instance. Per-ID gates
coalesce concurrent checks; cache size is bounded and unused gates are removed.
Expired checks never fall back to stale access during an outage.

Every directory check reads the persistent deletion tombstone before consulting
the cache; an in-flight Backend API response is also rechecked before caching.
Deletion overrides fresh cache entries and blocks onboarding, including when it
arrives before the first organisation. Webhooks never delete financial rows.
Tombstone, local `DisabledAt`, and Svix message receipt commit together; retries
and concurrent duplicate deliveries return `204` only after durable receipt
confirmation. Older create/update notifications cannot resurrect a tombstone.

Cross-instance PostgreSQL advisory locks serialize lifecycle operations, including
the absent-row case. Onboarding holds a session lock on an explicitly open
connection around its tombstone check and a single EF `SaveChangesAsync` for
organisation plus audit. EF owns the implicit transaction; only the named
`UX_Organisations_ClerkOrganisationId` uniqueness violation is recovered after
rollback. Deletion uses transaction locks for receipt and organisation, then
commits all effects atomically. Use direct PostgreSQL or session-affine pooling;
transaction-mode external pooling is incompatible with session advisory locks.
Connections and locks are released in `finally`, including failures/cancellation.

The initial audit stores `organisation.created`, actor `clerk:{sub}`, and local
organisation ID, never request payloads or secrets.

## Integration credentials

Send a credential in `X-Api-Key`, never in a URL or together with Authorization.
The default `Alizep` scheme forwards to `ApiKey` when that header is present,
otherwise to `Clerk`. Tokens have the form `alizep_{32-hex-UUID}.{43-base64url-secret}`;
the secret contains 256 random bits. Only the SHA-256 digest of the entire token
is persisted. Parsing rejects malformed/noncanonical encodings before database
access, and verification uses constant-time digest comparison.

Authentication queries PostgreSQL on every request without caching keys or
revocation state. It verifies active organisation ownership and Clerk existence
using the existing organisation access boundary and directory/tombstone checks.
It rechecks revocation after the potentially slow directory lookup. Disabled or
deleted organisations cannot authenticate keys; dependency outages remain `503`,
not `401`. Invalid, unknown and revoked credentials return `401`.

Keys can call `GET /v1/organisations/{organisationId}` only for their own organisation
with `financial:read`. Write-only keys receive `403` there; write does not imply
read. Clerk-only endpoints retain explicit Clerk scheme selection, so even a valid
API key receives `401` there, never Clerk Admin privileges. Clerk Member/unknown-role
sessions receive `403` on key management. Authenticated Clerk Admin cross-tenant
lookups and unknown resources return indistinguishable `404`. OpenAPI expresses
Clerk **or** ApiKey only on the financial-read organisation route; management, current
organisation and identity operations remain Clerk-only. There are no financial
mutation endpoints in this phase.

Key mutations acquire the existing organisation lifecycle session advisory lock,
recheck access after acquiring it, and release the lock/connection in `finally`.
This prevents deletion from overtaking an admitted mutation, or a waiting mutation
from creating credentials after deletion. Direct/session-affine PostgreSQL remains
required. Creation saves the hash and `key.created` audit together. Revocation uses
a transaction and conditional update of `RevokedAt`, with `key.revoked` in the same
transaction, ensuring concurrent/repeated requests record at most one event.
Audit actors are `clerk:{sub}` and targets are key UUIDs; neither audit nor logs
contain tokens, hashes, request bodies, or provider error messages. A request
already authenticated before a revocation commits is not retroactively cancelled.

Run the focused credential and HTTP contract checks:

```powershell
dotnet test --project api\Api.Tests\Api.Tests.csproj -- --filter-class '*ApiKey*' --filter-class '*HttpContractTests' --filter-class '*AuthorizationTests'
```

Run the scoped PostgreSQL lifecycle suite with no live Clerk credentials:

```powershell
dotnet test --project api\Api.Tests\Api.Tests.csproj -- --filter-class '*Organisation*' --filter-class '*ClerkWebhookTests' --filter-class '*HttpContractTests'
```

Tests retain the real directory, cache, token validation, authorization, EF and
PostgreSQL. Only the external directory HTTP transport is controlled; synthetic
Svix-signed webhook bodies exercise verification and raw-body handling. Tests
force cross-instance races, pre-commit failure/rollback/retry, expiry/outage, and
deletion during onboarding. No live Clerk resources are provisioned.

The Dockerfile uses `api\Api` as its build context, a non-root runtime user,
and port 8080. Its restore uses the committed lock file. Production deployment
configuration is deferred; this bootstrap does not deploy anything.

## Generated contract and acceptance boundary

From the root with the pinned tools on PATH, export through the tested host
and regenerate using the maintained generator (not hand-edited output):

```powershell
$env:ALIZEP_OPENAPI_OUTPUT = Join-Path $PWD 'api\Api\openapi.json'
dotnet test --project api\Api.Tests\Api.Tests.csproj -c Release -- --filter-class '*OpenApiTests'
corepack pnpm@12.10.1 --dir web run api:generate
```

Commit schema and client together. Foundation verification generates both twice,
compares SHA-256 hashes, then independently checks both worktree and index against
HEAD. Restoring generated files in the worktree does not excuse different staged
blobs. Neither drift check changes the index.
Backend tests use real disposable PostgreSQL and controlled external Clerk
transport, not live authentication.

Live sign-in/session renewal, mapped organisations and real Admin/Member
acceptance remain **blocked until approved development resources are supplied**.
All live browser variables and the separate explicit command are documented in
[`web\README.md`](../web/README.md#deferred-live-clerk-acceptance). Ordinary CI
never invokes them. Final production CI/CD, provisioning verification and cutover
remain phase 5; `.github\workflows\foundation.yml` only verifies the foundation.
