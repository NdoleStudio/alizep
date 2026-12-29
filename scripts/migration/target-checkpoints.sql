-- Recompute each stored position at its own revision, not today's ledger head.
WITH requested AS (
    SELECT (w->>'organisationId')::uuid AS org, (w->>'walletId')::uuid AS wallet,
           (w->>'revision')::bigint AS pin
    FROM jsonb_array_elements(current_setting('alizep.scope')::jsonb->'wallets') AS w
), checkpoints AS (
    SELECT r.*, rev."Number" IS NOT NULL AS valid, c."Revision" AS revision,
           c."Through" AS through, c."Native" AS native, c."Book" AS book
    FROM requested r
    LEFT JOIN "LedgerAccounts" a ON a."OrganisationId" = r.org
        AND a."Id" = r.wallet AND a."Kind" = 'wallet'
    LEFT JOIN "LedgerRevisions" rev ON rev."OrganisationId" = a."OrganisationId"
        AND rev."Number" = r.pin
    LEFT JOIN "WalletCheckpoints" c ON c."OrganisationId" = rev."OrganisationId"
        AND c."AccountId" = r.wallet AND c."Revision" <= r.pin
)
SELECT jsonb_build_object(
    'organisationId', c.org, 'walletId', c.wallet, 'revision', c.pin::text,
    'checkpointRevision', c.revision::text, 'through', c.through,
    'storedNative', c.native::text, 'storedBook', c.book::text,
    'computedNative', balances.native::text, 'computedBook', balances.book::text,
    'computedThrough', activity.through,
    'status', CASE
        WHEN NOT c.valid THEN 'invalid_scope'
        WHEN c.revision IS NULL THEN 'no_checkpoint'
        WHEN (c.native, c.book, c.through) = (balances.native, balances.book, activity.through) THEN 'match'
        ELSE 'mismatch'
    END
)::text
FROM checkpoints c
CROSS JOIN LATERAL (
    SELECT coalesce(sum(e."Native"), 0.00) AS native, coalesce(sum(e."Book"), 0.00) AS book
    FROM "JournalEntries" e
    JOIN "PublishedValuations" p ON p."OrganisationId" = e."OrganisationId" AND p."Id" = e."ValuationId"
    JOIN "JournalVersions" v ON v."OrganisationId" = p."OrganisationId" AND v."Id" = p."VersionId"
    WHERE e."OrganisationId" = c.org AND e."AccountId" = c.wallet
      AND p."Revision" <= c.revision AND v."Revision" <= c.revision AND v."Kind" <> 'void'
      AND NOT EXISTS (
          SELECT 1 FROM "JournalVersions" n WHERE n."OrganisationId" = c.org
            AND n."JournalId" = v."JournalId" AND n."Revision" > v."Revision" AND n."Revision" <= c.revision
      )
      AND NOT EXISTS (
          SELECT 1 FROM "PublishedValuations" n WHERE n."OrganisationId" = c.org
            AND n."VersionId" = v."Id" AND n."Revision" > p."Revision" AND n."Revision" <= c.revision
      )
) balances
CROSS JOIN LATERAL (
    -- A collection fully consumed by fees advances activity without a wallet entry.
    SELECT max(v."EffectiveAt") AS through
    FROM "JournalVersions" v
    WHERE v."OrganisationId" = c.org AND v."Revision" <= c.revision AND v."Kind" <> 'void'
      AND (v."Facts"->>'walletId' = c.wallet::text OR v."Facts"->>'destinationWalletId' = c.wallet::text)
      AND NOT EXISTS (
          SELECT 1 FROM "JournalVersions" n WHERE n."OrganisationId" = c.org
            AND n."JournalId" = v."JournalId" AND n."Revision" > v."Revision" AND n."Revision" <= c.revision
      )
) activity
ORDER BY c.org, c.wallet, c.pin, c.revision;
