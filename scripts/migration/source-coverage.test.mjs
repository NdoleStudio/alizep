import assert from "node:assert/strict";
import test from "node:test";
import { spawnSync } from "node:child_process";
import { mkdtempSync, writeFileSync, unlinkSync, rmdirSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { coverage } from "./source-coverage.mjs";

const scope = {
  snapshot: "rehearsal-1",
  collection: "transactions",
  organisation_id: "source-org",
  organisationId: "organisation",
  count: 2,
};
const source = [1, 2].map((n) => ({
  _id: { $oid: String(n).padStart(24, "0") },
  organisation_id: scope.organisation_id,
}));
const results = source.map((record, i) => ({
  snapshot: scope.snapshot,
  collection: scope.collection,
  sourceId: record._id.$oid,
  organisationId: scope.organisationId,
  ...(i
    ? { disposition: "non-posting", reason: "Confirmed grouping marker" }
    : { disposition: "mapped", targetId: "journal-1" }),
}));

test("CLI rejects reused evidence and signals quarantined records without printing source data", (t) => {
  const root = mkdtempSync(join(tmpdir(), "alizep-coverage-"));
  const files = [
    "scope.json",
    "source.jsonl",
    "first.jsonl",
    "repeat.jsonl",
  ].map((name) => join(root, name));
  t.after(() => {
    for (const file of files) unlinkSync(file);
    rmdirSync(root);
  });
  const lines = (rows) => rows.map((row) => JSON.stringify(row)).join("\n");
  writeFileSync(files[0], JSON.stringify(scope));
  writeFileSync(files[1], lines(source));
  const run = (repeat = files[3]) =>
    spawnSync(
      process.execPath,
      [
        fileURLToPath(new URL("./source-coverage.mjs", import.meta.url)),
        ...files.slice(0, 3),
        repeat,
      ],
      { encoding: "utf8" },
    );
  for (const file of files.slice(2)) writeFileSync(file, lines(results));
  assert.equal(run().status, 0);
  assert.equal(run(files[2]).status, 2);
  const quarantine = [
    results[0],
    { ...results[1], disposition: "exception", reason: "internal details" },
  ];
  for (const file of files.slice(2)) writeFileSync(file, lines(quarantine));
  const result = run();
  assert.equal(result.status, 1);
  assert.deepEqual(JSON.parse(result.stdout), {
    mapped: 1,
    nonPosting: 0,
    exceptions: 1,
  });
  assert.equal(result.stderr, "");
});

test("requires one stable outcome per source record without retaining the records", async () => {
  const summary = await coverage(scope, source, results, results);
  assert.deepEqual(summary, { mapped: 1, nonPosting: 1, exceptions: 0 });
  const quarantine = [
    results[0],
    { ...results[1], disposition: "exception", reason: "Missing valuation" },
  ];
  assert.equal(
    (await coverage(scope, source, quarantine, quarantine)).exceptions,
    1,
  );
});

test("rejects truncated, duplicated, unexpected or inconsistent mapping evidence", async () => {
  const run = (rows, a, b = a) => coverage(scope, rows, a, b);
  await assert.rejects(run(source, results.slice(1)), /source ID/);
  await assert.rejects(run(source, results, results.slice(0, 1)), /missing/i);
  await assert.rejects(run(source, [...results, results[1]]), /extra/i);
  await assert.rejects(run(source.slice(0, 1), results.slice(0, 1)), /count/i);
  await assert.rejects(run([source[0], source[0]], results), /order/i);
  await assert.rejects(
    run(source, results, [{ ...results[0], targetId: "changed" }, results[1]]),
    /changed/i,
  );
  for (const patch of [
    { organisationId: "other" },
    { snapshot: "another" },
    { collection: "accounts" },
    { targetId: "" },
    { disposition: "skipped" },
    { disposition: "non-posting" },
  ])
    await assert.rejects(
      run(source, [{ ...results[0], ...patch }, results[1]]),
    );
  await assert.rejects(
    run([{ ...source[0], organisation_id: "other" }, source[1]], results),
    /organisation/i,
  );
});
