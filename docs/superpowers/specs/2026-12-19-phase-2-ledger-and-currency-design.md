# Phase 2: ledger and currency

**Status: approved on 2026-12-19.** This is the focused design for Phase 2 of the
[approved rewrite architecture](2026-10-07-alizep-rewrite-design.md). It is not
an implementation plan or a migration runbook. The first implementation slice
is [Phase 2A: money and wallet positions](../plans/2026-12-19-phase-2a-money-and-positions.md).

## 1. What a caller records

**Recommendation: send economic events and let the API produce the journal.**
For a sale, the caller knows what the customer paid, which wallets moved, the
fees actually charged and the cost of fulfilment. It should not need to know
the wallet's blended carrying rate, how much of a withdrawal is borrowing, or
which side of a journal receives an FX gain.

| Alternative                           | Trade-off                                                                                                                                   |
| ------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------- |
| Economic events compiled into entries | One set of accounting rules for the UI and integrations. Each supported event needs an explicit posting template.                           |
| Client-supplied debit/credit lines    | Flexible, but even a balanced submission can misclassify revenue or assign an incorrect carrying cost.                                      |
| One fixed order endpoint              | Convenient for one integration, but couples unrelated payment and fulfilment timelines and cannot express ordinary wallet activity cleanly. |

Use the first option. A **group** links events without moving money. A
**journal** records one independently effective event. An **entry** is one
account's side of that journal. Allow multiple journals in one atomic command
when all facts are known, or append separately as providers confirm them.
Each journal must balance independently, not just the combined request.

### Reference order in XAF

The group carries the order reference and description. It does not create a
temporary sales deposit, withdrawal or receivable. Provider references stay
on the individual events or statement lines.

| Event      | Entry                        | Debit | Credit |
| ---------- | ---------------------------- | ----: | -----: |
| Collection | MTN Collections              | 7,138 |        |
| Collection | Payment processor fees       |    72 |        |
| Collection | Sales revenue                |       |  7,210 |
| Fulfilment | Cost of goods sold           | 7,000 |        |
| Fulfilment | MTN Disbursements: principal |       |  7,000 |
| Fulfilment | Fulfilment fees              |    70 |        |
| Fulfilment | MTN Disbursements: fee       |       |     70 |

This is **one group, two journals, seven entries**. The collection wallet gains
7,138 and the disbursement wallet loses 7,070. Operating profit is
7,210 - 72 - 7,000 - 70 = **68 XAF**. Preserve the actual fee of 72, not a
percentage inferred from the notes. Principal and fee can share a wallet but
must retain separate statement lines when supplied separately.

## 2. Accounts and persistence

Keep the existing `api\Api` minimal API, `AlizepDbContext`, PostgreSQL and
explicit EF migrations. No separate service, database, or Clerk configuration
change. The local organisation UUID is the ledger boundary. Never use an
unverified organisation ID from an event body.

| Record             | Identity and purpose                                                                                                                                                                                |
| ------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Account            | Stable UUID, organisation, code, name, parent, classification, group/posting kind, currency, role and archived state. Unique code per organisation.                                                 |
| Transaction group  | UUID, organisation, description and searchable reference. Optional integration source plus external ID, unique together per organisation when supplied.                                             |
| Journal            | Stable UUID, organisation, group and immutable ordering sequence. Optional provider event ID unique within its organisation and source.                                                             |
| Journal version    | Journal, version number, publication revision, effective UTC instant, event kind, exact input facts, reason and link to the superseded version. A void has a publication revision but no valuation. |
| Valuation          | A complete balanced interpretation of a journal version at a ledger revision. Includes the calculation policy version. Revaluation does not change the user's original inputs.                      |
| Entry              | Valuation and ordinal, account, debit/credit side, native amount and currency, base amount, economic value, rate provenance, and optional statement reference.                                      |
| Rate point version | Organisation, foreign currency, effective start, publication revision, rate and actor. An append-only retirement references the version and records its retirement revision and actor.              |
| Account position   | Rebuildable current native quantity, book value and last processed ordering key per wallet. A zero balance has zero carrying value.                                                                 |
| Ledger revision    | Monotonic per-organisation publication number, recorded UTC time, actor, operation, earliest affected ordering key and changed event/account IDs. Also the durable change record for Phase 3.       |
| Command receipt    | Organisation, caller namespace, idempotency key, canonical request fingerprint, actual actor and immutable outcome identifiers. Unique on organisation, namespace and idempotency key.              |

