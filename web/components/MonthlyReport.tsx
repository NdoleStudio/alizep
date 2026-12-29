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
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { OperatingSummary } from "@/components/OperatingSummary";
import { useWorkspace } from "@/components/WorkspaceBoundary";
import { ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";

export function MonthlyReport() {
  const { id, timeZone } = useWorkspace();
  const api = useApi();
  const [month, setMonth] = useState("");
  const [selected, setSelected] = useState("");
  const [commands] = useState(() => new Map<string, string>());
  const query = useQuery({
    queryKey: ["monthly", id, selected],
    enabled: !!selected,
    queryFn: async ({ signal }) =>
      (
        await api.reports.getMonthlyOperating(
          id,
          { month: selected },
          { signal },
        )
      ).data,
  });
  const report = query.data;
  return (
    <Stack spacing={2} sx={{ borderTop: 1, borderColor: "divider", pt: 3 }}>
      <Typography variant="h2">Monthly operating results</Typography>
      <Typography color="text.secondary">
        Each day in {timeZone} must be published at the same ledger revision.
      </Typography>
      <Stack
        component="form"
        direction="row"
        sx={{ gap: 2, flexWrap: "wrap" }}
        onSubmit={(event) => {
          event.preventDefault();
          if (selected === month) void query.refetch();
          else setSelected(month);
        }}
      >
        <TextField
          size="small"
          label="Report month"
          type="month"
          required
          value={month}
          onChange={(event) => setMonth(event.target.value)}
          slotProps={{ inputLabel: { shrink: true } }}
        />
        <Button
          type="submit"
          variant="outlined"
          disabled={!month || query.isFetching}
        >
          View month
        </Button>
      </Stack>
      {selected && (
        <MonthDispatch key={selected} month={selected} commands={commands} />
      )}
      {query.isFetching && (
        <Typography role="status">Loading monthly results…</Typography>
      )}
      {query.isError ? (
        query.error instanceof ApiError && query.error.status === 404 ? (
          <Typography>
            No complete report for {selected}. Check daily publications.
          </Typography>
        ) : (
          <Alert severity="error">
            Could not load {selected}. Select View month to retry.
          </Alert>
        )
      ) : (
        report && (
          <>
            <Typography variant="body2" color="text.secondary">
              {report.month} · Report revision {report.sourceRevision} · Ledger
              revision {report.ledgerRevision} · Recorded{" "}
              {report.publicationRecordedAt}
            </Typography>
            {String(report.sourceRevision) !==
              String(report.ledgerRevision) && (
              <Alert severity="info">
                Showing the last complete month. The ledger has changed since
                publication.
              </Alert>
            )}
            <OperatingSummary
              totals={report.operating}
              currency={report.baseCurrency}
            />
            <Box
              component="table"
              sx={{
                width: "100%",
                tableLayout: "fixed",
                borderCollapse: "collapse",
                fontVariantNumeric: "tabular-nums",
                "& th, & td": {
                  textAlign: "right",
                  py: 1,
                  px: 0.5,
                  overflowWrap: "anywhere",
                  borderBottom: 1,
                  borderColor: "divider",
                },
                "& th:first-of-type": { textAlign: "left" },
              }}
            >
              <caption>Daily results in {report.baseCurrency}</caption>
              <thead>
                <tr>
                  <th scope="col">Date</th>
                  <th scope="col">Income</th>
                  <th scope="col">Expenses</th>
                  <th scope="col">Profit</th>
                </tr>
              </thead>
              <tbody>
                {report.days.map((day) => (
                  <tr key={day.publicationId}>
                    <th scope="row">{day.date}</th>
                    <td>{day.operating.income}</td>
                    <td>{day.operating.expenses}</td>
                    <td>{day.operating.profit}</td>
                  </tr>
                ))}
              </tbody>
            </Box>
          </>
        )
      )}
    </Stack>
  );
}

function MonthDispatch({
  month,
  commands,
}: {
  month: string;
  commands: Map<string, string>;
}) {
  const { id } = useWorkspace();
  const admin = useAuth().orgRole === "org:admin";
  const client = useQueryClient();
  const api = useApi();
  const [revision, setRevision] = useState<string | number>();
  const status = useQuery({
    queryKey: ["month-jobs", id, month, revision],
    queryFn: async ({ signal }) =>
      (await api.reports.getReportMonth(id, { month, revision }, { signal }))
        .data,
    refetchInterval: ({ state }) =>
      state.data?.enabled && Number(state.data.pending) > 0 ? 5000 : false,
  });
  const current = status.data;
  const complete =
    !!current && String(current.days) === String(current.published);
  useEffect(() => {
    if (complete)
      void client.invalidateQueries({ queryKey: ["monthly", id, month] });
  }, [client, complete, id, month]);
  const start = useMutation({
    mutationFn: async () => {
      const key = commands.get(month) ?? crypto.randomUUID();
      commands.set(month, key);
      const receipt = (
        await api.reports.startReportMonth(
          id,
          { month },
          { headers: { "Idempotency-Key": key } },
        )
      ).data;
      if (receipt?.month !== month || receipt.sourceRevision == null)
        throw new Error("Incomplete month receipt");
      return receipt;
    },
    onSuccess: async (receipt) => {
      commands.delete(month);
      setRevision(receipt.sourceRevision);
      await client.invalidateQueries({ queryKey: ["month-jobs", id, month] });
    },
    onError: async (error) => {
      if (
        error instanceof ApiError &&
        ((error.status >= 400 && error.status < 500 && error.status !== 408) ||
          error.code === "jobs_unavailable")
      ) {
        commands.delete(month);
        await status.refetch();
      }
    },
  });
  const retry = commands.has(month);
  if (status.isError)
    return (
      <Alert
        severity="warning"
        action={<Button onClick={() => void status.refetch()}>Retry</Button>}
      >
        Could not load month progress.
      </Alert>
    );
  if (!current || (!current.enabled && !retry)) return null;
  const missing =
    Number(current.published) +
      Number(current.pending) +
      current.failed.length <
    Number(current.days);
  return (
    <Stack spacing={1} sx={{ alignItems: "flex-start" }}>
      <Typography role="status" variant="body2">
        {current.published} of {current.days} days published · {current.pending}{" "}
        pending · Revision {current.sourceRevision}
      </Typography>
      {current.failed.length > 0 && (
        <Alert severity="warning">
          Failed days: {current.failed.join(", ")}. Open each day to check its
          job.
        </Alert>
      )}
      {start.isError && (
        <Alert severity="error">
          {retry
            ? "Could not confirm the month request. Retry with the same key."
            : start.error instanceof ApiError
              ? Object.values(start.error.fieldErrors).flat().join(" ") ||
                start.error.message
              : "Could not queue the month."}
        </Alert>
      )}
      {admin &&
        (retry ||
          missing ||
          String(current.sourceRevision) !==
            String(current.ledgerRevision)) && (
          <Button disabled={start.isPending} onClick={() => start.mutate()}>
            {retry
              ? "Retry month request"
              : String(current.sourceRevision) !==
                  String(current.ledgerRevision)
                ? "Queue latest revision"
                : "Queue missing days"}
          </Button>
        )}
    </Stack>
  );
}
