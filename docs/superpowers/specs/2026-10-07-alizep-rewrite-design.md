# Alizep rewrite: architecture and delivery design

Date: 2026-10-07

Status: consolidated document approved by the user on 2026-10-07; phase-1 planning authorised.

Repository split (2026-12-19): `NdoleStudio/alizep` contains the new foundation.
References to `frontend`, `AlizepApi`, and the old Firebase deployment below
describe the migration source in `NdoleStudio/alizep-legacy`, not local paths.

## 1. Purpose and scope

Rewrite the legacy `frontend` and `AlizepApi` applications into `web` and `api`.
Keep the `Api` and `Api.Tests` projects together under `api`, with the solution
at `api\Api.slnx`. Reuse verified business requirements,
not the existing implementation or database schema. Existing financial data must
migrate into the redesigned PostgreSQL ledger.

This document is the shared architectural contract for five delivery phases.
Each phase receives a focused technical specification and implementation plan
before its implementation. This is not a production migration runbook or a
claim that every table, endpoint, or algorithm has already been implemented.

The initial workload target is approximately 1,000 sales per day per
organisation, with roughly ten legacy transaction records per sale. This is
about 3.65 million entries per organisation per year if that entry count holds.
Preserving financial meaning takes priority over minimising the number of rows.

### Included

- Authentication, organisations, organisation switching, and role enforcement.
- Hierarchical chart of accounts and independently reconcilable native balances.
- Grouped financial activity, transaction entry, search, sorting, pagination,
  historical editing, and audited voiding.
- Income, expenses, profit, historical statements, and currency valuations.
- Effective-dated exchange rates, explicit deal rates, and confirmed restatements.
- Integration API keys, audit history, and visible background-job progress.
- Financial data migration, reconciliation, and a scheduled write-freeze cutover.
- A final CI/CD setup and deployment-verification task.

### Excluded

No invoicing, inventory management, subscriptions, general ecommerce/order
subsystem, FIFO funding lots, credit limits, closed accounting periods,
legacy write-API compatibility layer, frontend server runtime, separate worker
deployment, or Cloud Run Jobs.

All historical periods remain editable with an audit trail. Financial records
are not physically deleted to implement an ordinary Edit or Delete operation.

## 2. Technology and deployment decisions

| Surface              | Decision                                                                                         |
| -------------------- | ------------------------------------------------------------------------------------------------ |
| Frontend             | Current stable Next.js App Router, React, TypeScript, and Material UI; static export from `web`. |
| Frontend hosting     | Cloudflare Pages. No Workers, OpenNext, or vinext.                                               |
| Backend              | .NET 10 / ASP.NET Core modular monolith in `api\Api`.                                            |
| Database             | PostgreSQL, using compatible supported .NET data-access dependencies.                            |
| Interactive identity | Clerk, replacing Firebase.                                                                       |
| Membership and roles | Clerk Organizations; Admin has full financial access, Member is read-only.                       |
| Integration identity | Organisation-scoped API keys managed by Admins.                                                  |
| Backend hosting      | One Google Cloud Run service, on a separately configured domain such as `v2.api.alizep.com`.     |
| Background execution | Cloud Tasks invokes bounded job handlers in the same service.                                    |
| Recovery             | Cloud Scheduler invokes a recovery/dispatch endpoint in the same service.                        |

The user will configure backend hosting and migrate their existing login to
Clerk. Application ownership still requires an explicit legacy-to-Clerk identity
and organisation mapping; creating a new login must not orphan financial data.

Use current stable, mutually compatible dependencies and framework conventions.
Do not interpret "latest" as adopting previews or incompatible package majors.
Use official documentation and public package registries instead of Context7,
as explicitly approved by the user.

Research on 2026-10-07 returned Next.js 16.4.0, React 19.3.0, Material UI and
`@mui/material-nextjs` 9.4.0, and .NET 10 LTS patch 10.0.12. These are research
observations, not permanent version pins. Phase 1 rechecks stable releases,
runtime support, peer dependencies, database-provider compatibility, and Clerk
static-export support, then records exact selected versions in reproducible
dependency files. No "latest" ranges are used to make production builds drift.