Include the organisation in foreign keys between tenant-owned records, including
parent accounts and correction links. Use restrictive deletion. Reject cycles,
cross-organisation references and duplicate ordinals. Enforce exactly one current
version per journal at a selected revision and one active valuation for that
version unless void. Never edit or delete historical financial facts.

At revision R, select the latest journal version published at or before R,
including voids. For a non-void version, select its latest valuation published
at or before R. Never infer a version's publication from its entries. Rate
points participate only if published by R and not retired by R. A replacement
retires the prior version and publishes its successor at the same revision.
Removing a point without replacement extends the preceding point's interval,
or leaves a gap if no predecessor exists.

### Proposed chart rules

- Separate non-posting groups from posting leaves. Allow several wallets in
  different currencies under one group. Groups never receive duplicate entries.
- Use explicit asset, liability, equity, income and expense classifications.
  A wallet is a monetary posting account. Its signed position can cross zero
  without changing its identity or creating a second provider account.
- Keep sales, cost of goods, processor fees and fulfilment fees distinct by
  role, not by matching English names. Provision base-currency system leaves for
  opening equity, realised FX gain/loss and rounding. Only the posting engine
  writes those roles. Renaming a label cannot change its role.
- Support the foundation currencies `XAF`, `NGN`, `USD`, `EUR`. Each wallet
  has one immutable currency. Classification leaves use the organisation base
  currency; retain the economic source amount/currency separately on the event.
- Keep the foundation's base currency and reporting timezone fixed. No account
  reparenting or classification changes in Phase 2. Archive rather than delete accounts.
  Return `409 account_in_use` for a wallet with native or book value outstanding,
  a parent with active children or a required system leaf. Do not attach new
  children to archived parents. An Admin can restore an account under an active
  parent. If a historical correction would leave an archived wallet nonzero,
  require restoration first, without publishing a partial correction.
- Block unrelated postings on archived leaves. Allow corrections of their own
  history and explicitly linked refunds or returned fees on the original archived
  classification leaf, limited to the unrefunded amount. The paying or receiving
  wallet must be active. No automatic reclassification of old profit reports.

Index organisation and journal order, group/reference lookup, rate selection
by currency and effective start, and account history by organisation, account,
effective instant, sequence and ordinal. Use an indexed account-to-journal
lookup for replay; do not load every organisation's entries to locate affected
accounts.

## 3. Money and rate selection

**Proposed precision:** accept decimal strings with up to two fractional digits
for all four currencies, including XAF. This preserves legacy hundredths even
when a provider displays whole francs. Decode a legacy integer `721000` as
`7210.00` XAF only in the future importer. The new API accepts major units,
never an implicit cents flag.

Persist money as `numeric(22,2)` and scheduled/override rates as positive
`numeric(24,12)`. Reject over-precision, exponents, non-finite values and
out-of-range results before persistence; do not let database coercion change
inputs. Use exact scaled integers or equivalent exact arithmetic for intermediate
products and ratios. Parse the original text directly, never via a binary
floating-point intermediate. Round once at the monetary boundary, midpoint to even.
Never multiply by a rounded display rate. On a final allocation consume the
entire remaining book amount.

Rates mean **base units per one foreign unit**. Base to base is exactly one.
At the journal's effective instant choose the most recent applicable rate point
in the selected schedule revision. Each point covers its start inclusive to the
next start exclusive. Two active points cannot share a start for the same pair.
Do not use a future rate, assume parity, or infer a rate from another organisation.

An explicit deal rate overrides the schedule for that event. For an exchange,
retain both actual quantities and the actual base consideration. If neither
currency is the base, require the base consideration or one explicit base quote
to establish it. Derive the other leg from the same consideration, retaining
the exact ratio rather than recomputing from its displayed decimal. Fees are
separate. A later schedule change cannot replace actual deal terms.

Compute expected base legs before rounding. First reject any economic imbalance.
Only a residual demonstrably caused by rounding otherwise equal exact totals
may produce a rounding entry, with its calculation recorded. Do not use FX or
rounding as a general balancing account.

## 4. Posting templates and blended valuation

For this section positive signed base amounts are debits and negative amounts
are credits. For a wallet line let `q` be signed native balance, `b` signed book
value, `d` signed native movement and `e` signed transaction-date base value.
Positive balances are owned funds; negative balances are debt. No credit limit
or insufficient-funds rejection applies.

1. If the position is empty or the movement increases the existing position's
   magnitude in the same direction, add `d` and `e` to the position.
