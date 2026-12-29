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
  useInfiniteQuery,
  useMutation,
  useQueryClient,
} from "@tanstack/react-query";
import { useState } from "react";
import { useWorkspace } from "@/components/WorkspaceBoundary";
import { ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import type {
  RateChangeRequest,
  RatePreviewResponse,
  RateResponse,
} from "@/lib/generated/api";

type Cursor = { revision: string | number; after: string };
type Review = { preview: RatePreviewResponse; key: string };

function message(error: unknown) {
  if (error instanceof ApiError)
    return Object.values(error.fieldErrors).flat().join(" ") || error.message;
  return "Unable to reach the API. Retry the request.";
}

export function RateSchedule() {
  const { id, baseCurrency } = useWorkspace();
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
      (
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
      await client.invalidateQueries({ queryKey: key });
    },
  });
  const pending = preview.isPending || confirm.isPending;
  const close = () => {
    if (!pending) {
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
