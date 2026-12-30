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
import { useCallback, useEffect, useState } from "react";
import { OperatingSummary } from "@/components/OperatingSummary";
import { OperatingTrend } from "@/components/OperatingTrend";
import { useOrganisation } from "@/components/OrganisationBoundary";
import { ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import type { ReportJobReceipt } from "@/lib/generated/api";

type Pending = { key: string; uncertain: boolean; resume?: ReportJobReceipt };

export function MonthlyReport({ readOnly = false }: { readOnly?: boolean }) {
  const { id, timeZone } = useOrganisation();
  const api = useApi();
  const [month, setMonth] = useState("");
  const [selected, setSelected] = useState("");
  const client = useQueryClient();
  const [commands] = useState(() => new Map<string, Pending>());
  const [pins, setPins] = useState<Record<string, string | number>>({});
  const pin = useCallback((month: string, revision: string | number) => {
    setPins((previous) =>
      previous[month] === revision
        ? previous
        : { ...previous, [month]: revision },
    );
  }, []);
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
          if (selected === month) {
            void query.refetch();
            void client.invalidateQueries({
              queryKey: ["month-jobs", id, month],
            });
          } else setSelected(month);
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
      {selected && !readOnly && (
        <MonthDispatch
          key={selected}
          month={selected}
          commands={commands}
          revision={pins[selected]}
          pin={pin}
        />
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
            <OperatingTrend report={report} />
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
  revision,
  pin,
}: {
  month: string;
  commands: Map<string, Pending>;
  revision?: string | number;
  pin: (month: string, revision: string | number) => void;
}) {
  const { id } = useOrganisation();
  const admin = useAuth().orgRole === "org:admin";
  const client = useQueryClient();
  const api = useApi();
  const status = useQuery({
    queryKey: ["month-jobs", id, month, revision],
    queryFn: async ({ signal }) => {
      const pending = [...commands.entries()].filter(([, command]) =>
        command.resume?.date.startsWith(`${month}-`),
      );
      const { data } = await api.reports.getReportMonth(
        id,
        { month, revision },
        { signal },
      );
      signal.throwIfAborted();
      // A lost resume response is settled only by fresh progress for the same job revision.
      for (const [jobId, command] of pending) {
        if (
          commands.get(jobId) === command &&
          String(command.resume?.sourceRevision) ===
            String(data.sourceRevision) &&
          !data.failed.some((job) => job.id === jobId)
        )
          commands.delete(jobId);
      }
      return data;
    },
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
      const command = commands.get(month) ?? {
        key: crypto.randomUUID(),
        uncertain: false,
      };
      commands.set(month, command);
      const receipt = (
        await api.reports.startReportMonth(
          id,
          { month },
          { headers: { "Idempotency-Key": command.key } },
        )
      ).data;
      if (receipt?.month !== month || receipt.sourceRevision == null)
        throw new Error("Incomplete month receipt");
      return receipt;
    },
    onSuccess: async (receipt) => {
      commands.delete(month);
      pin(month, receipt.sourceRevision);
      await Promise.all([
        client.invalidateQueries({ queryKey: ["month-jobs", id, month] }),
        client.invalidateQueries({
          queryKey: ["report-job", id],
          predicate: ({ queryKey }) =>
            typeof queryKey[2] === "string" &&
            queryKey[2].startsWith(`${month}-`),
        }),
      ]);
    },
    onError: async (error) => {
      const command = commands.get(month);
      if (!command) return;
      if (
        error instanceof ApiError &&
        ((!command.uncertain &&
          error.status >= 400 &&
          error.status < 500 &&
          error.status !== 408) ||
          (error.status === 503 && error.code === "jobs_unavailable"))
      ) {
        commands.delete(month);
        await status.refetch();
      } else command.uncertain = true;
    },
  });
  useEffect(() => {
    if (
      revision === undefined &&
      current &&
      (Number(current.pending) > 0 || current.failed.length > 0)
    )
      pin(month, current.sourceRevision);
  }, [current, month, pin, revision]);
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
        pending · Revision {current.sourceRevision} · Ledger{" "}
        {current.ledgerRevision}
      </Typography>
      {current.failed.length > 0 && (
        <Alert severity="warning">
          Failed days: {current.failed.map((job) => job.date).join(", ")}
          {admin &&
            current.failed.map((job) => (
              <ResumeDay
                key={job.id}
                job={job}
                month={month}
                commands={commands}
              />
            ))}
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

function ResumeDay({
  job,
  month,
  commands,
}: {
  job: ReportJobReceipt;
  month: string;
  commands: Map<string, Pending>;
}) {
  const { id } = useOrganisation();
  const api = useApi();
  const client = useQueryClient();
  const resume = useMutation({
    mutationFn: async () => {
      const command = commands.get(job.id) ?? {
        key: crypto.randomUUID(),
        uncertain: false,
        resume: job,
      };
      commands.set(job.id, command);
      const { data } = await api.reports.resumeReportJob(id, job.id, {
        headers: { "Idempotency-Key": command.key },
      });
      if (
        data?.id !== job.id ||
        data.date !== job.date ||
        String(data.sourceRevision) !== String(job.sourceRevision)
      )
        throw new Error("Incomplete resume receipt");
    },
    onSuccess: () => {
      commands.delete(job.id);
    },
    onError: (error) => {
      if (error instanceof ApiError && error.code === "job_not_failed")
        commands.delete(job.id);
    },
    onSettled: async () => {
      await Promise.all([
        client.invalidateQueries({ queryKey: ["month-jobs", id, month] }),
        client.invalidateQueries({ queryKey: ["report-job", id, job.date] }),
      ]);
    },
  });
  return (
    <Box>
      <Button disabled={resume.isPending} onClick={() => resume.mutate()}>
        Resume {job.date}
      </Button>
      {resume.isError && (
        <Typography variant="body2">
          Could not confirm the resume request. Retry this day.
        </Typography>
      )}
    </Box>
  );
}