2. Otherwise close `min(abs(q), abs(d))` units at their proportion of `abs(b)`.
   A partial close reduces the magnitude of the book value by
   `round(abs(b) * closed / abs(q))` using midpoint-to-even rounding. A full
   close consumes `abs(b)` exactly. Never divide by a zero quantity.
3. If a movement valued at one rate crosses zero, allocate its economic amount
   proportionally to the closing portion. Assign the remaining exact monetary
   difference to the opening portion. Start the opposite pool with that portion
   only. Do not average debt and assets together.
4. Post the wallet's signed book change `deltaB = newBook - b`. The signed
   realised FX entry is `e - deltaB`: positive is a loss, negative is a gain.
   Omit zero FX lines. A nonzero native movement whose book value rounds to zero
   still needs its native entry. A split keeps a common source-line reference for provider
   reconciliation. A base-currency wallet always has `b = q`.

Order wallet lines within an event by their explicit stable ordinal, including
principal before fee in the reference order. Grouping or display sorting must
not reorder the calculation.

| Event                           | Economic posting before carrying-value adjustments                                                                                                                                                                                                                              |
| ------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Opening balance                 | Debit wallet and credit opening equity for funds; reverse for debt. One opening per wallet, preceding its other activity. Require an explicit opening book value for foreign money. Never infer revenue.                                                                        |
| Funding                         | Credit the source wallet or a named capital/liability account and debit the destination wallet. Use actual exchanged quantities for cross-currency funding. Do not reuse the opening balance event for subsequent top-ups.                                                      |
| Collection                      | Debit the net wallet increase and actual processor fees; credit gross income. Net plus deductions must match the gross amount in the source currency.                                                                                                                           |
| Fulfilment or expense           | Debit cost/expense categories and any separate fees; credit the wallet deductions. Preserve each statement reference.                                                                                                                                                           |
| Same-currency internal transfer | Move the same native quantity between distinct wallets. Transfer owned funds at source book cost, not a fresh market rate. Value newly borrowed principal at the applicable transaction rate. Apply the destination repayment rule if it was negative. Post fees independently. |
| Currency exchange               | Credit the quantity sold and debit the quantity received using the same base consideration. Account for source carrying cost and any destination debt settlement separately. No sale revenue.                                                                                   |
| Borrowing and repayment         | A wallet moving below zero establishes debt; incoming funds clear debt before increasing owned funds. The opposite side is the actual economic event, not invented income.                                                                                                      |
| Named liability repayment       | Debit the named liability for principal, debit interest and fees separately to expenses, and credit the paying wallet. Do not classify loan principal as an expense or as repayment of a different wallet's overdraft.                                                          |
| Refund                          | A later linked event debits the original income category and credits the paying wallet for a customer refund; a provider refund debits the wallet and credits the original cost category. Use the refund's effective terms. Reverse fees only if actually returned.             |

**Same-currency transfers are not single-rate withdrawals.** The event compiler
must split the source first. Transfer the owned part at its allocated book cost,
then value only the borrowed remainder at the applicable transaction rate.
Apply those two source movements in order, then use their combined economic
value for the receiving wallet's incoming movement (an accounting debit).
For 150 NGN sent from 100 NGN carried at 50 XAF with borrowing at 0.6, the
source closes 100 NGN at 50 XAF and borrows 50 NGN at 30 XAF. The destination
receives 150 NGN valued at 80 XAF. Source FX is zero. Do not prorate the combined
80 XAF back over the two source movements. All legs commit in one journal.

Support partial refunds up to the original refundable native quantity, net of
prior non-void refunds. The original event must precede its refund. A correction
that would orphan a refund or put the total over the revised principal requires
a consistent correction batch, not automatic cancellation of the refund.

### Worked examples for acceptance

**Sale in two currencies.** Start with 656 NGN carried at 328 XAF. Collect
500 XAF and spend 200 NGN at 0.5 XAF/NGN. Debit collections 500, credit revenue
500, debit cost 100, credit provider 100. The provider now has 456 NGN carried
at 228 XAF. Operating profit is 400 XAF. A reporting quote of 0.6 values that
balance at 273.60 XAF without changing the 456 NGN or posting a sale.

**Historical rate correction.** If only the spending rate above is corrected
to 0.6, cost becomes 120 and operating profit becomes 380. The wallet still
loses 100 of book value, so credit 20 to realised FX gain. Profit including
realised FX is 400. If the correction also changes the original funding cost,
replay that funding first; the 20 gain is not an invariant.

