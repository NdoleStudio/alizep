"use client";

import { useAuth } from "@clerk/react";
import { Alert, Button, Stack, Typography } from "@mui/material";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect } from "react";
import { useOrganisation } from "@/components/OrganisationBoundary";
import { ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";

export function CorrectionProgress({
  jobId,
  resumeKeys,
  dismiss,
}: {
  jobId: string;
  resumeKeys: Map<string, string>;
  dismiss: () => void;
}) {
  const { id } = useOrganisation();
  const api = useApi();
  const client = useQueryClient();
  const admin = useAuth().orgRole === "org:admin";
  const status = useQuery({
    queryKey: ["correction-job", id, jobId],
    queryFn: async ({ signal }) => {
      const priorKey = resumeKeys.get(jobId);
      const { data } = await api.journals.getCorrectionJob(id, jobId, {
        signal,
      });
      if (
        data?.id !== jobId ||
        !["queued", "running", "completed", "failed"].includes(data.state) ||
        (data.state === "completed" && data.publishedRevision == null)
      )
        throw new Error("Invalid correction status");
      signal.throwIfAborted();
      if (
        priorKey &&
        priorKey === resumeKeys.get(jobId) &&
        data.state !== "failed"
      )
        resumeKeys.delete(jobId);
      return data;
    },
    refetchInterval: ({ state }) =>
      ["queued", "running"].includes(state.data?.state ?? "") ? 4000 : false,
  });
  const job = status.data;
  const resume = useMutation({
    mutationFn: async () => {
      const key = resumeKeys.get(jobId) ?? crypto.randomUUID();
      resumeKeys.set(jobId, key);
      const { data } = await api.journals.resumeCorrectionJob(id, jobId, {
        headers: { "Idempotency-Key": key },
      });
      if (
        data?.id !== jobId ||
        String(data.sourceRevision) !== String(job?.sourceRevision)
      )
        throw new Error("Invalid resume receipt");
    },
    onSuccess: () => {
      resumeKeys.delete(jobId);
    },
    onSettled: async () => {
      await status.refetch();
    },
  });
  useEffect(() => {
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
  }, [client, id, job?.state]);
  const failed = job?.state === "failed";
  const stale =
    job?.failure === "stale_revision" ||
    (resume.error instanceof ApiError &&
      resume.error.code === "stale_revision");
  const workersDisabled =
    resume.error instanceof ApiError &&
    resume.error.code === "jobs_unavailable";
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
          {stale
            ? "The ledger changed. Review the latest journals before submitting again."
            : job.failure === "organisation_disabled"
              ? "This organisation is disabled."
              : job.failure === "delivery_exhausted"
                ? workersDisabled
                  ? "Delivery stopped. Enable correction workers before resuming."
                  : "Delivery stopped. An administrator can resume this correction."
                : `Correction failed: ${job.failure ?? "unknown"}. No changes published.`}
        </Typography>
      ) : (
        <Typography>
          {job.evaluated} journals processed · Source revision{" "}
          {job.sourceRevision}. Not yet published.
        </Typography>
      )}
      {resume.isError && failed && !workersDisabled && !stale && (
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
          !stale &&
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