## 3. Application boundaries

The browser loads static assets from Cloudflare Pages and calls the .NET API.
Only the backend accesses PostgreSQL. Financial rules must not be duplicated in
frontend calculations or Next.js server features.

Use a modular monolith with clear boundaries for identity/access, organisations
and accounts, ledger posting, currency valuation, reporting, background work,
and migration. Share domain logic between interactive requests and task
handlers. Do not introduce microservices or a separate analytics database
without measured need.

### Static frontend

- Export fixed pages and carry dynamic identifiers in query parameters, such as
  `/accounts/detail?accountId=123` and `/transactions/detail?transactionId=456`.
- Do not attempt to prebuild routes for all future accounts or transactions.
- Use client-side authenticated data fetching and a typed client derived from
  the new API contract. Keep request caching separate from local form/UI state.
- Never embed private financial data in build output or retain another
  organisation's data after organisation switching or logout.
- Treat monetary strings as exact values. Approximate chart coordinates are
  presentation only and must not become authoritative totals.
- Include loading, empty, validation, unauthorised, failure, and recalculation
  states. A pending report is not presented as current without its cutoff.

### API conventions

Publish an OpenAPI contract early for both the frontend and external producers.
Use typed request/response models, explicit validation, consistent structured
errors, cancellation, and organisation-scoped authorisation. Do not return
success-shaped responses for failed financial operations.

The contract distinguishes a business group, a journal event, and its entries.
Use explicit currencies and exact decimal-string money/rate fields rather than
depending on JavaScript floating-point precision. Query pagination and ordering
are stable, and searches execute in the backend.

Financial mutation requests include idempotency keys. Reusing a key with a
different request is a conflict, not a successful replay. Concurrent edits use
revision checks rather than last-writer-wins overwrites.

## 4. Authentication and organisation access

Use Clerk's client-side Next.js integration without request-time `auth()`,
`clerkMiddleware`, or a dynamic `ClerkProvider`. Use hosted authentication or
static-compatible UI/routing. Validate the chosen flow against the actual
static export, not just the Next.js development server.

The browser obtains a Clerk session token and sends it in the Authorization
header for cross-origin API requests. .NET validates its signature, expected
issuer/algorithm, validity period, and authorised-party policy using Clerk
public keys with rotation support. Define the token claim contract explicitly;
do not assume an audience claim or an obsolete organisation-claim layout.

Clerk owns memberships and role assignments. Alizep owns financial organisation
settings and maps each organisation to a unique Clerk organisation ID.

| Identity              | Application access                                                                                                  |
| --------------------- | ------------------------------------------------------------------------------------------------------------------- |
| Clerk Admin           | Financial reads/writes, corrections, restatements, organisation financial settings, and integration-key management. |
| Clerk Member          | Read-only financial access; no posting, edits, voids, restatements, or key management.                              |
| Integration key       | Only its explicit permissions, in its bound organisation; no Clerk membership administration.                       |
| Task service identity | Only the designated internal job/recovery operations, not interactive customer access.                              |

Every resource lookup checks organisation ownership. For interactive financial
requests, the active authenticated organisation must match the requested
organisation. Frontend route guards are not an authorisation boundary.

Verify and deduplicate Clerk lifecycle webhooks and reconcile local mappings.
Deleting a Clerk organisation must not cascade-delete financial history.
Preserve durable actor references even if an identity is later removed.

Phase 1 specifies and verifies the maximum membership/role revocation delay,
token renewal behaviour, and handling of Clerk outages. Do not promise instant
revocation from offline JWT verification or use indefinitely stale membership
caches. Privileged requests must not bypass the selected freshness policy.

API keys are named, revocable, hash-stored, shown only at creation, and never
included in frontend assets. Audit records distinguish human actors,
integrations, and background execution on behalf of an initiating actor.