**Blended funds.** Fund 1,000 NGN for 500 XAF and 500 NGN for 300 XAF.
Spending 300 NGN at 0.6 removes 160 of book value, leaving 1,200 NGN carried
at 640 XAF. Debit expense 180, credit wallet 160 and realised gain 20.

**Crossing zero twice.** Begin with 100 NGN carried at 50 XAF. Spend 150 NGN
at 0.6: debit expense 90, credit owned funds 50, new borrowing 30 and realised
gain 10. The provider shows -50 NGN, book value -30 XAF. Transfer 56 XAF from
a base wallet to acquire 80 NGN at 0.7. Debit debt repayment 30, new owned
funds 21 and realised loss 5; credit the base wallet 56. The provider now has
30 NGN carried at 21 XAF. Neither operation fabricates a top-up or a sale.

## 5. Write boundary, corrections and replay

Keep the API stateless. Inside `api\Api`, separate account rules, rate selection,
the pure posting calculator, journal persistence and historical replay. The
calculator accepts facts plus prior positions and returns balanced entries
and new positions. Live posting and replay call the same calculator.

### One atomic command

1. Authenticate and authorise against the current organisation with the Phase 1
   policies and `OrganisationAccess`. Resolve any external Clerk checks before
   taking database locks.
2. Begin a PostgreSQL transaction. Use the existing organisation lifecycle lock
   key in transaction scope. Recheck disabled/deleted state and, for a key,
   the bound organisation, scope and revocation after acquiring the lock.
3. Require `Idempotency-Key` on every mutation. Use a Clerk user's stable subject
   as their namespace. All API keys in one organisation share the integration
   namespace: integrations must generate globally unique command UUIDs and retain
   them across retries and key rotations. Authorise the current credential first,
   but never put its key ID in the deduplication identity. Keep the actual key ID
   in audit records. Look up the receipt before checking the expected version.
   The same normalized command returns
   its prior outcome; a different command with the same key is a conflict.
   Fingerprint the operation, target and canonical inputs, not credentials.
4. Validate references, expected versions and exact amounts. Resolve rates,
   apply entries in deterministic order and check each journal's balance.
   Do not permit arbitrary client-supplied book values or system entries.
5. Commit group/event versions, entries, positions, audit, revision, receipt and
   durable change record together. Use a deferred database constraint trigger
   to reject incomplete or unbalanced posted valuations at commit, including
   writes bypassing the HTTP layer. Never publish entries from a failed command.

Initially serialize financial writes **per organisation**, never across the
entire database. This simplifies ordering, idempotency, deletion and rate-change
races. Benchmark a busy organisation before splitting into per-wallet locks.
Do not hold the lock over remote calls, previews or unbounded history scans.

### Historical changes

Use effective UTC time, stable journal sequence and entry ordinal for economic
order. Use publication revision for knowledge order. A replacement retains its
journal sequence, even if the effective time changes. A void omits the original
from corrected history; the previous version stays queryable at its earlier
revision. Do not subtract both a void and a separate compensating entry.

For backdated inserts, replacements or voids, start at the earlier of the old
and new ordering keys and include both old and new accounts. Replay chronologically
from the last valid position before that boundary. Until Phase 3 adds checkpoints,
prepare the opening quantities and book values from indexed sums of earlier
active entries in a revision-pinned snapshot **outside the write lock**. Prepare
the replay in that snapshot. Under the write lock, check the receipt first and
revalidate the source revision before publishing. Reject stale work with
`409 stale_revision`; never rescan the prefix while holding the lock.

Seed directly changed events, refunds requiring validation and affected scheduled
rates. Follow later activity only on foreign wallets whose native or book position
diverges. Recompute **whole journals** in order, including a transfer's destination.
Stop following a wallet when both quantities match the previously published
position at the same ordering boundary, unless another direct change affects it
later. Apply base-currency and classification deltas without scanning unrelated
later events on those accounts. Preserve original valuations and unchanged facts.

Historical rate changes require a preview of the affected interval, journal
count, native and base changes, operating-profit effect and realised FX changes.
Bind confirmation to the proposal, actor, organisation and source revision.
Reject a stale preview and require a new one. A schedule change never rewrites
an explicit quote, though an earlier funding change may still affect its FX.

**Phase boundary:** count every journal evaluated during synchronous replay,
including unchanged results and indirect dependencies. Stop before evaluating
the 1,001st journal without committing any correction or invalidating the
published ledger. Return
`409 replay_requires_background` until Phase 3 provides durable chunk processing
and atomic revision publication. Never return an accepted job ID when there is
no executor. This is an interim engineering limit, not a closed-period rule.
Do not launch the financial cutover with this limitation in place.

