-- Set alizep.scope transaction-locally from the independent reconciliation scope.
WITH scope AS (
    SELECT current_setting('alizep.scope')::jsonb AS input
), wallets AS (
    SELECT a."OrganisationId" AS org, a."Id" AS wallet, a."Currency" AS currency,
           (w->>'revision')::bigint AS revision
    FROM scope, jsonb_array_elements(input->'wallets') AS w
    JOIN "LedgerAccounts" a ON a."OrganisationId" = (w->>'organisationId')::uuid
        AND a."Id" = (w->>'walletId')::uuid AND a."Kind" = 'wallet'
    JOIN "LedgerRevisions" r ON r."OrganisationId" = a."OrganisationId"
        AND r."Number" = (w->>'revision')::bigint
), cutoffs AS (
    SELECT cutoff, cutoff::timestamptz AS boundary
    FROM scope, jsonb_array_elements_text(input->'cutoffs') AS cutoff
), movements AS (
    SELECT w.org, w.wallet, w.revision, v."EffectiveAt" AS effective, e."Native" AS native
    FROM wallets w
    JOIN "JournalEntries" e ON e."OrganisationId" = w.org AND e."AccountId" = w.wallet
    JOIN "PublishedValuations" a ON a."OrganisationId" = w.org AND a."Id" = e."ValuationId"
    JOIN "JournalVersions" v ON v."OrganisationId" = w.org AND v."Id" = a."VersionId"
    WHERE v."Revision" <= w.revision AND a."Revision" <= w.revision AND v."Kind" <> 'void'
      AND NOT EXISTS (
          SELECT 1 FROM "JournalVersions" newer
          WHERE newer."OrganisationId" = w.org AND newer."JournalId" = v."JournalId"
            AND newer."Revision" > v."Revision" AND newer."Revision" <= w.revision
      )
      AND NOT EXISTS (
          SELECT 1 FROM "PublishedValuations" newer
          WHERE newer."OrganisationId" = w.org AND newer."VersionId" = v."Id"
            AND newer."Revision" > a."Revision" AND newer."Revision" <= w.revision
      )
)
SELECT jsonb_build_object(
    'organisationId', w.org, 'walletId', w.wallet, 'revision', w.revision::text,
    'currency', w.currency, 'until', c.cutoff,
    'deposits', coalesce(sum(m.native) FILTER (WHERE m.native > 0), 0.00)::text,
    'withdrawals', coalesce(-sum(m.native) FILTER (WHERE m.native < 0), 0.00)::text,
    'balance', coalesce(sum(m.native), 0.00)::text
)::text
FROM wallets w CROSS JOIN cutoffs c
LEFT JOIN movements m ON m.org = w.org AND m.wallet = w.wallet
    AND m.revision = w.revision AND m.effective < c.boundary
GROUP BY w.org, w.wallet, w.revision, w.currency, c.cutoff, c.boundary
ORDER BY w.org, w.wallet, c.boundary;