## 5. Ledger model and invariants

| Concept                   | Responsibility                                                                                                     |
| ------------------------- | ------------------------------------------------------------------------------------------------------------------ |
| Transaction group         | Non-financial grouping by order/reference, with descriptions and provenance.                                       |
| Journal                   | One atomic financial event with balanced base-currency debit/credit entries.                                       |
| Entry                     | Effect on an account, with native currency/amount, base value, valuation provenance, and financial classification. |
| Account                   | Organisation-owned chart node with explicit type, currency, and hierarchy.                                         |
| Correction                | Append-only linkage that voids/replaces an earlier event without erasing its recorded history.                     |
| Valuation/report revision | Reproducible interpretation and derived results for a defined source/rate cutoff.                                  |

Commit all entries of an event, required balance changes, audit information,
idempotency outcome, and durable work intent in one database transaction.
An unbalanced event cannot be partly posted.

Account classifications distinguish assets, liabilities, equity, income, and
expenses. Do not infer financial behaviour from account names or translate all
legacy "Deposit" records into accounting credits.

Each journal balances in the organisation's base currency. Native quantities
remain explicit; adding NGN and FCFA directly is not a balancing check.
Precision and any balancing-rounding adjustment follow a documented policy.

Use effective time for the financial chronology and recorded time plus a stable
sequence for when the system learned about an event. Define deterministic
same-timestamp ordering. A report can show corrected history or history as
known at a specified recorded cutoff.

A real later refund is a new financial event. Correcting an erroneous old record
is a historical correction. Do not conflate the two.

### Reference sale: 7,210 FCFA

The user's confirmed example is a gross sale of 7,210 FCFA, a cost price of
7,000 FCFA, a collection fee of 72 FCFA, and a fulfilment fee of 70 FCFA.
Profit is **68 FCFA**.

Payment journal:

| Account                         | Debit FCFA | Credit FCFA |
| ------------------------------- | ---------: | ----------: |
| MTN Collections, asset          |      7,138 |           0 |
| Payment processor fees, expense |         72 |           0 |
| Sales revenue                   |          0 |       7,210 |

Fulfilment journal:

| Account                              | Debit FCFA | Credit FCFA |
| ------------------------------------ | ---------: | ----------: |
| Cost of goods sold, expense          |      7,000 |           0 |
| Provider wallet, principal deduction |          0 |       7,000 |
| Fulfilment fees, expense             |         70 |           0 |
| Provider wallet, fee deduction       |          0 |          70 |

This is one group, two journals, and seven entries. Preserve separate principal
and fee deductions when they correspond to separate provider statement lines.
The wallets change by +7,138 and -7,070 FCFA respectively.

The legacy initial Sales deposit and matching withdrawal in this example are
only grouping records. Preserve their provenance without creating financial
postings. Validate that interpretation for other legacy patterns before applying
the same mapping.

## 6. Money and currency valuation

Use exact decimal arithmetic and explicit currency precision, rate direction,
and rounding. Preserve the legacy FCFA scale of 100 when decoding source data;
do not assume its integer amounts already follow a new currency convention.
Do not discard legacy fractional values during normalisation.

Keep three different valuations:

| Valuation              | Purpose                                                                   |
| ---------------------- | ------------------------------------------------------------------------- |
| Transaction-date rate  | Value income, expenses, or another financial event at its effective time. |
| Blended carrying value | Track the book value of owned foreign funds or outstanding foreign debt.  |
| Reporting-date rate    | Show consolidated foreign balances at the selected report date.           |

Maintain an organisation's effective-dated rate schedule against its base
currency. Rates must be positive and their effective selection unambiguous.
Use the scheduled rate by default and allow an explicit deal-rate override.
Actual currency exchanges retain both exchanged amounts and separately stated
fees instead of replacing the deal with a scheduled estimate.

