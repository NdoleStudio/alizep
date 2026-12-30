import assert from "node:assert/strict";
import test from "node:test";
import { spawnSync } from "node:child_process";
import { mkdtempSync, writeFileSync, unlinkSync, rmdirSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { reconcile } from "./native-reconciliation.mjs";

const wallet = {
  organisation_id: "legacy",
  account_id: "cash",
  symbol: "FCFA",
  organisationId: "organisation",
  walletId: "bank",
  sourceCount: 2,
  revision: "42",
};
const cutoffs = ["2026-10-02T00:00:00.000Z", "2026-10-03T00:00:00.000Z"];
const source = [
  {
    _id: { $oid: "000000000000000000000001" },
    organisation_id: "legacy",
    account_id: "cash",
    currency: { symbol: "FCFA", in_cents: true },
    timestamp: { $date: "2026-10-01T12:00:00.000Z" },
    direction: "Deposit",
    amount: 721001,
  },
];
source.push({
  ...source[0],
  _id: { $oid: "000000000000000000000002" },
  timestamp: { $date: cutoffs[0] },
  direction: "Withdrawal",
  amount: 7200,
});
const target = cutoffs.map((until, i) => ({
  organisationId: "organisation",
  walletId: "bank",
  currency: "XAF",
  revision: "42",
  until,
  deposits: "7210.01",
  withdrawals: i ? "72.00" : "0.00",
  balance: i ? "7138.01" : "7210.01",
}));

test("decodes FCFA hundredths at exclusive cutoffs independent of source order", async () => {
  assert.deepEqual(
    await reconcile([wallet], cutoffs, source.toReversed(), target),
    [],
  );
});

test("equal net balances cannot conceal offsetting movement errors", async () => {
  const changed = { ...target[1], deposits: "7211.01", withdrawals: "73.00" };
  const differences = await reconcile([wallet], cutoffs, source, [
    target[0],
    changed,
  ]);
  assert.deepEqual(
    differences.map((x) => x.field),
    ["deposits", "withdrawals"],
  );
});

test("fails closed on duplicates, missing evidence, mixed tenants or ambiguous amounts", async () => {
  const run = (rows, evidence = target) =>
    reconcile([wallet], cutoffs, rows, evidence);
  await assert.rejects(run([...source, source[0]]), /duplicate/i);
  await assert.rejects(run(source.slice(1)), /count mismatch/i);
  await assert.rejects(run(source, target.slice(1)), /missing/i);
  await assert.rejects(run(source, [...target, target[1]]), /duplicate/i);
  await assert.rejects(
    run(source, [target[0], { ...target[1], revision: "43" }]),
    /revision/i,
  );
  for (const [patch, error] of [
    [{ organisation_id: "other" }, /unmapped source account/i],
    [{ amount: 0.5 }, /invalid source amount/i],
    [{ amount: -10 }, /invalid source amount/i],
    [{ currency: { symbol: "FCFA", in_cents: false } }, /currency or scale/i],
    [{ direction: "Unknown" }, /unknown direction/i],
  ])
    await assert.rejects(run([{ ...source[0], ...patch }, source[1]]), error);
  await assert.rejects(
    run(source, [{ ...target[0], balance: 7210.01 }, target[1]]),
  );
  await assert.rejects(
    reconcile(
      [wallet, { ...wallet, account_id: "other" }],
      cutoffs,
      source,
      target,
    ),
    /duplicate/i,
  );
  await assert.rejects(
    reconcile(
      [wallet, { ...wallet, account_id: "other", organisationId: "other" }],
      cutoffs,
      source,
      target,
    ),
    /conflicting/i,
  );
});

test("offline command distinguishes matches, mismatches and incomplete input", (t) => {
  const dir = mkdtempSync(join(tmpdir(), "alizep-native-"));
  const files = ["scope.json", "source.jsonl", "target.jsonl"].map((name) =>
    join(dir, name),
  );
  t.after(() => {
    for (const file of files) unlinkSync(file);
    rmdirSync(dir);
  });
  writeFileSync(files[0], JSON.stringify({ wallets: [wallet], cutoffs }));
  const lines = (rows) => rows.map((row) => JSON.stringify(row)).join("\n");
  writeFileSync(files[1], lines(source));
  const run = (rows) => {
    writeFileSync(files[2], lines(rows));
    return spawnSync(
      process.execPath,
      [
        fileURLToPath(new URL("./native-reconciliation.mjs", import.meta.url)),
        ...files,
      ],
      { encoding: "utf8" },
    );
  };
  assert.equal(run(target).status, 0);
  const mismatch = run([target[0], { ...target[1], balance: "7138.00" }]);
  assert.equal(mismatch.status, 1);
  assert.equal(
    JSON.parse(mismatch.stdout).differences[0].differenceInCents,
    "-1",
  );
  assert.equal(run([]).status, 2);
  writeFileSync(
    files[1],
    lines(source).replace("721001", "721001.000000000001"),
  );
  assert.equal(run(target).status, 2);
});
