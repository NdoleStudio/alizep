import { readFile, stat } from "node:fs/promises";
import { records } from "./records.mjs";

function text(value) {
  return (
    typeof value === "string" && value.length > 0 && value.trim() === value
  );
}

function outcome(row, scope, id, number) {
  if (!row) throw new Error(`Missing disposition at row ${number}`);
  if (row.sourceId !== id) throw new Error(`Wrong source ID at row ${number}`);
  if (
    row.snapshot !== scope.snapshot ||
    row.collection !== scope.collection ||
    row.organisationId !== scope.organisationId
  )
    throw new Error(`Wrong evidence scope at row ${number}`);
  switch (row.disposition) {
    case "mapped":
      if (!text(row.targetId) || row.reason != null) break;
      return ["mapped", row.targetId];
    case "non-posting":
    case "exception":
      if (!text(row.reason) || row.targetId != null) break;
      return [
        row.disposition === "exception" ? "exceptions" : "nonPosting",
        row.reason,
      ];
  }
  throw new Error(`Invalid disposition at row ${number}`);
}

async function* iterate(rows) {
  yield* rows;
}

export async function coverage(scope, source, first, repeat) {
  if (
    !text(scope.snapshot) ||
    !text(scope.organisation_id) ||
    !text(scope.organisationId) ||
    ![
      "transactions",
      "accounts",
      "currency_pairs",
      "account_statements",
    ].includes(scope.collection) ||
    !Number.isSafeInteger(scope.count) ||
    scope.count < 0
  )
    throw new Error("Invalid source inventory scope");
  const summary = { mapped: 0, nonPosting: 0, exceptions: 0 };
  const a = iterate(first);
  const b = iterate(repeat);
  let previous = "";
  let count = 0;
  try {
    for await (const row of source) {
      count++;
      const id = row?._id?.$oid;
      if (
        typeof id !== "string" ||
        !/^[0-9a-f]{24}$/.test(id) ||
        id <= previous
      )
        throw new Error(`Invalid source ID or order at row ${count}`);
      if (row.organisation_id !== scope.organisation_id)
        throw new Error(`Wrong source organisation at row ${count}`);
      const [kind, detail] = outcome((await a.next()).value, scope, id, count);
      const [again, other] = outcome((await b.next()).value, scope, id, count);
      if (kind !== again || detail !== other)
        throw new Error(`Rehearsal mapping changed at row ${count}`);
      summary[kind]++;
      previous = id;
    }
    if (count !== scope.count) throw new Error("Inventory count mismatch");
    if (!(await a.next()).done || !(await b.next()).done)
      throw new Error("Extra disposition after source inventory");
    return summary;
  } finally {
    await Promise.all([a.return(), b.return()]);
  }
}

if (import.meta.main) {
  try {
    const [config, source, first, repeat] = process.argv.slice(2);
    if (process.argv.length !== 6)
      throw new Error(
        "Expected scope.json source.jsonl first.jsonl repeat.jsonl",
      );
    const [a, b] = await Promise.all([
      stat(first, { bigint: true }),
      stat(repeat, { bigint: true }),
    ]);
    if (a.dev === b.dev && a.ino === b.ino)
      throw new Error("Supply two separate rehearsal outputs");
    const scope = JSON.parse(
      await readFile(config, "utf8"),
      (name, value, context) => {
        if (name === "count" && !/^(0|[1-9]\d*)$/.test(context.source))
          throw new Error("Invalid inventory count");
        return value;
      },
    );
    const result = await coverage(
      scope,
      records(source),
      records(first),
      records(repeat),
    );
    console.log(JSON.stringify(result));
    if (result.exceptions) process.exitCode = 1;
  } catch (error) {
    console.error(
      error instanceof SyntaxError ? "Invalid scope JSON" : error.message,
    );
    process.exitCode = 2;
  }
}
