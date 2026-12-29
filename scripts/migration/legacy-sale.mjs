import { readFile } from "node:fs/promises";
import { exactInteger, instant } from "./native-reconciliation.mjs";
import { records } from "./records.mjs";

function requireEvidence(condition, reason) {
  if (!condition) throw new Error(reason);
}

function money(hundredths) {
  const amount = BigInt(hundredths);
  return `${amount / 100n}.${String(amount % 100n).padStart(2, "0")}`;
}

function one(rows, reason) {
  requireEvidence(rows.length === 1, reason);
  return rows[0];
}

export function proposal(scope, rows) {
  requireEvidence(
    Array.isArray(rows) && rows.length === 8,
    "unsupported_group_shape",
  );
  const { roles, targets, approvedParentId } = scope;
  const sourceKeys = [
    "marker",
    "collected",
    "processorFee",
    "principal",
    "cost",
    "fulfilmentFee",
  ].map((name) => roles?.[name]);
  const targetKeys = [
    "collections",
    "provider",
    "revenue",
    "processorFee",
    "cost",
    "fulfilmentFee",
  ].map((name) => targets?.[name]);
  requireEvidence(
    scope.baseCurrency === "XAF" &&
      typeof scope.organisation_id === "string" &&
      scope.organisation_id.trim() &&
      sourceKeys.every((x) => typeof x === "string" && x.trim()) &&
      new Set(sourceKeys).size === sourceKeys.length,
    "invalid_source_mapping",
  );
  requireEvidence(
    [scope.organisationId, ...targetKeys].every(
      (x) =>
        typeof x === "string" &&
        /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/.test(x) &&
        !/^0{8}-(?:0{4}-){3}0{12}$/.test(x),
    ) && new Set(targetKeys).size === targetKeys.length,
    "invalid_target_mapping",
  );
  const ids = new Set();
  const at = instant(rows[0].timestamp?.$date);
  for (const row of rows) {
    const id = row._id?.$oid;
    requireEvidence(
      typeof id === "string" && /^[a-f0-9]{24}$/.test(id) && !ids.has(id),
      "invalid_source_id",
    );
    ids.add(id);
    requireEvidence(
      row.organisation_id === scope.organisation_id &&
        row.parent_id === approvedParentId,
      "wrong_group",
    );
    requireEvidence(
      row.currency?.symbol === "FCFA" && row.currency.in_cents === true,
      "unsupported_currency",
    );
    requireEvidence(
      Number.isInteger(row.amount) &&
        row.amount > 0 &&
        row.amount <= 2147483647,
      "invalid_amount",
    );
    requireEvidence(instant(row.timestamp?.$date) === at, "mixed_timestamps");
    requireEvidence(
      typeof row.reference === "string" &&
        row.reference.trim() === row.reference &&
        row.reference.length > 0 &&
        row.reference.length <= 128 &&
        !/\p{Cc}/u.test(row.reference),
      "invalid_reference",
    );
  }
  const matches = (role, direction) =>
    rows.filter(
      (row) => row.account_id === roles[role] && row.direction === direction,
    );
  const deposit = (role) => one(matches(role, "Deposit"), "ambiguous_deposit");
  const gross = deposit("marker");
  const cancellation = one(matches("marker", "Withdrawal"), "ambiguous_marker");
  requireEvidence(
    gross._id.$oid === approvedParentId && gross.amount === cancellation.amount,
    "unmatched_marker",
  );
  const net = deposit("collected");
  const processor = deposit("processorFee");
  requireEvidence(
    net.amount + processor.amount === gross.amount,
    "collection_mismatch",
  );
  const cost = deposit("cost");
  const fulfilment = deposit("fulfilmentFee");
  const matchWithdrawal = (amount) =>
    one(
      matches("principal", "Withdrawal").filter((row) => row.amount === amount),
      "ambiguous_withdrawal",
    );
  const principal = matchWithdrawal(cost.amount);
  const deduction = matchWithdrawal(fulfilment.amount);
  requireEvidence(principal !== deduction, "ambiguous_withdrawal");
  const effectiveAt = new Date(at).toISOString();
  return {
    organisationId: scope.organisationId,
    grouping: [gross._id.$oid, cancellation._id.$oid],
    posting: [net, processor, principal, cost, deduction, fulfilment].map(
      (row) => row._id.$oid,
    ),
    body: {
      reference: gross.reference,
      source: "alizep-legacy",
      externalId: approvedParentId,
      journals: [
        {
          kind: "collection",
          effectiveAt,
          walletId: targets.collections,
          categoryId: targets.revenue,
          amount: money(gross.amount),
          statementReference: net.reference,
          externalId: net._id.$oid,
          fees: [
            {
              categoryId: targets.processorFee,
              amount: money(processor.amount),
              statementReference: processor.reference,
            },
          ],
        },
        {
          kind: "expense",
          effectiveAt,
          walletId: targets.provider,
          categoryId: targets.cost,
          amount: money(cost.amount),
          statementReference: principal.reference,
          externalId: principal._id.$oid,
          fees: [
            {
              categoryId: targets.fulfilmentFee,
              amount: money(deduction.amount),
              statementReference: deduction.reference,
            },
          ],
        },
      ],
    },
  };
}

if (import.meta.main) {
  try {
    requireEvidence(
      process.argv.length === 4,
      "expected_mapping_and_group_files",
    );
    const scope = JSON.parse(await readFile(process.argv[2], "utf8"));
    const rows = [];
    for await (const row of records(process.argv[3], exactInteger)) {
      requireEvidence(rows.length < 8, "unsupported_group_shape");
      rows.push(row);
    }
    console.log(JSON.stringify(proposal(scope, rows)));
  } catch (error) {
    console.error(
      JSON.stringify({
        disposition: "exception",
        reason: /^[a-z_]+$/.test(error.message)
          ? error.message
          : "invalid_input",
      }),
    );
    process.exitCode = 2;
  }
}