## 6. API contract and errors

Use `/v1/organisations/{organisationId}` as the prefix. Keep existing
`ProblemDetails`, exact client generation and credential separation. Requests
contain explicit offset timestamps, positive decimal-string quantities and
typed event details. Reject future-effective journals for this phase rather
than counting them early. Future schedule points are allowed.

| Route relative to organisation                                                 | Access         | Behaviour                                                                                                              |
| ------------------------------------------------------------------------------ | -------------- | ---------------------------------------------------------------------------------------------------------------------- |
| `GET /accounts`, `GET /accounts/{id}`                                          | FinancialRead  | Chart metadata or one account with its current native and book position, revision and currency.                        |
| `POST /accounts`, `POST /accounts/{id}/archive`, `POST /accounts/{id}/restore` | ClerkAdmin     | Create a group/leaf or archive/restore an existing account.                                                            |
| `GET /rates`                                                                   | FinancialRead  | Return the effective schedule and rate-version identifiers.                                                            |
| `POST /rates/preview`, `POST /rates/confirm`                                   | ClerkAdmin     | Preview and confirm a schedule change. A preview does not alter the published schedule or advance the ledger revision. |
| `POST /groups`                                                                 | FinancialWrite | Create a non-financial group with one or more independent events, all or nothing.                                      |
| `POST /groups/{id}/journals`                                                   | FinancialWrite | Append a confirmed event, including a linked refund.                                                                   |
| `GET /groups`, `GET /groups/{id}`, `GET /journals/{id}`                        | FinancialRead  | Find a group by reference, inspect its entries, or read a journal at a specified published revision.                   |
| `POST /corrections`                                                            | FinancialWrite | Replace or void one or more journals with expected versions and an audit reason.                                       |

Reads allow an Admin, Member or `financial:read` key. Financial writes allow
an Admin or `financial:write` key. Write-only credentials receive mutation
receipts, not unrelated ledger contents. Chart and schedule administration
stay Clerk Admin-only. All list routes use bounded cursor pagination, with a
stable sort key and revision. Publish request and response examples in OpenAPI
and regenerate `api\Api\openapi.json` and `web\lib\generated\api.ts` together.

Return 201 for account, group and journal creation, 200 for previews,
confirmations, archives and corrections, and the original success status on
idempotent retries. Use 400 with field errors for
invalid input, 401/403 for authentication/permission failures, and 404 for a
missing or inaccessible resource. Return 409 with a stable code for missing
applicable rates, stale versions, replay limits, duplicate external identifiers
or conflicting idempotency keys. Transient database/directory failures are 503.
Never expose provider payloads, raw credentials or SQL details.

## 7. Acceptance and handoff

- Verify every example against independently calculated expected postings,
  including an exact zero close, repeated partial settlements, fractional XAF,
  a same-currency wallet transfer, a linked partial refund and fee recovery.
- Use real PostgreSQL to prove rollback after a late audit/entry failure,
  rejection of unbalanced direct inserts, tenant-safe composite references,
  one receipt under concurrent retries, no lost wallet updates and a single
  winner for concurrent edits. Exercise deletion and key revocation races,
  including lost-response retries across key rotation without external IDs.
- Read both sides of a void and a rate retirement by revision. Cover a linked
  refund after category archival, a nonzero wallet archive conflict, and
  restoring an archived wallet before applying a balance-changing correction.
- Reconcile a backdated funding correction through a transfer and later spend.
  Compare corrected history with a clean replay and retrieve the original
  version by its previous revision. Test rate boundaries, stale confirmations,
  explicit overrides, and the synchronous limit with no partial changes.
- Verify generated client compatibility, structured errors, scoped access and
  unchanged static export. No live Clerk data or production migrations are
  needed for these tests.
- Measure append latency, lock wait, rows read and replay cost at the approved
  target of 1,000 sales/day per organisation. Include concurrent writers and a
  year of representative history. Appends must use indexed current positions,
  not scan prior journals. Record measurements before choosing partitioning or
  claiming a throughput guarantee.

Phase 3 consumes the revision/change records for daily aggregates, checkpoints,
reports and Cloud Tasks. Phase 4 builds the financial UI. Phase 5 migrates
existing data from the legacy repository and verifies deployment. None of
those phases is authorised by this proposal.