Retain the rate source/version and computed base amounts. A new rate going
forward does not automatically restate old income or costs. Missing rates
required to value a posting prevent that posting. Missing reporting-date rates
produce an explicitly incomplete valuation, not a supposedly complete total.
Never silently assume parity or omit an account from a total.

### Positive balances: moving weighted average

Keep native balance and base-currency book value per money-holding account.
Funding adds to the pool; withdrawals remove a proportional book value.
Calculate from precise quantities rather than a rounded display rate.

Funding 1,000 NGN for 500 FCFA and another 500 NGN for 300 FCFA creates
1,500 NGN with 800 FCFA book value. Spending 300 NGN removes 160 FCFA of book
value, leaving 1,200 NGN and 640 FCFA.

If that fulfilment is valued at 180 FCFA at its transaction-date rate, recognise
180 FCFA of expense and 20 FCFA of realised FX gain. There is no FIFO lot
allocation subsystem.

### Negative balances: unlimited credit

Every money-holding account allows unlimited negative balances. There is no
credit-limit configuration or prepaid-wallet funding-shortfall rejection.
This does not reinterpret negative revenue/expense totals as borrowing.

- Consume owned funds at their blended carrying value while positive.
- Track borrowing and its base carrying value separately while negative.
- Split withdrawals crossing zero into owned-fund consumption and borrowing.
- Split deposits crossing zero into debt repayment and a new positive pool.
- Clear residual carrying-value rounding on full settlement/depletion.
- Never divide by zero or blend positive assets and negative debt into one rate.

Borrowing increases a debt pool at the applicable transaction/deal valuation.
Repayment removes a proportional share of debt book value; differences from
the value paid are realised FX. Reports can present the signed native account
balance while distinguishing assets from liabilities in financial totals.

Phase 2 specifies balanced posting templates for each zero-crossing case,
currency exchanges, transfers, repayments, refunds, and opening balances.
Backdated corrections must replay dependent pool transitions and realised FX,
not merely adjust today's balance.

### Reporting and historical rate changes

The consolidated overview defaults to reporting-date valuation, with native
balances, book values, and unrealised FX differences available separately.
Opening a report creates no revaluation journal and does not turn unrealised
FX into operating income.

A wallet containing 456 NGN with 228 FCFA book value has a reporting-date
equivalent of 273.60 FCFA at 0.6 FCFA/NGN, with a 45.60 FCFA unrealised gain.
It still holds exactly 456 NGN.

A historical schedule correction requires a preview and explicit confirmation.
Preserve explicit deal overrides; include downstream changes to carrying values
and realised FX in the impact analysis. Preserve originally booked values and
rates in the audit history, and publish restated values as a new revision.
Each published journal valuation must remain balanced; derived book values and
FX entries cannot be revised independently.

## 7. Balances, reports, and revision consistency

Store rebuildable per-account daily movement aggregates, not monthly copies of
the entire chart tree. Aggregate debits, credits, and net movements, with native
and base valuations distinguished. Maintain rebuildable cumulative checkpoints
to bound historical balance work.

A historical balance combines a valid opening checkpoint, subsequent daily
movements, and entries within the partial day. An account statement calculates
running balances over its requested range using deterministic ordering.

Monthly income/expense/profit charts sum movement buckets by classification.
Transfers and top-ups do not become income because money entered an account.
Roll up account postings through the hierarchy without counting parent totals
again. Account hierarchy/classification changes require an explicit report
interpretation and revision policy in phase 3.

Use an explicit organisation reporting timezone and half-open date ranges.
Do not reproduce frontend timezone offsets or hardcoded account-name matching.

A correction moving an event between months removes its old bucket contribution
and adds its replacement. Later native movement buckets need not be rewritten,
but affected cumulative checkpoints become invalid. Queries must use valid
checkpoints or recompute from an earlier valid boundary, never use stale ones
as if correct.

Current posted native balances update transactionally for ordinary writes.
Effective-date balances exclude not-yet-effective events. Large historical
correction batches can remain pending until their coherent revised state is
ready; the UI must distinguish accepted requests from published corrections.

