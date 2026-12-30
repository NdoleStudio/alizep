"use client";

import {
  Alert,
  Box,
  Button,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { useInfiniteQuery, useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useOrganisation } from "@/components/OrganisationBoundary";
import { useApi } from "@/lib/use-api";
import type { AccountResponse } from "@/lib/generated/api";
import { ApiError } from "@/lib/api";

type Cursor = { after: string; revision: string | number };

function HistoricalValue({
  accountId,
  revision,
}: {
  accountId: string;
  revision: string | number;
}) {
  const { id } = useOrganisation();
  const api = useApi();
  const [draft, setDraft] = useState("");
  const [at, setAt] = useState("");
  const valuation = useQuery({
    queryKey: ["statement", id, accountId, "valuation", revision, at],
    enabled: !!at,
    gcTime: 0,
    queryFn: async ({ signal }) =>
      (
        await api.reports.getWalletValuation(
          id,
          accountId,
          { revision, at },
          { signal },
        )
      ).data,
  });
  const value = valuation.data;
  return (
    <Stack spacing={1.5} sx={{ mb: 2 }}>
      <Stack
        component="form"
        direction={{ xs: "column", sm: "row" }}
        sx={{ gap: 1.5 }}
        onSubmit={(event) => {
          event.preventDefault();
          if (!draft || valuation.isFetching) return;
          const instant = `${draft.length === 16 ? draft + ":00" : draft}Z`;
          if (instant === at) void valuation.refetch();
          else setAt(instant);
        }}
      >
        <TextField
          label="Valuation time (UTC)"
          type="datetime-local"
          size="small"
          value={draft}
          required
          onChange={(event) => setDraft(event.target.value)}
          slotProps={{ inputLabel: { shrink: true }, htmlInput: { step: 1 } }}
        />
        <Button
          type="submit"
          variant="outlined"
          disabled={!draft}
          aria-disabled={!draft || valuation.isFetching}
        >
          Value wallet
        </Button>
      </Stack>
      {valuation.isFetching && (
        <Typography role="status">Loading valuation…</Typography>
      )}
      {valuation.isError ? (
        <Alert severity="error">
          {valuation.error instanceof ApiError
            ? Object.values(valuation.error.fieldErrors).flat().join(" ") ||
              valuation.error.message
            : "Could not load the wallet valuation. Try again."}
        </Alert>
      ) : (
        value && (
          <Stack spacing={0.5}>
            <Typography variant="body2" color="text.secondary">
              {at} · Revision {value.revision}
            </Typography>
            <Typography>
              Balance: {value.native} {value.currency}
            </Typography>
            <Typography>
              Book value: {value.book} {value.baseCurrency}
            </Typography>
            <Typography sx={{ fontWeight: 600 }}>
              Market value: {value.marketValue} {value.baseCurrency}
            </Typography>
            <Typography>
              Unrealised FX: {value.unrealisedFx} {value.baseCurrency}
            </Typography>
            {value.rate && (
              <Typography variant="body2">
                Rate: {value.rate} {value.baseCurrency} per {value.currency}
              </Typography>
            )}
          </Stack>
        )
      )}
    </Stack>
  );
}

function initialRange() {
  const now = new Date();
  const tomorrow = new Date(now);
  tomorrow.setUTCDate(now.getUTCDate() + 1);
  return {
    from: `${now.toISOString().slice(0, 7)}-01`,
    until: tomorrow.toISOString().slice(0, 10),
  };
}

export function AccountStatementDialog({
  account,
  onClose,
}: {
  account: AccountResponse;
  onClose: () => void;
}) {
  const organisation = useOrganisation();
  const api = useApi();
  const [range, setRange] = useState(initialRange);
  const [draft, setDraft] = useState(range);
  const dates = new Intl.DateTimeFormat(undefined, {
    timeZone: organisation.timeZone,
    dateStyle: "medium",
    timeStyle: "short",
  });
  const statement = useInfiniteQuery({
    queryKey: [
      "statement",
      organisation.id,
      account.id,
      range.from,
      range.until,
    ],
    initialPageParam: undefined as Cursor | undefined,
    queryFn: async ({ pageParam, signal }) =>
      (
        await api.reports.getAccountStatement(
          organisation.id,
          account.id,
          {
            from: `${range.from}T00:00:00Z`,
            until: `${range.until}T00:00:00Z`,
            ...pageParam,
          },
          { signal },
        )
      ).data,
    getNextPageParam: (page) =>
      page.next ? { after: page.next, revision: page.revision } : undefined,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    gcTime: 0,
  });
  const first = statement.data?.pages[0];
  const valid = draft.from && draft.until && draft.from < draft.until;
  return (
    <Dialog
      open
      fullWidth
      maxWidth="md"
      onClose={onClose}
      aria-labelledby="statement-title"
      sx={{
        "& .MuiDialog-paper": {
          m: { xs: 1, sm: 4 },
          width: { xs: "calc(100% - 16px)", sm: "100%" },
        },
      }}
    >
      <DialogTitle id="statement-title" sx={{ overflowWrap: "anywhere" }}>
        {account.name} · Statement
      </DialogTitle>
      <DialogContent dividers>
        <Stack spacing={2}>
          <Stack
            component="form"
            direction={{ xs: "column", sm: "row" }}
            sx={{ gap: 1.5, pt: 1 }}
            onSubmit={(event) => {
              event.preventDefault();
              if (valid) setRange(draft);
            }}
          >
            <TextField
              type="date"
              label="From (UTC)"
              size="small"
              required
              value={draft.from}
              onChange={(e) => setDraft({ ...draft, from: e.target.value })}
            />
            <TextField
              type="date"
              label="Before (UTC)"
              size="small"
              required
              value={draft.until}
              onChange={(e) => setDraft({ ...draft, until: e.target.value })}
            />
            <Button type="submit" variant="outlined" disabled={!valid}>
              Apply dates
            </Button>
          </Stack>
          {!valid && (
            <Alert severity="warning">
              Choose an end date after the start date.
            </Alert>
          )}
          {statement.isPending && (
            <Typography role="status">Loading statement…</Typography>
          )}
          {statement.isError && (
            <Alert
              severity="error"
              action={
                <Button
                  onClick={() =>
                    void (statement.isFetchNextPageError
                      ? statement.fetchNextPage()
                      : statement.refetch())
                  }
                >
                  Retry
                </Button>
              }
            >
              {statement.error instanceof ApiError
                ? statement.error.message
                : "Unable to load entries."}
            </Alert>
          )}
          {first && (
            <Box
              sx={{
                fontVariantNumeric: "tabular-nums",
                overflowWrap: "anywhere",
              }}
            >
              <Typography variant="body2" color="text.secondary">
                {range.from} to {range.until} (exclusive, UTC) · Times in{" "}
                {organisation.timeZone} · Revision {first.revision}
              </Typography>
              <Stack direction="row" sx={{ py: 2, gap: 3, flexWrap: "wrap" }}>
                {(
                  [
                    ["Opening", first.openingNative, first.openingBook],
                    ["Closing", first.closingNative, first.closingBook],
                  ] as const
                ).map(([label, native, book]) => (
                  <Box key={label} sx={{ flex: "1 1 180px", minWidth: 0 }}>
                    <Typography color="text.secondary" variant="body2">
                      {label}
                    </Typography>
                    <Typography sx={{ fontSize: "1.25rem", fontWeight: 600 }}>
                      {native} {first.currency}
                    </Typography>
                    <Typography variant="body2" color="text.secondary">
                      Book: {book} {first.baseCurrency}
                    </Typography>
                  </Box>
                ))}
              </Stack>
              {account.kind === "wallet" && (
                <HistoricalValue
                  key={`${range.from}:${range.until}:${first.revision}`}
                  accountId={account.id}
                  revision={first.revision}
                />
              )}
              {first.items.length === 0 && (
                <Typography>No entries in this range.</Typography>
              )}
              {statement.data?.pages
                .flatMap((page) => page.items)
                .map((item) => (
                  <Box
                    key={`${item.journalId}:${item.ordinal}`}
                    sx={{
                      display: "grid",
                      gridTemplateColumns: { xs: "1fr 1fr", sm: "2fr 1fr 1fr" },
                      gap: 1.5,
                      py: 2,
                      borderTop: 1,
                      borderColor: "divider",
                    }}
                  >
                    <Box sx={{ gridColumn: { xs: "1 / -1", sm: "auto" } }}>
                      <Typography>{item.reference}</Typography>
                      <Typography variant="body2" color="text.secondary">
                        {dates.format(new Date(item.effectiveAt))}
                        {item.statementReference &&
                          ` · ${item.statementReference}`}
                      </Typography>
                    </Box>
                    {(
                      [
                        ["Change", item.native, item.book],
                        ["Balance", item.runningNative, item.runningBook],
                      ] as const
                    ).map(([label, native, book]) => (
                      <Box
                        key={label}
                        sx={{ minWidth: 0, textAlign: { sm: "right" } }}
                      >
                        <Typography variant="body2" color="text.secondary">
                          {label}
                        </Typography>
                        <Typography>
                          {native} {first.currency}
                        </Typography>
                        <Typography variant="body2" color="text.secondary">
                          {book} {first.baseCurrency} book
                        </Typography>
                      </Box>
                    ))}
                  </Box>
                ))}
              {(statement.hasNextPage ||
                (statement.data?.pages.length ?? 0) > 1) && (
                <Button
                  aria-disabled={statement.isFetching || !statement.hasNextPage}
                  onClick={() => {
                    if (statement.hasNextPage && !statement.isFetching)
                      void statement.fetchNextPage();
                  }}
                >
                  {statement.hasNextPage
                    ? "Load more entries"
                    : "All entries loaded"}
                </Button>
              )}
            </Box>
          )}
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose}>Close</Button>
      </DialogActions>
    </Dialog>
  );
}
