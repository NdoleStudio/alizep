import { records } from "./records.mjs";

const uuid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/;
const amount = /^-?(?:0|[1-9]\d{0,19})\.\d{2}$/;
const fields = ["organisationId", "walletId", "revision", "checkpointRevision"];

function revision(value) {
  if (
    typeof value !== "string" ||
    !/^[1-9]\d{0,18}$/.test(value) ||
    BigInt(value) > 9223372036854775807n
  )
    throw new Error("Invalid revision");
  return BigInt(value);
}

function validateInventory(row, previous) {
  if (
    !row ||
    typeof row.organisationId !== "string" ||
    !uuid.test(row.organisationId) ||
    typeof row.walletId !== "string" ||
    !uuid.test(row.walletId) ||
    Object.keys(row).some((key) => !fields.includes(key) && key !== "reason")
  )
    throw new Error("Invalid inventory scope");
  const pin = revision(row.revision);
  if (row.checkpointRevision === null) {
    if (typeof row.reason !== "string" || !row.reason.trim())
      throw new Error("Missing no-checkpoint explanation");
  } else if (revision(row.checkpointRevision) > pin || row.reason != null) {
    throw new Error("Invalid checkpoint revision");
  }
  if (!previous) return;
  if (row.organisationId < previous.organisationId)
    throw new Error("Unordered organisations");
  if (row.organisationId !== previous.organisationId) return;
  if (row.revision !== previous.revision || row.walletId < previous.walletId)
    throw new Error("Inconsistent pin or wallet order");
  if (
    row.walletId === previous.walletId &&
    (row.checkpointRevision === null ||
      previous.checkpointRevision === null ||
      revision(row.checkpointRevision) <= revision(previous.checkpointRevision))
  )
    throw new Error("Repeated or unordered checkpoint");
}

function utcTimestamp(value) {
  if (typeof value !== "string") return false;
  const match =
    /^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.\d{1,6})?(?:Z|\+00:00)$/.exec(value);
  if (!match) return false;
  const time = Date.parse(`${match[1]}Z`);
  return (
    Number.isFinite(time) && new Date(time).toISOString() === `${match[1]}.000Z`
  );
}

function matches(expected, row) {
  if (!row || fields.some((key) => row[key] !== expected[key])) return false;
  if (expected.checkpointRevision === null)
    return (
      row.status === "no_checkpoint" &&
      row.through === null &&
      row.storedNative === null &&
      row.storedBook === null &&
      row.computedNative === "0.00" &&
      row.computedBook === "0.00" &&
      row.computedThrough === null
    );
  return (
    row.status === "match" &&
    typeof row.storedNative === "string" &&
    amount.test(row.storedNative) &&
    typeof row.storedBook === "string" &&
    amount.test(row.storedBook) &&
    row.storedNative === row.computedNative &&
    row.storedBook === row.computedBook &&
    utcTimestamp(row.through) &&
    row.through === row.computedThrough
  );
}

async function compare(inventory, evidence) {
  const actual = records(evidence);
  let previous;
  let checkpoints = 0;
  let explained = 0;
  try {
    for await (const expected of records(inventory)) {
      validateInventory(expected, previous);
      if (!matches(expected, (await actual.next()).value))
        throw new Error(
          `Missing or inconsistent evidence at row ${checkpoints + explained + 1}`,
        );
      if (expected.checkpointRevision === null) explained++;
      else checkpoints++;
      previous = expected;
    }
    if (!previous || !(await actual.next()).done)
      throw new Error("Empty inventory or extra evidence");
    return { checkpoints, explained };
  } finally {
    await actual.return();
  }
}

try {
  if (process.argv.length !== 4)
    throw new Error("Expected inventory.jsonl checkpoints.jsonl");
  console.log(JSON.stringify(await compare(process.argv[2], process.argv[3])));
} catch (error) {
  console.error(error.code ? "Cannot read checkpoint files" : error.message);
  process.exitCode = 2;
}