Large restatements build a replacement revision in the background. During that
work, serve the last complete report revision with its data cutoff and status.
Current native balances may be fresher than that report; label their cutoffs
separately rather than combine them into a supposedly consistent total.

Build to a known source cutoff, account for intervening writes, and publish only
after consistency checks. Publication atomically switches the active revision.
Use a short database-coordinated publication boundary, not an hours-long
transaction or a freeze throughout the rebuild.

Reports identify both the financial/recorded cutoffs and the published revision.
An "as recorded then" query cannot use a restatement that had not been published
at its selected knowledge cutoff. Retain enough revision history to reproduce
previously published results.

## 8. Durable background execution

One Cloud Run service hosts both interactive routes and internal task handlers.
The queue is an execution mechanism; PostgreSQL is the source of job truth.

1. Save a job and outbox dispatch intent with the financial request.
2. Attempt immediate task enqueueing after commit.
3. Cloud Tasks sends an authenticated push request containing a job/chunk
   reference, not a trusted replacement for persisted financial inputs.
4. The handler claims eligible work, processes a bounded chunk, and commits its
   checkpoint, outputs, and next dispatch intent.
5. Return success only after durable completion of that chunk.
6. Continue until verification and atomic report publication complete the job.
7. Cloud Scheduler periodically invokes recovery/dispatch in the same service
   to recover undispatched or stalled work.

Use transactionally recorded progress, leases with fencing or equivalent
concurrency control, and idempotent effects. Retries may overlap a previous
attempt after timeout. Task order and exactly-once delivery cannot be assumed.
Do not keep one database transaction open for an entire historical rebuild.

Cloud Tasks HTTP handlers have a maximum 30-minute deadline. Choose smaller
bounded chunk budgets and coordinate them with Cloud Run and database timeouts.
Do not acknowledge a task and leave its work running in process memory.

Limit task concurrency and database resource consumption to protect interactive
traffic. Record retry exhaustion and terminal failures visibly, with controlled
retry/resume; do not leave jobs indefinitely marked as running.

Validate Google-signed OIDC tokens against the designated service account and
audience for task/recovery routes. The public API's Clerk/key authentication
does not authorise those routes. Cloud Tasks headers are diagnostic metadata,
not proof of identity.

The outbox closes the failure gap between PostgreSQL commit and task creation.
Use deterministic dispatch identities plus database idempotency; task-name
deduplication alone is insufficient. The scheduled recovery process also
monitors jobs whose queue retries are exhausted.

## 9. Migration and reconciliation

Use a rehearsed one-way migration followed by a scheduled write-freeze cutover.
Do not dual-write or maintain a legacy request adapter in the production API.
The user will update external integrations to the new contract before cutover.

### Rehearsal and transformation

- Back up and inventory a consistent source copy, including account hierarchies,
  transaction groups, rate history, and existing application identity mappings.
- Preserve source records and deterministic source-to-target mappings.
- Make imports rerunnable without duplicates.
- Decode amounts explicitly and transform only recognised financial patterns.
- Reconstruct opening balances, positive/debt carrying pools, and history from
  available evidence. Missing acquisition values require an approved migration
  valuation or adjustment, not an invented rate.
- Quarantine missing accounts/rates, orphaned records, ambiguous groups, and
  other exceptions for reconciliation. Never drop records silently.

Previously deleted or overwritten legacy history is recoverable only where
retained records or backups supply it. The new audit history must not claim to
know information that the legacy system did not preserve.

Legacy snapshots are comparison evidence, not the authoritative import source.
Preserve posted numeric amounts rather than recomputing them from descriptive
percentage notes.

### Acceptance gates

