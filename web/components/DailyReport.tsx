"use client";

import { useAuth } from "@clerk/react";
import {
  Alert,
  Box,
  Button,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import {
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import { useRef, useState } from "react";
import { useWorkspace } from "@/components/WorkspaceBoundary";
import { useApi } from "@/lib/use-api";
import { ApiError } from "@/lib/api";

type Cursor = { after: string; publicationId: string };

export function DailyReport() {
  const { timeZone } = useWorkspace();
  const [date, setDate] = useState("");
  const [selected, setSelected] = useState("");
  return (
    <Stack spacing={3}>
      <Typography color="text.secondary">
        Choose a completed day in {timeZone}. Movements are not cumulative
        balances.
      </Typography>
      <Stack
        direction="row"
        component="form"
        sx={{ gap: 2, flexWrap: "wrap" }}
        onSubmit={(e) => {
          e.preventDefault();
          setSelected(date);
        }}
      >
        <TextField
          size="small"
          label="Report date"
          type="date"
          required
          value={date}
          onChange={(e) => setDate(e.target.value)}
          slotProps={{ inputLabel: { shrink: true } }}
        />
        <Button type="submit" disabled={!date} variant="outlined">
          View day
        </Button>
      </Stack>
      {selected && <Snapshot key={selected} date={selected} />}
    </Stack>
  );
}

function Snapshot({ date }: { date: string }) {
  const { id } = useWorkspace();
  const admin = useAuth().orgRole === "org:admin";
  const api = useApi();
  const client = useQueryClient();
  const key = ["daily", id, date] as const;
  const retry = useRef<string | null>(null);
  const query = useInfiniteQuery({
    queryKey: key,
    initialPageParam: undefined as Cursor | undefined,
    queryFn: async ({ pageParam, signal }) =>
      (
        await api.reports.getDailyMovements(
          id,
          { date, ...pageParam },
          { signal },
        )
      ).data,
    getNextPageParam: (page) =>
      page.next ? { after: page.next, publicationId: page.id } : undefined,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  });
  const first = query.data?.pages[0];
  const names = useQuery({
    queryKey: ["accounts", id, "names"],
    enabled: !!first?.items.length,
    queryFn: async ({ signal }) => {
      const result = new Map<string, string>();
      let cursor: { after: string; revision: string | number } | undefined;
      do {
        const page = await api.accounts.listAccounts(
          id,
          { ...cursor, limit: 100 },
          { signal },
        );
        for (const account of page.data.items)
          result.set(account.id, account.name);
        cursor = page.data.next
          ? { after: page.data.next, revision: page.data.revision }
          : undefined;
      } while (cursor);
      return result;
    },
  });
  const publish = useMutation({
    mutationFn: async () => {
      retry.current ??= crypto.randomUUID();
      return (
        await api.reports.publishDailyMovements(
          id,
          { date },
          { headers: { "Idempotency-Key": retry.current } },
        )
      ).data;
    },
    onSuccess: async () => {
      retry.current = null;
      await client.resetQueries({ queryKey: key, exact: true });
    },
    onError: async (error) => {
      if (error instanceof ApiError && error.status < 500) retry.current = null;
      if (
        error instanceof ApiError &&
        error.code === "report_already_published"
      )
        await client.resetQueries({ queryKey: key, exact: true });
    },
  });
  const missing =
    !first && query.error instanceof ApiError && query.error.status === 404;
  const behind =
    first && String(first.sourceRevision) !== String(first.ledgerRevision);
  return (
    <Stack spacing={2}>
      <Stack
        direction="row"
        sx={{ alignItems: "center", gap: 2, flexWrap: "wrap" }}
      >
        <Typography variant="h2" sx={{ mr: "auto" }}>
          {date}
        </Typography>
        <Button
          disabled={query.isFetching || publish.isPending}
          onClick={() =>
            void client.resetQueries({ queryKey: key, exact: true })
          }
        >
          Refresh
        </Button>
        {admin && (missing || behind) && (
          <Button
            disabled={publish.isPending || query.isFetching}
            variant="contained"
            onClick={() => publish.mutate()}
          >
            Publish day
          </Button>
        )}
      </Stack>
      {publish.isError && (
        <Alert severity="error">
          {publish.error instanceof ApiError
            ? Object.values(publish.error.fieldErrors).flat().join(" ") ||
              publish.error.message
            : "Publication could not be confirmed. Retry this day."}
        </Alert>
      )}
      {query.isPending && (
        <Typography role="status">Loading movements…</Typography>
      )}
      {missing ? (
        <Typography>No report published for this day.</Typography>
      ) : (
        query.isError && (
          <Alert severity="error">
            Could not load this report. Refresh to retry.
          </Alert>
        )
      )}
      {first && (
        <>
          <Typography color="text.secondary" variant="body2">
            Report revision {first.sourceRevision} · Ledger revision{" "}
            {first.ledgerRevision} · Recorded {first.publicationRecordedAt}
          </Typography>
          {behind && (
            <Alert severity="info">
              The ledger has changed since this report was published.
            </Alert>
          )}
          {!first.items.length && (
            <Typography>No movements on this day.</Typography>
          )}
          {names.isError && (
            <Alert severity="warning">
              Account names unavailable. Showing identifiers instead.
            </Alert>
          )}
          {query.data?.pages
            .flatMap((page) => page.items)
            .map((row) => (
              <Box
                key={row.accountId}
                sx={{
                  borderTop: 1,
                  borderColor: "divider",
                  pt: 2,
                  overflowWrap: "anywhere",
                  fontVariantNumeric: "tabular-nums",
                }}
              >
                <Typography sx={{ fontWeight: 600, mb: 1 }}>
                  {names.data?.get(row.accountId) ?? row.accountId}
                </Typography>
                {(
                  [
                    [
                      "Native",
                      row.currency,
                      row.nativeDebit,
                      row.nativeCredit,
                      row.nativeNet,
                    ],
                    [
                      "Book",
                      first.baseCurrency,
                      row.bookDebit,
                      row.bookCredit,
                      row.bookNet,
                    ],
                  ] as const
                ).map(([label, currency, debit, credit, net]) => (
                  <Box
                    key={label}
                    sx={{
                      display: "grid",
                      gridTemplateColumns: {
                        xs: "repeat(2,minmax(0,1fr))",
                        sm: "repeat(4,minmax(0,1fr))",
                      },
                      gap: 1,
                      py: 1,
                    }}
                  >
                    <Typography color="text.secondary">
                      {label} · {currency}
                    </Typography>
                    <Typography>Debit {debit}</Typography>
                    <Typography>Credit {credit}</Typography>
                    <Typography>Net {net}</Typography>
                  </Box>
                ))}
              </Box>
            ))}
          {query.hasNextPage && (
            <Button
              disabled={query.isFetching || publish.isPending}
              onClick={() => void query.fetchNextPage()}
            >
              Load more movements
            </Button>
          )}
        </>
      )}
    </Stack>
  );
}
