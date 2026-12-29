# Offline native-wallet reconciliation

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
    "organisationId": "workspace", "walletId": "bank", "sourceCount": 1, "revision": "42"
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
the same revision string for all wallets and evidence in each workspace:

```json
{"organisationId":"workspace","walletId":"bank","currency":"XAF","revision":"42","until":"2026-10-02T00:00:00.000Z","deposits":"7210.01","withdrawals":"0.00","balance":"7210.01"}
```

Exit `0` means these native checks match, `1` reports differences as target
minus source in hundredths, and `2` indicates incomplete or invalid input.
Stop on either nonzero result. Keep exceptions for investigation; do not
edit evidence to force a match. Independent source coverage, journal integrity,
book values, FX, permissions and recovery rehearsals remain separate gates.