| Check                 | Required result                                                                                                    |
| --------------------- | ------------------------------------------------------------------------------------------------------------------ |
| Coverage              | Every source record is mapped, classified as non-posting, or recorded as an explicit exception.                    |
| Native reconciliation | Money-account movements and balances match at sampled historical cutoffs and cutover, except approved adjustments. |
| Integrity             | Journals balance; references, currencies, organisation isolation, and correction links are valid.                  |
| Financial meaning     | Confirmed examples reproduce the intended revenue, cost categories, fees, and profit.                              |
| FX                    | Book values and valuation differences reproduce the chosen rules; differences from legacy reports are explained.   |
| Derived data          | Aggregates/checkpoints match independent calculations from migrated ledger data.                                   |
| Identity              | The new Clerk user/organisations have the correct migrated ownership and access.                                   |

Unresolved material exceptions block launch. Do not force new revenue/expense
reports to reproduce legacy grouping or conversion errors. Document and approve
such differences.

### Cutover and recovery

Measure the rehearsal before setting the maintenance window. Freeze every
legacy writer, including integrations and background jobs, and perform a final
consistent import or a verified equivalent finalisation. A last-updated query
alone cannot detect deleted legacy records.

Repeat reconciliation before enabling new writes. Switch the frontend and
updated producers, verifying auth, organisation mapping, idempotency, reference
lookup, representative sales, and refunds.

Keep the legacy applications/data read-only for investigation. Before new writes,
an aborted cutover can return to the frozen source. After new writes, a rollback
requires preserving and reconciling those writes; switching a URL back to MongoDB
is not a safe recovery plan.

## 10. Verification and performance strategy

Correctness is the first gate. Use unit/property tests for money, valuation and
invariants; integration tests against PostgreSQL for atomicity, concurrency,
idempotency and publication; and browser/API tests for complete user flows.

Required reference cases include:

- The 7,210 FCFA sale with 7,000 cost, 72 collection fee, 70 fulfilment fee,
  68 profit, and reconcilable wallet movements.
- Receiving 500 FCFA while spending 200 NGN valued at 100 FCFA: 400 FCFA
  operating profit and a provider balance moving from 656 to 456 NGN, assuming
  the consumed funds also have 100 FCFA carrying value.
- Multiple funding rates, proportional withdrawals, realised/unrealised FX,
  depletion, borrowing, repayment, and both directions of zero crossing.
- Historical edits/deletes affecting dates, accounts, currencies, rates,
  carrying pools and later events; explicit rate overrides remain preserved.
- Concurrent postings/edits, duplicate idempotency keys, interrupted writes,
  duplicate/overlapping tasks, recovery after commit-before-enqueue failure,
  and writes arriving during rebuild publication.
- Same-timestamp ordering, day/month/year boundaries, reporting timezones,
  missing rates, rounding residuals, and source amount scaling.
- Admin/Member isolation, cross-organisation attempts, revoked keys, organisation
  switching, Clerk membership changes, and task-route identity separation.
- Static-export direct links/refreshes, Clerk sign-in/session renewal/logout,
  CORS, and no private data or secrets in build output.
- Repeatable imports, explicit exceptions, reconciliation and cutover recovery.

Benchmark representative financial events, not only raw inserts. Include the
target annual volume, realistic account distribution, concurrent reads/writes,
backdated corrections and multiple organisations. Establish measured latency,
peak-throughput and resource budgets in the phase specifications before claiming
scalability. No unapproved response-time or peak-burst SLA is implied by the
daily sales target.

Start with organisation/account/effective-time indexes and database aggregation.
Phase 2/3 query plans determine additional indexes and partitioning. Avoid
premature sharding and do not load an organisation's entire ledger into API
memory for routine balances or charts.

## 11. Delivery phases and approval gates

