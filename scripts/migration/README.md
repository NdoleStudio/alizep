# Offline migration evidence

## Review a single FCFA sale

`node scripts\migration\legacy-sale.mjs mapping.json group.jsonl` accepts a
reviewed mapping and one complete, single-instant group from the same source
backup. It writes a **proposal only** to stdout. Keep this output private:
it includes account IDs and statement references. It never posts to an API.
Exit `2` means quarantine the entire original group with the exception code
from stderr. There is no partial proposal.

The supported shape is deliberately narrow. Verify it against each source
group rather than assuming every sale has this representation. `mapping.json`
must contain `approvedParentId` (the specific parent's lower-case ObjectId),
`organisation_id`, `organisationId` (target UUID), `baseCurrency: "XAF"`,
and two objects containing distinct account identifiers:

| `roles` key (legacy account ID) | Required posted records | `targets` key (target UUID) |
| --- | --- | --- |
| `marker` | Parent deposit and matching withdrawal; grouping only | `revenue` for gross sales income |
| `collected` | Net collection deposit | `collections` wallet |
| `processorFee` | Processor expense deposit | `processorFee` category |
| `principal` | Two withdrawals matching cost and fulfilment fee separately | `provider` wallet |
| `cost` | Cost deposit | `cost` category |
| `fulfilmentFee` | Fulfilment expense deposit | `fulfilmentFee` category |

Use the relaxed source format below, including `parent_id` and `reference`.
The net deposit plus posted processor fee must equal the gross marker.
Ambiguous equal withdrawals, mismatched timestamps, missing references,
other currencies or extra records require separate review. Keep the original
records: `grouping` lists both non-posting markers and `posting` lists the
net, processor, principal, cost, provider-fee and fulfilment record IDs in
that order. `body` is the proposed two-journal group with stable external
IDs, not evidence of accepted writes. Verify target ownership, roles, rates
and balances independently. The synthetic example is not a real rehearsal.

The [synthetic sale fixture](fixtures/sale.json) is shared by the converter
test and the PostgreSQL posting test. The latter substitutes only the six
disposable account IDs, retries the command, checks duplicate external IDs
and verifies the published movements and operating profit. Run both from the
repository root with the pinned toolchains and Docker:

```powershell
node --test scripts\migration\legacy-sale.test.mjs
dotnet test --project api\Api.Tests\Api.Tests.csproj -c Release --no-restore -- --filter-method '*Offline_sale_proposal*'
```

## Source coverage across rehearsals

Run this for each organisation and each supported collection (`transactions`,
`accounts`, `currency_pairs`, `account_statements`). Use an independent count
and a complete source inventory from the same frozen backup. Check every
organisation, including any with zero rows. Identity mappings require separate
Clerk ownership review.

```powershell
node scripts\migration\source-coverage.mjs C:\rehearsal\inventory.json C:\rehearsal\source.jsonl C:\rehearsal\first.jsonl C:\rehearsal\repeat.jsonl
```

Example `inventory.json`:

```json
{"snapshot":"rehearsal-1","collection":"transactions","organisation_id":"legacy-org","organisationId":"organisation","count":1}
```

Sort all three JSONL files by the lowercase source ObjectId in ascending
order. Source rows require `_id: {"$oid":"..."}` and `organisation_id`.
Each independently generated rehearsal result needs exactly one disposition
per source row, with the same snapshot, collection and target organisation:

```json
{"snapshot":"rehearsal-1","collection":"transactions","sourceId":"000000000000000000000001","organisationId":"organisation","disposition":"mapped","targetId":"journal-1"}
```

Use `mapped` with a stable target identifier, or `non-posting` or `exception`
with a nonempty `reason` instead. Preserve the full mapping evidence separately.
The command streams the three files in lockstep and prints only counts. Exit
`0` means stable coverage, `1` means explicit exceptions remain, and `2` means
invalid or inconsistent evidence. Both nonzero outcomes block acceptance.
The check cannot establish independent provenance, verify that mapped targets
exist or confirm accounting correctness. Never treat two copies of a run as
two rehearsals.

## Native-wallet reconciliation

This read-only check compares **already mapped money wallets**, not category
or grouping records. It does not import, infer mappings, call either API or
approve a cutover. Use independent exports from a single consistent rehearsal
and keep all input and output files outside the checkout and CI logs.

```powershell
node scripts\migration\native-reconciliation.mjs C:\rehearsal\scope.json C:\rehearsal\source.jsonl C:\rehearsal\target.jsonl
```

`scope.json` contains approved one-to-one organisation and wallet mappings,
independent source inventory counts per wallet and ascending exclusive UTC
cutoffs. Include the final freeze boundary as the last cutoff. Example:

```json
{
  "wallets": [{
    "organisation_id": "legacy-org", "account_id": "cash", "symbol": "FCFA",
    "organisationId": "organisation", "walletId": "bank", "sourceCount": 1, "revision": "42"
  }],
  "cutoffs": ["2026-10-02T00:00:00.000Z"]
}
```

`source.jsonl` contains every transaction for those wallets from inception
up to (not including) the final cutoff, one relaxed MongoDB Extended JSON
document per line. The example follows the [legacy entity definitions](https://github.com/NdoleStudio/alizep-legacy/tree/293e6f216dbdc7735235b87bbd7c2d131ecbd123/AlizepApi/Entities).

```json
{"_id":{"$oid":"000000000000000000000001"},"organisation_id":"legacy-org","account_id":"cash","direction":"Deposit","amount":721001,"currency":{"symbol":"FCFA","in_cents":true},"timestamp":{"$date":"2026-10-01T12:00:00Z"}}
```

Only `Deposit` and `Withdrawal` with nonnegative Int32 hundredths are
supported. `FCFA` maps to `XAF`; `NGN`, `USD` and `EUR` keep their symbols.
No exchange rate or percentage is inferred. UTC instants use whole seconds
or three fractional digits. The reader retains source IDs for duplicate checks;
partition large rehearsals by wallet and separately verify full scope coverage.

`target.jsonl` requires one row per wallet per cutoff, including inactive
wallets. Use independent cumulative native debits (deposits), credits
(withdrawals) and closing balance from the same target ledger revision. Use
the exact cutoff strings from the scope and two-place decimal strings. Pin
the same revision string for all wallets and evidence in each organisation:

```json
{"organisationId":"organisation","walletId":"bank","currency":"XAF","revision":"42","until":"2026-10-02T00:00:00.000Z","deposits":"7210.01","withdrawals":"0.00","balance":"7210.01"}
```

To generate target evidence on an authorised **isolated rehearsal copy**, use
a read-only PostgreSQL connection and actual target UUIDs (the labels above
are placeholders). In one `REPEATABLE READ, READ ONLY` transaction:

1. Bind the scope JSON as a text parameter to
   `SELECT set_config('alizep.scope', $1, true)`. Do not interpolate file contents
   into SQL. Discard that statement's result.
2. Execute [target-wallets.sql](target-wallets.sql) on the same connection.
   Write the single text column verbatim, one UTF-8 JSON object per line,
   without headers, CSV quoting or query diagnostics. Roll back the read-only
   transaction when complete.
3. Feed the output and the **unchanged** scope to the comparison command.
   Unknown accounts, wrong organisations and missing revisions yield missing
   evidence, not zero balances. Do not accept an export based on row count alone.

The query requires the `ValuationPublication` schema migration. It reads
published journal versions and the `PublishedValuations` view, including wallets
with no activity. It does not rely on the current balance, checkpoints or
report aggregates. A void or replacement after the requested revision does
not alter the selected history.

Exit `0` means these native checks match, `1` reports differences as target
minus source in hundredths, and `2` indicates incomplete or invalid input.
Stop on either nonzero result. Keep exceptions for investigation; do not
edit evidence to force a match. Independent source coverage, journal integrity,
book values, FX, permissions and recovery rehearsals remain separate gates.

### Checkpoint evidence

In the same authorised read-only snapshot with `alizep.scope` bound, run
[target-checkpoints.sql](target-checkpoints.sql) separately from the native
export. Save its JSON lines as a separate artifact. For each scoped wallet,
the query checks every stored checkpoint through the pinned revision, not
just those near the native cutoffs. It independently sums active published
entries and finds the last activity from source and destination wallet facts
at **each checkpoint's own revision**. This includes collections consumed by
fees even when there is no wallet entry. Later corrections and voids must not
change earlier evidence.

Compare the returned wallet IDs and checkpoint revisions with the rehearsal
inventory. Require `match` for each expected checkpoint. Stop on `mismatch`,
`invalid_scope`, missing rows or unexpected duplicates. `no_checkpoint`
requires an explanation, such as a wallet with no activity. This comparison
cannot detect an omitted intermediate checkpoint without an independent
inventory, or prove the underlying postings were valued correctly. Partition
large runs by wallet: the query reads historical entries for each checkpoint.

Set `SET LOCAL TIME ZONE 'UTC';` in the export transaction before running
`target-checkpoints.sql`. Check the resulting JSON lines against an independent
inventory of expected checkpoints from the reviewed rehearsal records:

```powershell
node scripts\migration\checkpoint-coverage.mjs C:\rehearsal\expected.jsonl C:\rehearsal\checkpoints.jsonl
```

Use only the following fields in the inventory, with lowercase UUIDs and
positive decimal revision strings. Sort by organisation UUID, wallet UUID,
then numeric checkpoint revision. Use one pin per organisation. For a wallet
expected to have no checkpoint, use a single null checkpoint revision with
an explicit reviewed reason instead of checkpoint rows.

```jsonl
{"organisationId":"11111111-1111-4111-8111-111111111111","walletId":"22222222-2222-4222-8222-222222222222","revision":"12","checkpointRevision":"9"}
{"organisationId":"11111111-1111-4111-8111-111111111111","walletId":"33333333-3333-4333-8333-333333333333","revision":"12","checkpointRevision":null,"reason":"Wallet created without activity"}
```

Exit `0` prints checkpoint and explained-absence counts. Exit `2` blocks
acceptance on empty, invalid, missing, extra, unordered or mismatched evidence.
Never derive the inventory from the checkpoint export itself: the comparison
cannot detect an omission shared by both files or approve an explanation.
