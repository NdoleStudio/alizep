import { createReadStream } from "node:fs";
import { readFile } from "node:fs/promises";
import { createInterface } from "node:readline";

const currencies = new Map([
  ["FCFA", "XAF"],
  ["NGN", "NGN"],
  ["EUR", "EUR"],
  ["USD", "USD"],
]);

function check(condition, message) {
  if (!condition) throw new Error(message);
}

function key(...parts) {
  check(
    parts.every((x) => typeof x === "string" && x.length && x.trim() === x),
    "Invalid identifier",
  );
  return JSON.stringify(parts);
}

function instant(value) {
  check(
    typeof value === "string" &&
      /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{3})?Z$/.test(value),
    "Expected a UTC timestamp",
  );
  const time = Date.parse(value);
  const canonical = value.includes(".") ? value : value.replace("Z", ".000Z");
  check(
    Number.isFinite(time) && new Date(time).toISOString() === canonical,
    "Invalid timestamp",
  );
  return time;
}

function cents(value) {
  check(
    typeof value === "string" && /^-?(0|[1-9]\d*)\.\d{2}$/.test(value),
    "Expected an exact two-place amount",
  );
  return BigInt(value.replace(".", ""));
}

export async function reconcile(wallets, cutoffs, source, target) {
  check(
    Array.isArray(wallets) &&
      wallets.length &&
      Array.isArray(cutoffs) &&
      cutoffs.length,
    "Missing scope",
  );
  const times = cutoffs.map(instant);
  check(
    times.every((time, i) => !i || time > times[i - 1]),
    "Cutoffs must increase",
  );
  const accounts = new Map();
  const evidence = new Map();
  const organisations = new Map();
  const targets = new Map();
  const revisions = new Map();
  for (const wallet of wallets) {
    const account = key(wallet.organisation_id, wallet.account_id);
    check(!accounts.has(account), "Duplicate source mapping");
    check(
      Number.isSafeInteger(wallet.sourceCount) && wallet.sourceCount >= 0,
      "Invalid source count",
    );
    check(
      !organisations.has(wallet.organisation_id) ||
        organisations.get(wallet.organisation_id) === wallet.organisationId,
      "Conflicting workspace mapping",
    );
    check(
      !targets.has(wallet.organisationId) ||
        targets.get(wallet.organisationId) === wallet.organisation_id,
      "Conflicting source organisation mapping",
    );
    organisations.set(wallet.organisation_id, wallet.organisationId);
    targets.set(wallet.organisationId, wallet.organisation_id);
    check(
      typeof wallet.revision === "string" &&
        /^(0|[1-9]\d{0,18})$/.test(wallet.revision) &&
        BigInt(wallet.revision) <= 9223372036854775807n &&
        (!revisions.has(wallet.organisationId) ||
          revisions.get(wallet.organisationId) === wallet.revision),
      "Invalid or inconsistent workspace revision",
    );
    revisions.set(wallet.organisationId, wallet.revision);
    check(currencies.has(wallet.symbol), "Unknown currency");
    const buckets = cutoffs.map((until) => {
      const id = key(wallet.organisationId, wallet.walletId, until);
      check(!evidence.has(id), "Duplicate target mapping");
      const bucket = {
        deposits: 0n,
        withdrawals: 0n,
        currency: currencies.get(wallet.symbol),
      };
      evidence.set(id, bucket);
      return bucket;
    });
    accounts.set(account, { wallet, buckets, count: 0 });
  }
  const seen = new Set();
  for await (const row of source) {
    const id = row._id?.$oid;
    check(
      typeof id === "string" && /^[0-9a-f]{24}$/.test(id),
      "Invalid source ObjectId",
    );
    check(!seen.has(id), "Duplicate source transaction");
    seen.add(id);
    const account = accounts.get(key(row.organisation_id, row.account_id));
    check(account, "Unmapped source account");
    account.count++;
    check(
      row.currency?.symbol === account.wallet.symbol &&
        row.currency.in_cents === true,
      "Unexpected source currency or scale",
    );
    check(
      Number.isInteger(row.amount) &&
        row.amount >= 0 &&
        row.amount <= 2147483647,
      "Invalid source amount",
    );
    check(
      row.direction === "Deposit" || row.direction === "Withdrawal",
      "Unknown direction",
    );
    const time = instant(row.timestamp?.$date);
    const index = times.findIndex((until) => time < until);
    check(index >= 0, "Source outside final cutoff");
    account.buckets[index][
      row.direction === "Deposit" ? "deposits" : "withdrawals"
    ] += BigInt(row.amount);
  }
  for await (const row of target) {
    const bucket = evidence.get(
      key(row.organisationId, row.walletId, row.until),
    );
    check(
      bucket && bucket.currency === row.currency,
      "Unexpected target scope or currency",
    );
    check(!bucket.target, "Duplicate target evidence");
    check(
      row.revision === revisions.get(row.organisationId),
      "Target revision mismatch",
    );
    bucket.target = row;
  }
  const differences = [];
  for (const { wallet, buckets, count } of accounts.values()) {
    check(count === wallet.sourceCount, "Source count mismatch");
    let deposits = 0n,
      withdrawals = 0n;
    for (const [index, bucket] of buckets.entries()) {
      check(bucket.target, "Missing target evidence");
      deposits += bucket.deposits;
      withdrawals += bucket.withdrawals;
      for (const [field, expected] of Object.entries({
        deposits,
        withdrawals,
        balance: deposits - withdrawals,
      })) {
        const actual = cents(bucket.target[field]);
        if (expected !== actual)
          differences.push({
            organisationId: wallet.organisationId,
            walletId: wallet.walletId,
            until: cutoffs[index],
            currency: bucket.currency,
            field,
            differenceInCents: String(actual - expected),
          });
      }
    }
  }
  return differences;
}

function exactInteger(name, value, context) {
  if (
    (name === "amount" || name === "sourceCount") &&
    typeof value === "number"
  )
    check(/^(0|[1-9]\d*)$/.test(context.source), "Invalid integer literal");
  return value;
}

async function* records(path) {
  const input = createReadStream(path, { encoding: "utf8" });
  try {
    for await (const line of createInterface({ input, crlfDelay: Infinity })) {
      try {
        yield JSON.parse(line, exactInteger);
      } catch {
        throw new Error("Invalid JSON record");
      }
    }
  } finally {
    input.destroy();
  }
}

if (import.meta.main) {
  try {
    const [config, source, target] = process.argv.slice(2);
    check(
      process.argv.length === 5,
      "Expected scope.json source.jsonl target.jsonl",
    );
    const { wallets, cutoffs } = JSON.parse(
      await readFile(config, "utf8"),
      exactInteger,
    );
    const differences = await reconcile(
      wallets,
      cutoffs,
      records(source),
      records(target),
    );
    console.log(JSON.stringify({ differences }));
    if (differences.length) process.exitCode = 1;
  } catch (error) {
    console.error(
      error instanceof SyntaxError ? "Invalid scope JSON" : error.message,
    );
    process.exitCode = 2;
  }
}