| Phase                    | Focused specification and deliverable                                                                                                                                                |
| ------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| 1. Foundation            | Exact compatible toolchain, modular backend skeleton, PostgreSQL access, Clerk/static-export auth, roles, key lifecycle, initial OpenAPI contract, and basic automated build checks. |
| 2. Ledger and currency   | Schema/invariants, posting templates, correction semantics, money precision, blended asset/debt transitions, concurrency, rate selection, and reference-case integration tests.      |
| 3. Reporting and jobs    | Time/knowledge semantics, chart revision policy, aggregate/checkpoint queries, outbox/chunk/recovery protocol, publication algorithm and measurable performance budgets.             |
| 4. Complete frontend     | Legacy feature coverage on the new API, accessible responsive MUI screens, exact money display, role-aware controls, audit views and visible report/job status.                      |
| 5. Migration and release | Concrete mappings/exception policy, rehearsals, reconciliation evidence, producer readiness, maintenance runbook, recovery strategy, and final CI/CD/deployment verification.        |

After approval of this consolidated document, invoke writing-plans for phase 1
only. Each phase's focused technical specification and executable plan require
review before implementation. Approval of phase 1 does not authorise later phases.
Schema/API contracts needed by downstream phases must be reviewed before those
consumers are built; a foundation scaffold is not authority to invent financial
contracts contrary to this design.

### Final task: CI/CD setup and deployment verification

This is an explicit final implementation task, not an optional follow-up.
Its deployment/readiness gates must pass before enabling production writes at
cutover; finalising CI is not work deferred until after customers are migrated.

- Complete pull-request/merge checks for frontend lint/types/build/tests and
  backend build/tests. Use commands supported by the selected framework versions.
- Use reproducible installs and supported CI actions/toolchains. Validate the
  static export rather than a server build.
- Deploy `web` static output to Cloudflare Pages, with environment-specific
  public API URL and Clerk publishable configuration. Restrict preview access
  and API origins deliberately; do not wildcard privileged origins.
- Supply the backend container and configuration contract for the user's Cloud
  Run deployment, PostgreSQL access, Clerk validation/webhooks, Cloud Tasks,
  Scheduler, service identities, secrets, health checks and logging.
- Document and verify queue limits, retry/deadline settings, recovery schedule
  and required IAM permissions. Do not rely on default broad service permissions.
- Run controlled database schema migrations once, not concurrently at every
  service instance startup.
- Verify the frontend against the configured backend domain, including a
  controlled financial flow, background recalculation, and failure visibility.
- Disable legacy write/deploy paths only as part of the approved cutover;
  preserve the read-only investigation/recovery path.
- Verify deployment rollback procedures separately from financial-data rollback.

Infrastructure provisioning and production credentials require the user's
configuration. CI must distinguish validated build/container artifacts from an
actual successful production deployment.

## 12. Research references

Reviewed on 2026-10-07; recheck version-specific guidance during implementation.

- [Next.js static exports](https://nextjs.org/docs/app/guides/static-exports)
- [Cloudflare Pages static Next.js deployment](https://developers.cloudflare.com/pages/framework-guides/nextjs/deploy-a-static-nextjs-site/)
- [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [PostgreSQL transaction isolation](https://www.postgresql.org/docs/current/transaction-iso.html)
- [Clerk Next.js setup](https://clerk.com/docs/nextjs/getting-started/quickstart)
- [Clerk rendering modes](https://clerk.com/docs/guides/development/rendering-modes)
- [Clerk authenticated cross-origin requests](https://clerk.com/docs/guides/development/making-requests)
- [Clerk JWT verification](https://clerk.com/docs/guides/sessions/manual-jwt-verification)
- [Clerk session and organisation claims](https://clerk.com/docs/guides/sessions/session-tokens)
- [Clerk organisation roles](https://clerk.com/docs/guides/organizations/control-access/roles-and-permissions)
- [Cloud Tasks with Cloud Run](https://cloud.google.com/run/docs/triggering/using-tasks)
- [Cloud Tasks HTTP handlers and authentication](https://cloud.google.com/tasks/docs/creating-http-target-tasks)
- [Cloud Tasks delivery/order/retry considerations](https://cloud.google.com/tasks/docs/common-pitfalls)

Package-release observations came from the public npm registry `latest`
metadata for `next`, `react`, `@mui/material`, and `@mui/material-nextjs`.
