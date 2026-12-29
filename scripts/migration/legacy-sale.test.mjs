import assert from "node:assert/strict";
import test from "node:test";
import { spawnSync } from "node:child_process";
import {
  mkdtempSync,
  readFileSync,
  writeFileSync,
  unlinkSync,
  rmdirSync,
} from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { proposal } from "./legacy-sale.mjs";

const oid = (n) => n.toString(16).padStart(24, "0");
const uuid = (n) => `00000000-0000-4000-8000-${String(n).padStart(12, "0")}`;
const scope = {
  approvedParentId: oid(1),
  organisation_id: "old",
  organisationId: uuid(1),
  baseCurrency: "XAF",
  roles: {
    marker: "group",
    collected: "cash",
    processorFee: "fees",
    principal: "provider",
    cost: "cost",
    fulfilmentFee: "shipping",
  },
  targets: {
    collections: uuid(2),
    provider: uuid(3),
    revenue: uuid(4),
    processorFee: uuid(5),
    cost: uuid(6),
    fulfilmentFee: uuid(7),
  },
};
const group = [
  ["group", "Deposit", 721000],
  ["group", "Withdrawal", 721000],
  ["cash", "Deposit", 713800],
  ["fees", "Deposit", 7200],
  ["provider", "Withdrawal", 700000],
  ["cost", "Deposit", 700000],
  ["provider", "Withdrawal", 7000],
  ["shipping", "Deposit", 7000],
].map(([account_id, direction, amount], index) => ({
  _id: { $oid: oid(index + 1) },
  parent_id: oid(1),
  organisation_id: "old",
  timestamp: { $date: "2026-10-01T12:00:00Z" },
  currency: { symbol: "FCFA", in_cents: true },
  reference: `line-${index + 1}`,
  account_id,
  direction,
  amount,
  notes: "not used to calculate fees",
}));

test("CLI emits only a proposal or a redacted exception, never both", (t) => {
  const dir = mkdtempSync(join(tmpdir(), "alizep-sale-"));
  const mapping = join(dir, "mapping.json");
  const source = join(dir, "source.jsonl");
  t.after(() => {
    unlinkSync(mapping);
    unlinkSync(source);
    rmdirSync(dir);
  });
  writeFileSync(mapping, JSON.stringify(scope));
  const run = (rows) => {
    writeFileSync(source, rows.map((row) => JSON.stringify(row)).join("\n"));
    return spawnSync(
      process.execPath,
      [
        fileURLToPath(new URL("./legacy-sale.mjs", import.meta.url)),
        mapping,
        source,
      ],
      { encoding: "utf8" },
    );
  };
  const accepted = run(group);
  assert.equal(accepted.status, 0);
  assert.deepEqual(JSON.parse(accepted.stdout), proposal(scope, group));
  const rejected = run(group.with(2, { ...group[2], amount: 1 }));
  assert.equal(rejected.status, 2);
  assert.equal(rejected.stdout, "");
  assert.deepEqual(JSON.parse(rejected.stderr), {
    disposition: "exception",
    reason: "collection_mismatch",
  });
});

test("maps the confirmed sale to two journal requests and preserves all eight source IDs", () => {
  const result = proposal(scope, group);
  const fixture = new URL("./fixtures/sale.json", import.meta.url);
  assert.deepEqual(result.body, JSON.parse(readFileSync(fixture, "utf8")));
  assert.deepEqual(proposal(scope, group.toReversed()), result);
  assert.equal(result.body.externalId, oid(1));
  assert.deepEqual(result.grouping, [oid(1), oid(2)]);
  assert.deepEqual(result.posting, [
    oid(3),
    oid(4),
    oid(5),
    oid(6),
    oid(7),
    oid(8),
  ]);
  const [sale, expense] = result.body.journals;
  assert.equal(sale.kind, "collection");
  assert.equal(sale.amount, "7210.00");
  assert.equal(sale.fees[0].amount, "72.00");
  assert.equal(expense.kind, "expense");
  assert.equal(expense.amount, "7000.00");
  assert.equal(expense.fees[0].amount, "70.00");
  assert.equal(expense.statementReference, "line-5");
  assert.equal(expense.fees[0].statementReference, "line-7");
});

test("does not assume other patterns, repair amounts, or merge different tenants", () => {
  for (const patch of [
    { amount: 713801 },
    { organisation_id: "other" },
    { direction: "Withdrawal" },
    { currency: { symbol: "NGN", in_cents: true } },
    { parent_id: oid(99) },
    { timestamp: { $date: "2026-10-01T13:00:00Z" } },
  ])
    assert.throws(() =>
      proposal(scope, group.with(2, { ...group[2], ...patch })),
    );
  assert.throws(() => proposal(scope, group.slice(1)));
  assert.throws(() => proposal({ ...scope, approvedParentId: oid(99) }, group));
  assert.throws(() => proposal(scope, [...group, group[0]]));
  assert.throws(() =>
    proposal(scope, group.with(7, { ...group[7], _id: group[0]._id })),
  );
  assert.throws(() => proposal(scope, { ...group }));
  assert.throws(() =>
    proposal(scope, group.with(4, { ...group[4], amount: 7000 })),
  );
});
