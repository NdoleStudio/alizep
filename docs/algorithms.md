# Alizep algorithm reference

Companion to the [engineering handoff](architecture.md). Describes the
implementation through #69. Read the [ledger specification](superpowers/specs/2026-12-19-phase-2-ledger-and-currency-design.md)
for the business rationale. Paths below are relative to `api/Api` unless
stated otherwise. Examples use XAF as the base; the same arithmetic applies
to all supported currencies. All numbers shown are synthetic.

**Index:** [Money](#exact-money) · [Wallet pools](#wallet-pools) ·
[Postings](#posting-templates) · [Retries](#command-boundary) ·
[History](#reading-history) · [Rates](#exchange-rate-schedules) ·
[Replay](#historical-replay) · [Jobs](#durable-jobs) ·
[Statements](#statements-and-valuation) · [Reports](#published-reports) ·
[Migration](#offline-migration-evidence).

## Exact money

Source: [LedgerMath](../api/Api/Ledger/LedgerMath.cs),
[JournalContracts](../api/Api/Ledger/JournalContracts.cs).
Tests: [LedgerMathTests](../api/Api.Tests/Ledger/LedgerMathTests.cs).

- Money is `numeric(22,2)` (20 integer digits), including XAF. Rates are
  positive `numeric(24,12)` (12 integer digits), **base units per one
  foreign unit**. Inputs are unsigned ASCII decimal strings, with digits
  on both sides of a decimal point if present. No exponent, thousands
  separator, sign or implicit rounding of excessive scale. Event amounts
  and fee quantities must be positive. Direction comes from kind.
- `Units(m)` converts an exact decimal to signed hundredths. Arithmetic
  uses `BigInteger` intermediates for scaled products. `Money(u)` rejects
  `abs(u) >= 10^22`; do not clamp, silently truncate or use binary floats.
- For a nonnegative numerator `n` and positive denominator `d`, compute
  `(q,r) = divrem(n,d)`. Increment `q` if `2r > d`, or if `2r == d`
  and `q` is odd. This is nearest, ties to even. Apply direction after
  rounding. At 0.5, 0.01 converts to 0.00 and 0.03 converts to 0.02.

```text
convert(amount, rate) =
  Money(roundRatio(Units(amount) * integer(rate * 10^12), 10^12))
allocate(total, part, whole) =
  Money(roundRatio(Units(total) * Units(part), Units(whole)))
```

Allocation requires `0 <= part <= whole`, `whole > 0`. Exchange fees
can exceed principal, so `ConvertByConsideration` uses the same ratio
without the allocation upper bound. When splitting a value, compute one
rounded side and subtract it from the original for the remainder.

## Wallet pools

Source: [WalletPosition.Apply](../api/Api/Ledger/WalletPosition.cs),
[JournalCalculator.MoveWallet](../api/Api/Ledger/JournalCalculator.cs).
Tests: [WalletPositionTests](../api/Api.Tests/Ledger/WalletPositionTests.cs).

`N` is signed native quantity, `B` its signed carrying cost in base money.
Positive is owned, negative is debt. This is a single blended pool, not a
FIFO lot inventory. A nonzero book balance must have the native sign; a
nonzero quantity can have zero book after rounding. Zero native requires
zero book. `dN` is a nonzero signed movement; `dE` is its signed base
consideration, zero or of the same sign.

```text
s = sign(dN); quantity = abs(dN)
closed = min(abs(N), quantity) if sign(N) == -s else 0
closingNative   = s * closed
closingBook     = 0 if closed == 0 else s * allocate(abs(B), closed, abs(N))
closingEconomic = s * allocate(abs(dE), closed, quantity)
openingNative   = dN - closingNative
openingBook     = dE - closingEconomic
realisedFx      = closingEconomic - closingBook
after           = (N + dN, B + closingBook + openingBook)
```

An addition on the same side adds its consideration to book. A reduction
releases proportional carrying value. Crossing zero closes the old pool
first, then opens the other side at the residual deal value. Full closure
releases the entire remaining book, including earlier rounding residuals.
There is no division by a rounded average price.

| Before `(N,B)` | Movement `(dN,dE)` | Closing book / economic | New position | Signed FX line |
| --- | --- | --- | --- | --- |
| `(100,50)` | `(+50,+40)` | `0 / 0` | `(150,90)` | none |
| `(100,50)` | `(-40,-24)` | `-20 / -24` | `(60,30)` | `-4` gain |
| `(100,50)` | `(-150,-90)` | `-50 / -60` | `(-50,-30)` | `-10` gain |
| `(-50,-30)` | `(+80,+56)` | `+30 / +35` | `(30,21)` | `+5` loss |

Entries use positive debit, negative credit. A closing line has economic
value `closingBook + realisedFx`; an opening line has economic value equal
to its book. A nonzero FX line posts its signed book amount to the gain
(negative) or loss (positive) system account with **zero economic value**.
Reporting reverses this debit/credit sign for net FX profit. For the second
row an expense debits 24, the wallet credits 20 book and 24 economic, and
the FX gain credits 4 book. Both columns balance independently.

## Posting templates

Source: [JournalEndpoints](../api/Api/Ledger/JournalEndpoints.cs),
[JournalCalculator](../api/Api/Ledger/JournalCalculator.cs),
[AccountEndpoints](../api/Api/Ledger/AccountEndpoints.cs).
Tests: [JournalPostingTests](../api/Api.Tests/Ledger/JournalPostingTests.cs).

`group` accounts organise the chart; only wallets and categories receive
posting lines. Wallets start at zero in XAF, NGN, USD or EUR; categories
use base currency. First account creation installs system roles for
opening equity, rounding and realised FX. Protect role identity, not a
display label. Do not archive a system account, nonempty wallet or group
with active children. Restore parents first.

A transaction group contains 1–50 events with a reference. Appending targets
an existing group. Each event has at most 16 fees. Validate kind-specific
fields, membership of every account in the organisation, active state,
category classification, distinct wallets and explicit-offset timestamps
(at most six fractional digits). No future postings. Normal processing
uses request order, assigns increasing organisation sequences and applies
each resulting wallet position before the next event. An earlier time than
the last activity of either touched wallet requires explicit replay.

`C(x)` below is conversion using the resolved quote. `Move` is the pool
algorithm above; its signed consideration is not necessarily its book delta.

| Kind | Movement and balancing entries |
| --- | --- |
| `openingFunds`, `openingDebt` | First wallet event only. Move `+amount` or `-amount` with the corresponding signed opening value; offset opening equity. Foreign wallets require explicit `baseValue`; base wallets use native amount. No fees or rate. |
| `collection` | `net = gross - sum(fees)` must be nonnegative. Move `+net` at `C(net)` if nonzero. Debit each expense fee at `C(fee)` and credit income `C(gross)`. Post `C(gross) - C(net) - sum(C(fee))` to rounding. |
| `expense` | Move `-amount` at `-C(amount)` and debit expense `C(amount)`. Deduct each fee separately afterward. |
| `funding` | Move positive amount and credit liability or equity, not income. Then deduct fees. |
| `repayment` | Move negative amount and debit liability, not expense. Then deduct fees. |
| `transfer` | Same currency only. Carry the owned portion at book, value any newly borrowed portion at the quote, receive their combined value into the destination pool, then deduct source fees. |
| `exchange` | Different currencies only. Pay actual source quantity, receive actual destination quantity, using one base consideration on both legs. Value fees on the source separately. |
| `customerRefund` | Append against a collection. Deduct from wallet and debit the original income category. |
| `providerRefund` | Append against an expense. Increase wallet and credit the original expense category. |
| `feeRecovery` | Append against one original zero-based fee index. Increase wallet and credit its expense category. |

Skip zero category lines. If fees consume the entire collection, there may
be **no wallet line**, but the event still advances wallet activity. A journal
with no representable lines is rejected. Require `sum(Book) == 0` and
`sum(Economic) == 0` for every journal, not just the group. Do not sum
native quantities across different currencies as a balancing test.

### Worked postings

- **Sale:** collect 7,210 XAF with a 72 fee: wallet +7,138, expense +72,
  income -7,210. Pay provider 7,000 with a 70 fee: wallet -7,000 and -70,
  expenses +7,000 and +70. Income 7,210 less expenses 7,142 gives **68**
  operating profit. A fee is not deducted twice from a net collection.
- **Mixed transfer:** send 120 NGN from `(100,50)` at 0.60. Send the
  owned 100 at 50 and borrow 20 at 12. Source ends `(-20,-12)` before fees.
  A zero destination receives `(120,62)`, not `(120,72)`. A destination
  in debt can realise FX on closure. A fully owned, fee-free transfer
  needs no schedule quote. Fees can themselves cross zero.
- **Exchange:** paying 100 NGN to receive 57 XAF fixes consideration at
  57. A source fee of 3 NGN costs `57 * 3 / 100 = 1.71` XAF. A base leg
  forbids a separate rate; any stated base value must agree. With two
  foreign legs require either a positive base consideration or explicit
  source quote, not both. When a quote is supplied use it for fees;
  otherwise use the actual consideration ratio. Do not infer a transaction
  from two current market quotes.

### Refund links

Resolve the active original in the same group at the pinned revision.
The original must precede the refund; ties use journal sequence. A refund
wallet can differ but must use the original currency. Derive the category
from the source, never trust a client override. Linked returns have no
nested fees. Compare cumulative active native refunds with the original
gross or expense amount; track recoveries separately per fee index. For
a 100 collection with fee 3 and prior customer refund 40, at most 60 more
principal and 3 fee recovery remain, not a shared allowance of 63.

Corrections validate the **proposed set** of originals and linked journals
together. Replacing a source cannot strand an active refund, move it before
the source or exceed the new cap. A replacement cannot redirect its
`refundOf`, fee index or linked kind. A changed principal category may
require correcting linked returns together. Preserve `source` and
`externalId`; voiding a journal does not free its provider identity.

## Command boundary

Source: [LedgerAdministration](../api/Api/Ledger/LedgerAdministration.cs),
[PostgresLedgerStore](../api/Api/Data/PostgresLedgerStore.cs).
Tests: [LedgerAdministrationTests](../api/Api.Tests/Ledger/LedgerAdministrationTests.cs).

For a ledger mutation supply a nonempty UUID `Idempotency-Key` in D format.
The durable receipt key is `(organisation, caller, command UUID)`. A Clerk
caller is `clerk:{sub}`; API keys share the `integration` caller within the
organisation, while audit keeps the specific key actor. The fingerprint is
SHA-256 of the serialised operation and typed input, not a raw HTTP body.

1. Resolve access and actor, validate input and compute the fingerprint.
2. When preparation is needed, an early receipt lookup can skip expensive
   work. Otherwise capture the source revision and prepare outside the write
   lock. Replay uses a repeatable-read snapshot. Do not hold a financial
   write lock across network calls or a full history scan.
3. Begin a write transaction and take the PostgreSQL transaction advisory
   lock derived from `organisation:` plus the Clerk ID. Recheck active
   organisation and integration write authority under the lock.
4. Re-read the receipt **before** testing the prepared revision. Same
   fingerprint returns the saved status, JSON and location. Different
   fingerprint gives `409 idempotency_conflict`. A retry after a later
   posting can still recover its original receipt.
5. Reject stale prepared work with `409 stale_revision`. Otherwise execute.
   `Accept` stores receipt and audit; supplying changed IDs also creates
   the next ledger revision. A preview, report or queued receipt need not
   advance the ledger. Commit only accepted commands. A rejected or failed
   transaction must not leave partial financial entries.

External `(source, externalId)` checks are separate from command receipts.
They guard against a producer sending the same business event under another
key. Group and journal identities have their own checks; a group source can
be inherited. A draft, preview, confirmation, replay opt-in, queue request
and resume are distinct commands. Reuse a key only for the same operation
and reviewed body. Treat an interrupted request or malformed success as
uncertain; retain the exact command. Do not clear it solely because a
later attempt lost authentication. A definitive stale response requires
fresh review, not blind replay.

## Reading history

Source: [JournalRecords](../api/Api/Ledger/JournalRecords.cs),
[PostgresJournalRepository](../api/Api/Data/PostgresJournalRepository.cs),
[valuation publication migration](../api/Api/Migrations/20261229170640_ValuationPublication.cs).

Keep two axes independent: **effective time** tells when an event happened;
**revision** tells which facts and prices were known. `RecordedAt` describes
the revision. A report also has its own publication time and ID. Applying
today's data to an old date answers a different question from reading an
old revision. Do not equate a timestamp with a revision number.

```text
Organisation -> JournalGroup -> LedgerJournal (stable ID, sequence, provider ID)
                                  -> JournalVersion (facts, effective time, supersedes)
                                     -> JournalValuation (price, policy version)
                                        -> JournalEntry (ordinal, amounts, quote)
```

For organisation O at revision R:

1. Pick the newest version per journal with revision `<= R`. **Then**
   exclude voids and apply date/account filters. An older version must not
   reappear because its replacement moved outside the requested window.
2. For that version pick the latest valuation **visible through
   `PublishedValuations`** at `<= R`. Join its entries by organisation and
   valuation, ordered by ordinal. Use `RatePointId ?? ProposedRateId` for
   the published quote. `JournalValuations` also contains private writes.
3. A version can keep its original revision and gain a later valuation.
   Example: journal at R10, repriced at R12, voided at R15. At R11 read
   R10 facts and price; at R13 read R10 facts and R12 price; at R15 it
   contributes no active movement. A replacement's `expectedVersion` refers
   to the facts, not the last valuation or the current organisation head.

Every join, anti-join and cursor must be scoped to O. Preserve the schema's
balance, non-void, initial valuation and batch sealing constraints. Direct
valuations carry a revision; staged ones reference a private batch whose
publication supplies the effective revision. Do not mutate sealed batches.

For transaction browsing, pin the list revision through group membership
and each journal read. Membership requires a group and at least one version
of the journal visible at that revision, in original sequence order. Keep
voided journals in history. A refund appended at R12 with an R9 effective
date is absent when opening an R10 list, even after R12 has published.

For chronological group lists, use the lowest journal sequence and its
latest version at the pin, including the retained date on a void. A sale
on 1 October with a refund on 3 October still sorts before a 2 October
sale in oldest-first order. Correcting the sale date changes its position
only at revisions that include the correction. Break ties by ascending
group UUID in either direction. Resolve the cursor's date under the same
organisation, reference and revision before comparing the next tuple.

Apply search before cursor validation and pagination. Group reference and
description belong to the group. Notes are optional versioned facts: match
only the latest non-void version at the pin, never a superseded note. Omit
null notes from serialised commands so old receipt fingerprints remain valid.
Account and statement matches require a
published entry from the latest visible valuation of the active version.
If an expense moves from A to B at R12, an account search at R11 still
finds A. At R12 that line matches only B. Return the group once regardless
of how many entries match. A zero-net collection without a wallet entry
does not count as a statement movement for that wallet.

## Exchange rate schedules

Source: [RateEndpoints](../api/Api/Ledger/RateEndpoints.cs),
[PostgresRateRepository](../api/Api/Data/PostgresRateRepository.cs).
Tests: [RateScheduleTests](../api/Api.Tests/Ledger/RateScheduleTests.cs).

At revision R exclude points superseded by a successor visible by R, then
exclude null-rate retirements. Select the latest remaining `EffectiveFrom
<= instant` for the requested currency. A replacement or reinstatement
links to the previous version at the same instant, including a retirement.
Retirement removes that boundary, so the earlier applicable rate can extend
forward. The proposed interval ends **before** the next active point.

Opening balances and exchanges follow their own consideration rules. For
other events use base currency at one, then an explicit foreign deal rate,
then the fee-free owned transfer exemption, otherwise a scheduled quote.
`missing_rate` is not an invitation to assume one. Inside an affected
interval replay substitutes the proposed quote; outside it normal schedule
selection resumes. Carrying costs can affect transactions well beyond the
end of the interval, even when those transactions have explicit deal terms.

**Immediate preview:** `POST /rates/preview` under the organisation route.
The API finds active published entries that actually referenced the
currency's schedule in the interval. No dependencies means no replay plan.
Otherwise it starts at the earliest affected event and expands connected
wallets. Refuse a retirement that strands a required quote. Return interval,
before/after values, evaluated journal count and deltas. For each account,
`delta = proposed book movement - previous book movement`. Negate and sum
income/expense deltas for operating profit, separately negate FX role deltas,
and report end-position differences per wallet. Count evaluated events
before discarding unchanged valuation writes.

`POST /rates/confirm` reads the initiating actor's preview receipt, verifies
the source revision, rebuilds the proposal and compares impact. Only then
publish the point and replay together. A changed revision or impact requires
another preview. Confirmation uses its own idempotency key.

**Queued preview:** `POST /rates/preview-jobs` is explicit, not an automatic
fallback. It seeds wallets of that currency from the effective instant,
so its evaluation count need not equal the narrower immediate preview.
`no_rate_dependencies` directs the caller back to synchronous preview.
The job ID is also the proposed point ID. Staged entries referencing that
new point use `ProposedRateId`; the database ties them to the batch and
checks the point on publication. The worker accumulates the deltas across
chunks and stops at `preview`, **not** `completed`. Only its initiating
Admin can inspect `GET /rates/preview-jobs/{id}`, resume via the shared
correction resume route, or publish via `POST /rates/preview-jobs/{id}/confirm`.
The general correction GET hides rate jobs. Confirmation requires the same
source revision and commits the rate, final positions and batch together.
A competing confirmation invalidates other proposals on that revision.

## Historical replay

Source: [CorrectionReplay](../api/Api/Ledger/CorrectionReplay.cs),
[CorrectionEndpoints](../api/Api/Ledger/CorrectionEndpoints.cs),
[PostgresReplayRepository](../api/Api/Data/PostgresReplayRepository.cs).

Normal group creation/append rejects out-of-order wallet activity with
`replay_required`. After explicit review, a fresh command with `?replay=true`
inserts the group or append. A correction instead supplies a reason and
1–50 distinct changes with `expectedVersion` and either replacement facts
or a void. A replacement creates a new version with `SupersedesId` and the
same stable journal identity. New insertions get new sequences in request
order, even if their effective order is different.

### Synchronous algorithm

1. Pin the source revision in a read snapshot. Check version expectations,
   refund links and provider identity. Seed both **old and new** wallets
   and start at the minimum of old and proposed effective instants. Preserve
   the original request index for validation errors after sorting.
2. Fetch active events from that boundary for each unvisited wallet. Add
   both ends of transfers and exchanges to the frontier until no new
   wallets remain. Deduplicate by journal ID. Count distinct evaluated
   journals, including relevant linked checks and insertions; request
   1,001 where needed to detect overflow. Over 1,000 returns
   `409 replay_requires_background` without a partial write.
3. Read previous published lines for the affected suffix. For each wallet
   reconstruct the opening position as the current signed position **minus**
   that suffix's native and book totals, all from the same snapshot.
   Recover prior activity from active facts, not just entries.
4. Overlay replacements, remove voids, merge insertions and sort by
   `(EffectiveAt, Sequence)`. Recompute against detached accounts with
   the same calculator used by forward posting. Apply each result before
   the next event. Reject new archived references and a nonzero final
   position on an archived wallet. Preserve legitimate original references.
5. Compare ordered lines including policy, ordinal, account, currency,
   native/book/economic amounts, resolved quote and statement reference.
   Skip identical downstream valuation writes, not their evaluation.
   Recheck the receipt and revision under the organisation write lock.
   Publish versions, valuations, positions, changed IDs, checkpoints,
   revision, audit and receipt atomically. A concurrent writer wins or
   loses as a whole; never splice two revisions together.

### Two deliberately narrow shortcuts

- **Reclassification:** only principal category changes on collections,
  expenses or their linked customer/provider refunds. Keep all other facts
  and fees identical. If a fee shares the old principal category, the
  target is archived or the edit is economic, use full replay. Otherwise
  copy original prices and policy, changing only the principal account.
- **Opening basis:** one opening with identical kind, wallet, amount and
  instant but revised basis can stop at exact native **and** book zero
  before any transfer/exchange. Scan old lines in blocks of 64 within the
  ceiling, verify the revised position also reaches zero and leave later
  refills untouched. Sequence still matters for same-instant refills.
  A quantity change, nonzero residual or earlier connection invalidates
  the shortcut. Never use an approximate epsilon with money.

## Durable jobs

Source: [ReportJobRunner](../api/Api/Reporting/ReportJobRunner.cs),
[CloudReportQueue](../api/Api/Reporting/CloudReportQueue.cs),
[report persistence](../api/Api/Data/PostgresReportJobRepository.cs),
[correction persistence](../api/Api/Data/PostgresCorrectionJobRepository.cs),
[CorrectionWorker](../api/Api/Ledger/CorrectionWorker.cs).
Tests: [ReportJobTests](../api/Api.Tests/Reporting/ReportJobTests.cs),
[ValuationPublicationTests](../api/Api.Tests/Ledger/ValuationPublicationTests.cs).

`ReportJobs__Enabled` enables delivery; corrections, historical inserts and
rate previews also require `ReportJobs__CorrectionsEnabled`. Without the
required worker, a new submission can return `503 jobs_unavailable`.
Do not treat that as a lost receipt. No broker is provisioned by enabling
these flags. See [operator configuration](../api/README.md#optional-asynchronous-daily-publication).

### Find and resume a job

Prefix public routes below with `/v1/organisations/{organisationId}` using
the **Alizep UUID**, not the Clerk ID. A resume is an authenticated Clerk
Admin POST with an `Idempotency-Key` header and **no request body**. Use
the job ID, not a journal, group, command or report publication ID. A 202
returns the receipt; follow `Location` for status. Never call an internal
task handler as a manual substitute.

| Job | Read progress | Resume |
| --- | --- | --- |
| Daily publication | `GET /reports/jobs/{id}` or `GET /reports/jobs?date=YYYY-MM-DD` | `POST /reports/jobs/{id}/resume` for a failed day |
| Month request | `GET /reports/jobs/month?month=YYYY-MM&revision=R` | Resume individual failed day IDs, not the month request |
| Correction, historical group or append | `GET /correction-jobs/{id}` | `POST /correction-jobs/{id}/resume` only for `delivery_exhausted` on the current revision |
| Rate preview | `GET /rates/preview-jobs/{id}` | Same correction resume POST, initiating Admin only; follow the private status location |

### Delivery and recovery

```text
accepted -> queued -> running -> queued (next chunk)
                         |----> completed (publication)
                         |----> preview (rate only) -> explicit confirm -> completed
                         |----> failed (inspect reason)
queued/expired claim -> delivery_exhausted -> authorised resume -> queued
```

1. **Accept:** store job and next due time in the same transaction as the
   receipt. This row is the outbox. A 202 means accepted, not published.
   Attempt dispatch only after commit. The task carries a delivery reference,
   not authoritative amounts. Its name uses the SHA-256 hex digest of the
   serialised delivery; `AlreadyExists` is accepted. Database checks still
   protect against duplicate effects.
2. **Reserve:** atomically increment dispatch generation and set the next
   due time five minutes ahead. The enqueue budget is five seconds. Failed
   enqueues count against the attempt budget. Queue delay alone does not.
3. **Claim:** require queued state, matching organisation, job and chunk,
   a dispatch no newer than the stored generation, and fewer than eight
   attempts. A delayed delivery for the current chunk can still work.
   Increment generation and attempts and grant a three-minute execution
   lease. Use the **claimed** generation for apply, not the message's.
4. **Compute and apply:** do bounded work outside the publication lock,
   then take the organisation lock and lock the job row. Require running
   state, exact chunk and claimed generation and an unexpired lease.
   Discard lost claims. Recheck organisation activity. Successful progress
   commits outputs and cursor together, increments chunk and resets attempts.
   Publish on completion or dispatch the next chunk after commit.
5. **Recover:** Scheduler calls `/internal/reports/recover` every minute
   when configured. Scan at most 10 due correction jobs and 20 due report
   jobs per pass. Reclaim expired work. Exhaustion after eight attempts is
   visible, not an endless spinner. Keep the resume key while outcome is
   unknown; retire it on a valid receipt or observed progress. A later
   exhaustion needs a new command. Stale corrections require new review.
6. **Authenticate:** `/internal/reports/process` and recovery require
   separate Google OIDC identities, verified email and exact service
   audience. Neither Clerk, API keys nor queue headers substitute for it.
   The process handler cancels at 90 seconds, below the 120-second task
   deadline and 180-second lease. Keep dispatch concurrency below available
   database capacity. Do not acknowledge unfinished in-memory work.

### What each worker commits

**Correction family.** Queue original requests at `/correction-jobs`,
`/correction-jobs/groups` or `/correction-jobs/groups/{id}/journals`.
Preparation still validates linked corrections; queuing is not an unlimited
escape from all validation bounds. Store progress with versions, original
account permissions, sequence map, wallet set, changed IDs, balances and
cursor. New group/journal identities remain private. Provider IDs are checked
against published data, not reserved globally by a pending receipt.

Large seed charts checkpoint opening positions in batches of 32 without
advancing the event cursor. Merge existing and proposed events, excluding
superseded versions. Look ahead one beyond 128; process at most 128 in
`(EffectiveAt, Sequence)` order. Stop the page at the first newly connected
wallet. Initialise its position immediately before that edge, including
earlier same-instant sequences, and requery the expanded wallet set before
continuing. Otherwise a destination expense can be skipped. Persist the
last processed tuple, not the end of the fetched page.

Initial prices for new versions stay in progress until final publication.
Changed downstream prices stage privately by batch. A newer ledger head
invalidates a correction at calculation or apply. Under the final write
transaction persist new identities, versions, initial valuations, wallet
positions, checkpoints, `journals.replayed` revision and audit. Save private
rows before sealing the batch **within that transaction**. The batch marker
exposes staged entries together at `source + 1`. Ready previews stop short
of this step. Recovery retires stale/disabled previews and exhausted jobs
and removes abandoned private valuations in batches of at most 128 with
their entries. Never clean a published batch.

**Daily reports.** Unlike a correction, a report may finish against an
older pinned source after the head advances. Check chunk book balance and
add private per-account subtotals. On the final page create a publication
with the job ID and mark completed. Readers use job subtotals only for
that completed self-publication; direct publications use daily rows. If
another publisher already won for the same day and revision, attach to its
publication instead and prune redundant subtotals in batches of 512.
Never copy every account under the publication lock.

## Statements and valuation

Source: [PostgresStatementRepository](../api/Api/Data/PostgresStatementRepository.cs),
[StatementEndpoints](../api/Api/Reporting/StatementEndpoints.cs),
[WalletOverviewEndpoint](../api/Api/Reporting/WalletOverviewEndpoint.cs).

**Checkpoint selection.** When recording a revision with an effective
boundary, capture the final position of each modified wallet with a last
activity instant, not every intermediate leg. A checkpoint stores native,
book, `Through` and revision. For wallet W at revision R:

```text
eligible = checkpoint.revision <= R and Through before the read boundary
invalidate if any revision k has:
  checkpoint.revision < k <= R
  and W in k.ChangedIds and k.EffectiveFrom <= Through
choose latest eligible, non-invalidated (Through, revision)
position = checkpoint (or zero) + visible movements strictly after Through
```

Use a checkpoint strictly before the start for a statement or sequence-aware
replay. For an inclusive valuation at an instant, `Through <= instant` is
allowed. An invalidation at R12 must not invalidate a checkpoint for an R11
read. Changing `ChangedIds` or `EffectiveFrom` can silently break history
even when current balances look right. Test with and without checkpoints.

**Statement.** `GET /accounts/{id}/statement` takes `[from, until)` with
explicit offsets. Groups are not posting accounts. Opening includes all
eligible movements before `from`; closing includes all before `until`.
Running native and book balances use window sums in `(EffectiveAt, Sequence,
Ordinal)` order over the full range **before** slicing the requested page.
The `after` cursor encodes journal ID and ordinal, not a row count. Validate
it against the selected account/range and preserve the first page's revision.
The page limit is 1–100. A later posting must not change totals halfway through.

**Historical valuation.** Resolve the signed wallet position at a non-future
instant (inclusive) and the schedule at that same revision and time. Use
one for base currency. Market value is `sign(N) * convert(abs(N), quote)`;
unrealised FX is `market - book`. A nonzero position without an applicable
rate returns `missing_rate`. A zero position values at zero without a quote.
Example: 456 NGN carried at 228 XAF, quoted at 0.6, is worth 273.60 XAF;
the **45.60 XAF unrealised gain is not a journal**. Negative positions
retain their sign. Valuation reads never change the ledger.

**Current overview.** Page active wallets in batches of 512 at one snapshot
and clock instant. Resolve a quote per currency, round each wallet before
aggregation and group native quantities by currency. Keep book totals even
if a nonzero wallet has no quote. Its currency and overall market/FX totals
become null, not zero or a misleading partial sum. Do not net opposite
quantities before checking missing rates.

## Published reports

Source: [DailyMovementEndpoints](../api/Api/Reporting/DailyMovementEndpoints.cs),
[PostgresDailyMovementRepository](../api/Api/Data/PostgresDailyMovementRepository.cs),
[ReportJobEndpoints](../api/Api/Reporting/ReportJobEndpoints.cs).
Tests: [DailyMovementTests](../api/Api.Tests/Reporting/DailyMovementTests.cs).

1. Accept a **completed** calendar day in the organisation's IANA time zone.
   Do not assume a fixed 24-hour UTC interval. At the pinned revision,
   read active candidates from UTC midnight `day - 1` through, but not
   including, UTC midnight `day + 2`. Convert each instant with the same
   `TimeZoneInfo` rules used to check completion and keep the target date.
2. Read at most 512 candidates in `(EffectiveAt, JournalId)` order. Advance
   by the last **candidate**, even when the local-day filter yields no
   lines. A full page can require one more empty read. This aggregation
   cursor is different from the order-sensitive sequence used for replay.
3. Resolve the active published valuation per version. For each account
   and currency accumulate four nonnegative totals. For both native and
   book, `debit += max(value,0)` and `credit += max(-value,0)`. Net is
   debit minus credit. Sum movements, not closing balances. A completed
   day with no activity still needs its own publication for month coverage.
4. Direct publication prepares rows outside the write lock and checks
   the source before publishing. A second distinct request for an already
   published date/source conflicts. The async variant uses the private
   subtotal protocol above. Both expose an immutable publication ID, source
   revision and its recorded time, publication time, time zone and base
   currency. The response can also show a newer current ledger revision.
5. Fetch the latest available date publication at or below the revision
   ceiling, or a specific eligible publication. For additional pages send
   the original `publicationId` or exact source revision and `after`.
   Use first-page `operating` totals for the **entire** publication.
   Do not reconstruct profit from only the accounts rendered on screen.

```text
bookNet    = bookDebit - bookCredit
income     = -sum(bookNet for non-FX income accounts)
expenses   =  sum(bookNet for non-FX expense accounts)
profit     = income - expenses
realisedFx = -sum(bookNet for realisedFxGain and realisedFxLoss)
```

Classification uses the account's classification and system role, not its
display name. Changing those semantics would require a historical reporting
decision. Liability, equity and wallet flows are not revenue. The FX bucket
is separate from operating profit; do not add unrealised market differences.

**All time.** Use the same book-net classification over active journals and
their latest published valuations at one revision. Do not sum published
days: missing days, overlapping revisions and today's postings would distort
the result. Keep archived posting accounts in history. At the reference sale
revision the result is 68 XAF. After voiding the 7,000 expense and its 70
fee, current profit is 7,138 XAF, while the earlier pin still returns 68.

**Months.** Group daily publications by source revision and require exactly
the calendar day count, relying on unique organisation/date/revision.
Choose the highest complete revision, or an explicitly requested exact one.
Reject inconsistent time zones/base currencies. Sum the included days and
return the daily series. If all 31 days exist at R20 but only 30 at R21,
default reads still show R20; an explicit R21 read is incomplete, not a mix.

`POST /reports/jobs/month` pins one current revision, checks existing
publications and jobs, and creates only missing days in one transaction.
Dispatch one immediately; recovery dispatches the remainder. A failed job
is already covered for scheduling, not a publication. Inspect failed days
and use the resume route. Keep the status pin per selected month, distinct
from the revision of the last complete month being displayed.

## Offline migration evidence

These are independent checks, **not a general importer**. Run on synthetic
data or authorised isolated copies. Use the exact formats, commands and exit
codes in [the evidence guide](../scripts/migration/README.md). Never commit
real exports. Source coverage, native movement, carrying value and correct
business classification are different assertions.

| Tool | Algorithm and failure meaning |
| --- | --- |
| [source-coverage.mjs](../scripts/migration/source-coverage.mjs) | Stream a strictly increasing lower-case ObjectId inventory with two separate rehearsal result streams in lockstep. Match source organisation, snapshot, collection, target organisation, IDs, counts and disposition details. Mapped rows need the same target, non-posting/exception rows the same reason. Reject missing, extra, duplicated or changed rows. Stable exceptions still require review. |
| [legacy-sale.mjs](../scripts/migration/legacy-sale.mjs) | Validate one explicitly approved, single-instant eight-row FCFA group. Match the parent deposit and withdrawal as grouping markers, gross = net collection + processor fee, and distinct principal withdrawals against cost and fulfilment fee deposits. Produce collection and expense facts with stable source IDs and posted fees, not percentage estimates. Quarantine the whole group on ambiguity. Never post automatically. |
| [native-reconciliation.mjs](../scripts/migration/native-reconciliation.mjs) | Enforce one-to-one scope, source counts, unique IDs, currency and `in_cents`, nonnegative Int32 hundredths and known directions. Assign each record to its first strictly later cutoff. Prefix-sum deposits and withdrawals in `BigInt`; compare both and their difference with exact two-place target strings. Report target minus source in hundredths. Equal balance alone can hide missing offsetting movements. |
| [target-wallets.sql](../scripts/migration/target-wallets.sql) | On a read-only snapshot, bind `alizep.scope` transaction-locally. Join scoped wallets and valid revision pins to active published entries. Cross with exclusive cutoffs, including inactive totals of zero. Do not rely on current balances, reports or checkpoints. Missing scope evidence must not be treated as a zero balance. |
| [target-checkpoints.sql](../scripts/migration/target-checkpoints.sql) | For each stored checkpoint up to the pin, recompute native and book at its **own** revision. Derive last activity independently from active source/destination facts, including zero-net collections. Compare all three values. Investigate `invalid_scope`, `mismatch`, missing/duplicate evidence and unexplained `no_checkpoint`. Verify completeness with a separate inventory. |
| [checkpoint-coverage.mjs](../scripts/migration/checkpoint-coverage.mjs) | Stream independent ordered expectations and the UTC checkpoint export together. Match organisation, wallet, revision pin and checkpoint revision, comparing full decimal and timestamp strings. Require an explicit reason for each expected absence. A missing intermediate checkpoint must fail even if the final balance agrees. |

The [sale fixture](../scripts/migration/fixtures/sale.json) connects the
converter tests to disposable PostgreSQL posting and daily profit checks.
It does not prove real mappings, ownership, rate history or acquisition
basis. Do not invent missing rates or reconstruct deleted history without
evidence. See the [release gates](cutover.md) for write freeze, isolation,
consumer readiness and rollback decisions.

## Debugging by symptom

| Symptom | First distinction to check |
| --- | --- |
| Correct current balance, wrong historical value | Compare the version and published valuation at the same revision, then checkpoint invalidation and inclusive versus exclusive time boundaries. |
| Refund rejected after an edit | Check active source and sibling links, original currency, principal versus fee index, cumulative amounts and same-instant sequence. |
| User retries but sees a previous result | Inspect the caller, operation, fingerprint and receipt. A repeated accepted command intentionally returns its saved response. Use the job GET for current status. |
| Job accepted but no visible change | Distinguish queue delay, running lease, exhaustion, stale revision, unconfirmed preview and completed publication. Check the scheduler and exact task identity before touching any data. |
| A later month looks older than expected | Check coverage at a single revision including zero-activity days, then compare the status pin with the displayed complete publication. |
| Profit differs from cash | Separate liability/equity flows, fees, carried book, realised FX and non-posting market valuation. Reproduce the sale and pool examples before changing signs. |
