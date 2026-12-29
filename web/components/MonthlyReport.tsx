"use client";

import {
  Alert,
  Box,
  Button,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { OperatingSummary } from "@/components/OperatingSummary";
import { useWorkspace } from "@/components/WorkspaceBoundary";
import { ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";

export function MonthlyReport() {
  const { id, timeZone } = useWorkspace();
  const api = useApi();
  const [month, setMonth] = useState("");
  const [selected, setSelected] = useState("");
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
