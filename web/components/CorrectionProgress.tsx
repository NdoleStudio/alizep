"use client";

import { useAuth } from "@clerk/react";
import { Alert, Button, Stack, Typography } from "@mui/material";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef } from "react";
import { useWorkspace } from "@/components/WorkspaceBoundary";
import { useApi } from "@/lib/use-api";

export function CorrectionProgress({
  jobId,
  dismiss,
}: {
  jobId: string;
  dismiss: () => void;
}) {
  const { id } = useWorkspace();
  const api = useApi();
  const client = useQueryClient();
  const admin = useAuth().orgRole === "org:admin";
  const key = useRef<string | null>(null);
  const status = useQuery({
    queryKey: ["correction-job", id, jobId],
    queryFn: async ({ signal }) => {
      const { data } = await api.journals.getCorrectionJob(id, jobId, {
        signal,
      });
      if (
        data?.id !== jobId ||
        !["queued", "running", "completed", "failed"].includes(data.state) ||
        (data.state === "completed" && data.publishedRevision == null)
      )
        throw new Error("Invalid correction status");
      return data;
    },
    refetchInterval: ({ state }) =>
      ["queued", "running"].includes(state.data?.state ?? "") ? 4000 : false,
  });
  const job = status.data;
  const resume = useMutation({
    mutationFn: async () => {
      key.current ??= crypto.randomUUID();
      const { data } = await api.journals.resumeCorrectionJob(id, jobId, {
        headers: { "Idempotency-Key": key.current },
      });
      if (
        data?.id !== jobId ||
        String(data.sourceRevision) !== String(job?.sourceRevision)
      )
        throw new Error("Invalid resume receipt");
    },
    onSuccess: () => {
      key.current = null;
    },
    onSettled: async () => {
      await status.refetch();
    },
  });
  useEffect(() => {
    if (job && job.state !== "failed") key.current = null;
    if (job?.state !== "completed") return;
    for (const name of [
      "accounts",
      "transactions",
      "group",
      "journal",
      "statement",
      "daily",
      "monthly",
      "report-job",
      "month-jobs",
      "audit",
    ])
      void client.invalidateQueries({ queryKey: [name, id] });
  }, [client, id, job?.state, job]);
  const failed = job?.state === "failed";
  return (
    <Alert
      severity={
        status.isError || failed
          ? "warning"
          : job?.state === "completed"
            ? "success"
            : "info"
      }
      sx={{ overflowWrap: "anywhere" }}
      onClose={resume.isPending ? undefined : dismiss}
    >
      <Typography>Correction job {jobId}</Typography>
      {status.isError ? (
        <Typography>Could not load correction status.</Typography>
      ) : !job ? (
        <Typography>Checking progress…</Typography>
      ) : job.state === "completed" ? (
        <Typography>
          Correction published at revision {job.publishedRevision}.
        </Typography>
      ) : failed ? (
        <Typography>
          {job.failure === "stale_revision"
            ? "The ledger changed. Review the latest journals before submitting again."
            : job.failure === "delivery_exhausted"
              ? "Delivery stopped. An administrator can resume this correction."
              : `Correction failed: ${job.failure ?? "unknown"}. No changes published.`}
        </Typography>
      ) : (
        <Typography>
          {job.evaluated} journals processed · Source revision{" "}
          {job.sourceRevision}. Not yet published.
        </Typography>
      )}
      {resume.isError && failed && (
        <Typography>
          Resume not confirmed. Refresh the status before retrying.
        </Typography>
      )}
      <Stack direction="row" sx={{ flexWrap: "wrap" }}>
        <Button
          disabled={status.isFetching || resume.isPending}
          onClick={() => void status.refetch()}
        >
          Refresh correction
        </Button>
        {admin &&
          !status.isError &&
          failed &&
          job.failure === "delivery_exhausted" && (
            <Button
              disabled={resume.isPending || status.isFetching}
              onClick={() => resume.mutate()}
            >
              Resume correction
            </Button>
          )}
      </Stack>
    </Alert>
  );
}
