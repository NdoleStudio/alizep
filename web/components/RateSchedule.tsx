"use client";

import { useAuth } from "@clerk/react";
import {
  Alert,
  Box,
  Button,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  MenuItem,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import {
  type QueryClient,
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useOrganisation } from "@/components/OrganisationBoundary";
import { ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import type {
  RateChangeRequest,
  RatePreviewResponse,
  RateResponse,
} from "@/lib/generated/api";

type Cursor = { revision: string | number; after: string };
type Review = {
  preview: RatePreviewResponse;
  key: string;
  background?: boolean;
};

function message(error: unknown) {
  if (error instanceof ApiError)
    return Object.values(error.fieldErrors).flat().join(" ") || error.message;
  return "Unable to reach the API. Retry the request.";
}

function refreshPublishedRate(client: QueryClient, id: string) {
  return Promise.all(
    [
      "rates",
      "accounts",
      "transactions",
      "journal",
      "group",
      "statement",
      "daily",
      "monthly",
      "report-job",
      "month-jobs",
      "audit",
    ].map((name) => client.invalidateQueries({ queryKey: [name, id] })),
  );
}

function BackgroundPreview({
  proposal,
  existingId,
  resumeKeys,
  close,
  review,
}: {
  proposal?: RateChangeRequest;
  existingId: string | null;
  resumeKeys: Map<string, string>;
  close: () => void;
  review: (preview: RatePreviewResponse) => void;
}) {
  const { id, baseCurrency } = useOrganisation();
  const api = useApi();
  const client = useQueryClient();
  const [key] = useState(() => crypto.randomUUID());
  const queue = useMutation({
    mutationFn: async () => {
      if (!proposal) throw new Error("Missing rate proposal");
      const { data } = await api.rates.queueRatePreview(id, proposal, {
        headers: { "Idempotency-Key": key },
      });
      if (!data?.id || data.sourceRevision == null)
        throw new Error("Invalid preview receipt");
      return data;
    },
  });
  const receipt =
    queue.data ??
    (existingId ? { id: existingId, sourceRevision: null } : null);
  const status = useQuery({
    queryKey: ["rate-preview", id, receipt?.id],
    gcTime: 0,
    enabled: !!receipt,
    queryFn: async ({ signal }) => {
      if (!receipt) throw new Error("Missing preview receipt");
      const priorKey = resumeKeys.get(receipt.id);
      const { data } = await api.rates.getRatePreviewJob(id, receipt.id, {
        signal,
      });
      if (
        data?.id !== receipt.id ||
        data.sourceRevision == null ||
        (receipt.sourceRevision != null &&
          String(data.sourceRevision) !== String(receipt.sourceRevision)) ||
        !["queued", "running", "preview", "failed", "completed"].includes(
          data.state,
        ) ||
        (data.state === "preview" &&
          (data.preview?.previewId !== receipt.id ||
            String(data.preview.revision) !== String(data.sourceRevision) ||
            (proposal && data.preview.currency !== proposal.currency) ||
            !data.preview.impact))
      )
        throw new Error("Invalid rate preview");
      signal.throwIfAborted();
      if (
        priorKey &&
        priorKey === resumeKeys.get(receipt.id) &&
        data.state !== "failed"
      )
        resumeKeys.delete(receipt.id);
      return data;
    },
    refetchInterval: ({ state }) =>
      ["queued", "running"].includes(state.data?.state ?? "") ? 4000 : false,
  });
  const job = status.data;
  useEffect(() => {
    if (job?.state === "completed") void refreshPublishedRate(client, id);
  }, [client, id, job?.state]);
  const ready =
    job?.state === "preview" && !status.isError ? job.preview : null;
  const resume = useMutation({
    mutationFn: async () => {
      if (!receipt) throw new Error("Missing preview receipt");
      const command = resumeKeys.get(receipt.id) ?? crypto.randomUUID();
      resumeKeys.set(receipt.id, command);
      const { data } = await api.journals.resumeCorrectionJob(id, receipt.id, {
        headers: { "Idempotency-Key": command },
      });
      if (
        data?.id !== receipt.id ||
        String(data.sourceRevision) !== String(job?.sourceRevision)
      )
        throw new Error("Invalid resume receipt");
      resumeKeys.delete(receipt.id);
    },
    onSettled: async () => {
      await status.refetch();
    },
  });
  const busy = queue.isPending || resume.isPending;
  const resumeUnconfirmed =
    resume.isError && receipt && resumeKeys.has(receipt.id);
  const stale =
    resume.error instanceof ApiError && resume.error.code === "stale_revision";
  return (
    <Dialog
      open
      fullWidth
      maxWidth="xs"
      onClose={busy ? undefined : close}
      aria-labelledby="background-rate-title"
    >
      <DialogTitle id="background-rate-title">
        Background rate preview
      </DialogTitle>
      <DialogContent>
        <Stack spacing={2} sx={{ overflowWrap: "anywhere" }}>
          {proposal && (
            <Typography>
              {proposal.currency} ·{" "}
              {proposal.rate === null
                ? "Retire rate"
                : `${proposal.rate} ${baseCurrency}`}{" "}
              from {proposal.effectiveFrom}
            </Typography>
          )}
          <Typography>
            {!receipt && "This change needs a longer calculation. "}Nothing is
            published until you review the impact and confirm.
          </Typography>
          {queue.isError && (
            <Alert severity="error">{message(queue.error)}</Alert>
          )}
          {receipt && (
            <Typography>
              Preview ID: {receipt.id}. Keep this ID to reopen the preview.
            </Typography>
          )}
          {status.isError ? (
            <Alert severity="error">{message(status.error)}</Alert>
          ) : job?.state === "failed" ? (
            <Alert severity="warning">
              {stale || job.failure === "stale_revision"
                ? "The ledger changed. Start a new preview."
                : job.failure === "organisation_disabled"
                  ? "This organisation is disabled."
                  : job.failure === "delivery_exhausted"
                    ? resumeUnconfirmed
                      ? message(resume.error)
                      : "Delivery stopped. Resume the preview to continue."
                    : `Preview failed: ${job.failure ?? "unknown"}.`}
            </Alert>
          ) : job?.state === "completed" ? (
            <Typography>Rate already published.</Typography>
          ) : (
            receipt && (
              <Typography role="status">
                {job
                  ? `${job.evaluated} journals evaluated. ${ready ? "Ready for review." : "Calculating impact…"}`
                  : "Checking preview…"}
              </Typography>
            )
          )}
        </Stack>
      </DialogContent>
      <DialogActions sx={{ flexWrap: "wrap" }}>
        <Button disabled={busy} onClick={close}>
          Close
        </Button>
        {!receipt ? (
          <Button
            disabled={busy}
            variant="contained"
            onClick={() => queue.mutate()}
          >
            {queue.isError ? "Retry queue" : "Queue preview"}
          </Button>
        ) : ready ? (
          <Button variant="contained" onClick={() => review(ready)}>
            Review impact
          </Button>
        ) : (
          <>
            <Button
              disabled={busy || status.isFetching}
              onClick={() => void status.refetch()}
            >
              Refresh preview
            </Button>
            {!status.isError &&
              !stale &&
              job?.state === "failed" &&
              job.failure === "delivery_exhausted" && (
                <Button
                  disabled={busy || status.isFetching}
                  onClick={() => resume.mutate()}
                >
                  Resume preview
                </Button>
              )}
          </>
        )}
      </DialogActions>
    </Dialog>
  );
}

export function RateSchedule() {
  const { id, baseCurrency } = useOrganisation();
  const api = useApi();
  const client = useQueryClient();
  const admin = useAuth().orgRole === "org:admin";
  const key = ["rates", id] as const;
  const rates = useInfiniteQuery({
    queryKey: key,
    initialPageParam: undefined as Cursor | undefined,
    queryFn: async ({ pageParam, signal }) =>
      (await api.rates.listRates(id, pageParam, { signal })).data,
    getNextPageParam: (page) =>
      page.next ? { revision: page.revision, after: page.next } : undefined,
  });
  const [editing, setEditing] = useState(false);
  const [existingId, setExistingId] = useState<string | null>(null);
  const [resumeKeys] = useState(() => new Map<string, string>());
  const [replacement, setReplacement] = useState<RateResponse | null>(null);
  const [review, setReview] = useState<Review | null>(null);
  const [published, setPublished] = useState<RateResponse | null>(null);
  const preview = useMutation({
    mutationFn: async (change: RateChangeRequest) =>
      (
        await api.rates.previewRate(id, change, {
          headers: { "Idempotency-Key": crypto.randomUUID() },
        })
      ).data,
    onSuccess: (data) => setReview({ preview: data, key: crypto.randomUUID() }),
  });
  const confirm = useMutation({
    mutationFn: async (item: Review) =>
      item.background
        ? (
            await api.rates.confirmRatePreviewJob(id, item.preview.previewId, {
              headers: { "Idempotency-Key": item.key },
            })
          ).data
        : (
            await api.rates.confirmRate(
              id,
              { previewId: item.preview.previewId },
              { headers: { "Idempotency-Key": item.key } },
            )
          ).data,
    onSuccess: async (data) => {
      setPublished(data);
      setReplacement(null);
      setEditing(false);
      setReview(null);
      await refreshPublishedRate(client, id);
    },
  });
  const pending = preview.isPending || confirm.isPending;
  const close = () => {
    if (!pending) {
      setExistingId(null);
      setReplacement(null);
      setEditing(false);
      setReview(null);
      preview.reset();
      confirm.reset();
    }
  };
  const points = rates.data?.pages.flatMap((page) => page.items) ?? [];
  const currencies = ["XAF", "NGN", "EUR", "USD"].filter(
    (c) => c !== baseCurrency,
  );
  const change = review?.preview;
  const stale =
    confirm.error instanceof ApiError &&
    confirm.error.code === "stale_revision";
  if (
    admin &&
    (existingId ||
      (preview.error instanceof ApiError &&
        preview.error.code === "replay_requires_background" &&
        preview.variables))
  )
    return (
      <BackgroundPreview
        proposal={existingId ? undefined : preview.variables}
        existingId={existingId}
        resumeKeys={resumeKeys}
        close={close}
        review={(data) => {
          setExistingId(null);
          preview.reset();
          confirm.reset();
          setReview({
            preview: data,
            key: crypto.randomUUID(),
            background: true,
          });
        }}
      />
    );
  return (
    <Stack spacing={2}>
      <Stack
        direction="row"
        sx={{
          alignItems: "center",
          justifyContent: "space-between",
          flexWrap: "wrap",
          gap: 2,
        }}
      >
        <Typography color="text.secondary">
          Rates in {baseCurrency} per unit of foreign currency. Times in UTC.
        </Typography>
        {admin && (
          <Button
            variant="contained"
            disabled={pending}
            onClick={() => {
              setPublished(null);
              preview.reset();
              confirm.reset();
              setEditing(true);
            }}
          >
            New rate
          </Button>
        )}
      </Stack>
      {admin && (
        <details>
          <summary>Find a background rate preview</summary>
          <form
            onSubmit={(event) => {
              event.preventDefault();
              if (pending) return;
              const value = String(
                new FormData(event.currentTarget).get("previewId"),
              );
              setPublished(null);
              preview.reset();
              confirm.reset();
              setExistingId(value.toLowerCase());
            }}
          >
            <Stack
              direction={{ xs: "column", sm: "row" }}
              spacing={1}
              sx={{ mt: 2 }}
            >
              <TextField
                name="previewId"
                label="Preview ID"
                required
                disabled={pending}
                slotProps={{
                  htmlInput: {
                    pattern:
                      "[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}",
                  },
                }}
              />
              <Button type="submit" disabled={pending}>
                Check preview
              </Button>
            </Stack>
          </form>
        </details>
      )}
      {published && (
        <Alert severity="success" onClose={() => setPublished(null)}>
          {published.currency} rate{" "}
          {published.rate === null ? "retired" : "published"} at revision{" "}
          {published.revision}.
        </Alert>
      )}
      {rates.isPending && <Typography role="status">Loading rates…</Typography>}
      {rates.isError && (
        <Alert
          severity="error"
          action={
            <Button onClick={() => void client.resetQueries({ queryKey: key })}>
              Retry
            </Button>
          }
        >
          {message(rates.error)}
        </Alert>
      )}
      {preview.isError && !editing && !review && (
        <Alert severity="error">{message(preview.error)}</Alert>
      )}
      {rates.isSuccess && points.length === 0 && (
        <Typography>No exchange rates scheduled.</Typography>
      )}
      {points.map((point) => (
        <Box
          key={point.id}
          sx={{
            display: "flex",
            alignItems: "center",
            flexWrap: "wrap",
            gap: 2,
            borderTop: 1,
            borderColor: "divider",
            py: 2,
          }}
        >
          <Box sx={{ flex: "1 1 230px", overflowWrap: "anywhere" }}>
            <Typography sx={{ fontWeight: 600 }}>1 {point.currency}</Typography>
            <Typography variant="body2" color="text.secondary">
              From {point.effectiveFrom}
            </Typography>
          </Box>
          <Typography sx={{ fontVariantNumeric: "tabular-nums" }}>
            {point.rate} {baseCurrency}
          </Typography>
          {admin && (
            <Button
              disabled={pending}
              aria-label={`Replace ${point.currency} from ${point.effectiveFrom}`}
              onClick={() => {
                preview.reset();
                confirm.reset();
                setPublished(null);
                setReplacement(point);
                setEditing(true);
              }}
            >
              Replace
            </Button>
          )}
          {admin && (
            <Button
              disabled={pending}
              aria-label={`Retire ${point.currency} from ${point.effectiveFrom}`}
              onClick={() => {
                setPublished(null);
                confirm.reset();
                preview.mutate({
                  currency: point.currency,
                  effectiveFrom: point.effectiveFrom,
                  rate: null,
                });
              }}
            >
              Retire
            </Button>
          )}
        </Box>
      ))}
      {rates.hasNextPage && (
        <Button
          disabled={rates.isFetching}
          onClick={() => void rates.fetchNextPage()}
        >
          Load more rates
        </Button>
      )}
      {admin && (
        <Dialog
          open={editing || !!review}
          onClose={pending ? undefined : close}
          aria-labelledby="rate-title"
          fullWidth
          maxWidth="xs"
        >
          <DialogTitle id="rate-title">
            {change
              ? "Review rate change"
              : replacement
                ? "Replace exchange rate"
                : "New exchange rate"}
          </DialogTitle>
          {change && review ? (
            <>
              <DialogContent>
                <Stack spacing={2} sx={{ overflowWrap: "anywhere" }}>
                  <Typography>
                    1 {change.currency} in {baseCurrency} · Revision{" "}
                    {change.revision}
                  </Typography>
                  <Typography>
                    From {change.effectiveFrom}
                    {change.effectiveUntil
                      ? ` until ${change.effectiveUntil}`
                      : " onward"}
                  </Typography>
                  <Typography color="text.secondary">
                    Before: {change.before ?? "No applicable rate"}
                  </Typography>
                  <Typography sx={{ fontWeight: 600 }}>
                    {change.after === null
                      ? "No applicable rate"
                      : `After: ${change.after} ${baseCurrency}`}
                  </Typography>
                  {change.impact && (
                    <Stack
                      spacing={1}
                      sx={{ fontVariantNumeric: "tabular-nums" }}
                    >
                      <Typography variant="h2">Historical impact</Typography>
                      <Typography>
                        Journals evaluated: {change.impact.journalCount}
                      </Typography>
                      <Typography>
                        Operating profit change:{" "}
                        {change.impact.operatingProfitChange} {baseCurrency}
                      </Typography>
                      <Typography>
                        Realised FX change: {change.impact.realisedFxChange}{" "}
                        {baseCurrency}
                      </Typography>
                      {change.impact.wallets.map((wallet) => (
                        <Box
                          key={wallet.accountId}
                          sx={{ borderTop: 1, borderColor: "divider", pt: 1 }}
                        >
                          <Typography variant="body2" color="text.secondary">
                            {wallet.accountId}
                          </Typography>
                          <Typography>
                            Native change: {wallet.nativeChange}{" "}
                            {wallet.currency}
                          </Typography>
                          <Typography>
                            Book change: {wallet.bookChange} {baseCurrency}
                          </Typography>
                        </Box>
                      ))}
                    </Stack>
                  )}
                  {preview.isError ? (
                    <Alert severity="error">{message(preview.error)}</Alert>
                  ) : (
                    confirm.isError && (
                      <Alert severity="error">{message(confirm.error)}</Alert>
                    )
                  )}
                </Stack>
              </DialogContent>
              <DialogActions>
                <Button disabled={pending} onClick={close}>
                  Cancel
                </Button>
                <Button
                  variant="contained"
                  disabled={pending}
                  onClick={() => {
                    if (stale) {
                      preview.mutate(
                        {
                          currency: change.currency,
                          effectiveFrom: change.effectiveFrom,
                          rate: change.rate,
                        },
                        { onSuccess: () => confirm.reset() },
                      );
                    } else confirm.mutate(review);
                  }}
                >
                  {stale
                    ? "Preview again"
                    : change.rate === null
                      ? "Confirm retirement"
                      : "Confirm rate"}
                </Button>
              </DialogActions>
            </>
          ) : (
            <form
              key={replacement?.id ?? "new"}
              onSubmit={(event) => {
                event.preventDefault();
                if (pending) return;
                const form = new FormData(event.currentTarget);
                const date = String(form.get("date"));
                preview.mutate({
                  currency:
                    replacement?.currency ?? String(form.get("currency")),
                  effectiveFrom:
                    replacement?.effectiveFrom ??
                    `${date.length === 16 ? date + ":00" : date}Z`,
                  rate: String(form.get("rate")).trim(),
                });
              }}
            >
              <DialogContent>
                <Stack spacing={2} sx={{ pt: 1 }}>
                  {replacement ? (
                    <Typography sx={{ overflowWrap: "anywhere" }}>
                      {replacement.currency} · {replacement.effectiveFrom}
                    </Typography>
                  ) : (
                    <>
                      <TextField
                        select
                        name="currency"
                        label="Currency"
                        defaultValue={currencies[0]}
                        disabled={pending}
                      >
                        {currencies.map((currency) => (
                          <MenuItem key={currency} value={currency}>
                            {currency}
                          </MenuItem>
                        ))}
                      </TextField>
                      <TextField
                        label="Effective from (UTC)"
                        name="date"
                        type="datetime-local"
                        required
                        disabled={pending}
                        slotProps={{
                          inputLabel: { shrink: true },
                          htmlInput: { step: 1 },
                        }}
                      />
                    </>
                  )}
                  <TextField
                    label={`Rate in ${baseCurrency}`}
                    defaultValue={replacement?.rate ?? ""}
                    name="rate"
                    required
                    disabled={pending}
                    slotProps={{ htmlInput: { inputMode: "decimal" } }}
                    helperText="Use up to 12 decimal places."
                  />
                  {preview.isError && (
                    <Alert severity="error">{message(preview.error)}</Alert>
                  )}
                </Stack>
              </DialogContent>
              <DialogActions>
                <Button disabled={pending} onClick={close}>
                  Cancel
                </Button>
                <Button type="submit" variant="contained" disabled={pending}>
                  Preview rate
                </Button>
              </DialogActions>
            </form>
          )}
        </Dialog>
      )}
    </Stack>
  );
}
