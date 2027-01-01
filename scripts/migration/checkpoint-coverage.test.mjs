import assert from "node:assert/strict";
import test from "node:test";
import { spawnSync } from "node:child_process";
import { mkdtempSync, writeFileSync, unlinkSync, rmdirSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const wallet = {
  organisationId: "11111111-1111-4111-8111-111111111111",
  walletId: "22222222-2222-4222-8222-222222222222",
  revision: "9007199254740993",
};
const inventory = ["9", "10", wallet.revision].map((checkpointRevision) => ({
  ...wallet,
  checkpointRevision,
}));
const evidence = inventory.map((row) => ({
  ...row,
  status: "match",
  storedNative: "-1.00",
  computedNative: "-1.00",
  storedBook: "-0.50",
  computedBook: "-0.50",
  through: "2026-10-01T12:00:00.000001+00:00",
  computedThrough: "2026-10-01T12:00:00.000001+00:00",
}));

test("checkpoint CLI requires complete independent, ordered and matching evidence", (t) => {
  const root = mkdtempSync(join(tmpdir(), "alizep-checkpoints-"));
  const files = ["inventory", "evidence"].map((name) => join(root, name));
  t.after(() => {
    for (const file of files) unlinkSync(file);
    rmdirSync(root);
  });
  function run(expected, actual) {
    for (const [index, rows] of [expected, actual].entries())
      writeFileSync(
        files[index],
        rows.map((row) => JSON.stringify(row)).join("\n"),
      );
    const result = spawnSync(
      process.execPath,
      [
        fileURLToPath(new URL("./checkpoint-coverage.mjs", import.meta.url)),
        ...files,
      ],
      { encoding: "utf8" },
    );
    assert.doesNotMatch(result.stdout + result.stderr, /22222222|-0\.50/);
    return result.status;
  }
  assert.equal(run(inventory, evidence), 0);
  assert.equal(run([], []), 2);
  assert.equal(run(inventory, [evidence[0], evidence[2]]), 2);
  assert.equal(run(inventory, [...evidence, evidence[2]]), 2);
  assert.equal(run(inventory.toReversed(), evidence.toReversed()), 2);
  assert.equal(
    run([inventory[0], inventory[0]], [evidence[0], evidence[0]]),
    2,
  );
  assert.equal(run(evidence, evidence), 2);
  const invalidDate = "2026-02-30T00:00:00+00:00";
  for (const patch of [
    { revision: "9007199254740992" },
    { checkpointRevision: 9 },
    { status: "invalid_scope" },
    { status: "mismatch" },
    { computedBook: "0.50" },
    { computedThrough: "2026-10-01T12:00:00+00:00" },
    { through: invalidDate, computedThrough: invalidDate },
  ])
    assert.equal(run([inventory[0]], [{ ...evidence[0], ...patch }]), 2);
  const empty = { ...wallet, checkpointRevision: null };
  const absent = {
    ...empty,
    status: "no_checkpoint",
    through: null,
    storedNative: null,
    storedBook: null,
    computedNative: "0.00",
    computedBook: "0.00",
    computedThrough: null,
  };
  assert.equal(run([empty], [absent]), 2);
  assert.equal(run([{ ...empty, reason: "No activity" }], [absent]), 0);
  assert.equal(
    run(
      [{ ...empty, reason: "No activity" }, ...inventory],
      [absent, ...evidence],
    ),
    2,
  );
});
