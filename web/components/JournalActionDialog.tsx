"use client";

import {
  Alert,
  Button,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useApi } from "@/lib/use-api";
import { ApiError } from "@/lib/api";
import { useWorkspace } from "@/components/WorkspaceBoundary";
import type {
  JournalPostingResponse,
  JournalRequest,
  CorrectionRequest,
} from "@/lib/generated/api";

export type JournalAction = {
  journal: JournalPostingResponse;
  reference: string;
} & (
  | { kind: "refund" | "void" | "correction" }
  | { kind: "recovery"; feeIndex: number }
);
type Command = { key: string; body: JournalRequest | CorrectionRequest };

export function JournalActionDialog({
  action,
  close,
  onSuccess,
}: {
  action: JournalAction;
  close: () => void;
  onSuccess: (revision: number | string) => void;
}) {
  const { id, baseCurrency } = useWorkspace();
  const { journal, kind } = action;
  const api = useApi();
  const client = useQueryClient();
  const [reason, setReason] = useState("");
  const correcting = kind === "correction";
  const [amount, setAmount] = useState(correcting ? journal.facts.amount : "");
  const [rate, setRate] = useState("");
  const [review, setReview] = useState<Command | null>(null);
  const [uncertain, setUncertain] = useState(false);
  const [hidden, setHidden] = useState(false);
  const wallet = useQuery({
    queryKey: ["accounts", id, "wallet", journal.facts.walletId],
    queryFn: async ({ signal }) =>
      (await api.accounts.getAccount(id, journal.facts.walletId, { signal }))
        .data,
  });
  const save = useMutation({
    mutationFn: async ({ key, body }: Command) => {
      const params = { headers: { "Idempotency-Key": key } };
      const result =
        "changes" in body
          ? await api.journals.correctJournals(id, body, params)
          : await api.journals.appendJournal(
              id,
              journal.groupId,
              body,
              undefined,
              params,
            );
      const ids = result.data?.journals;
      if (
        !result.data?.revision ||
        !Array.isArray(ids) ||
        ids.length !== 1 ||
        typeof ids[0] !== "string" ||
        !ids[0].trim() ||
        ("changes" in body
          ? ids[0] !== journal.id
          : !("id" in result.data) || result.data.id !== journal.groupId)
      )
        throw new Error("Incomplete receipt");
      return result.data.revision;
    },
    onError: (error) => {
      if (
        !(error instanceof ApiError) ||
        error.status < 400 ||
        error.status >= 500 ||
        error.status === 408
      )
        setUncertain(true);
    },
    onSuccess: (revision) => {
      for (const name of [
        "accounts",
        "transactions",
        "group",
        "journal",
        "statement",
        "daily",
      ])
        void client.invalidateQueries({ queryKey: [name, id] });
      onSuccess(revision);
    },
  });
  if (hidden)
    return (
      <Alert
        severity="warning"
        action={<Button onClick={() => setHidden(false)}>Resume</Button>}
      >
        Unconfirmed {kind} for {action.reference}. Resume before leaving this
        page.
      </Alert>
    );
  const voiding = kind === "void";
  const label = kind === "recovery" ? "fee recovery" : kind;
  const dismiss = () => {
    if (!save.isPending) {
      if (uncertain) setHidden(true);
      else close();
    }
  };
  function propose() {
    if (voiding || correcting) {
      setReview({
        key: crypto.randomUUID(),
        body: {
          reason: reason.trim(),
          changes: [
            {
              journalId: journal.id,
              expectedVersion: journal.version,
              ...(voiding
                ? { void: true }
                : {
                    replacement: {
                      ...journal.facts,
                      kind: journal.kind,
                      effectiveAt: journal.effectiveAt,
                      source: journal.source,
                      externalId: journal.externalId,
                      amount: amount.trim(),
                    },
                  }),
            },
          ],
        },
      });
    } else {
      setReview({
        key: crypto.randomUUID(),
        body: {
          kind:
            action.kind === "recovery"
              ? "feeRecovery"
              : journal.kind === "collection"
                ? "customerRefund"
                : "providerRefund",
          walletId: journal.facts.walletId,
          refundOf: journal.id,
          amount: amount.trim(),
          rate: rate.trim() || undefined,
          effectiveAt: new Date().toISOString(),
          feeIndex: action.kind === "recovery" ? action.feeIndex : undefined,
        },
      });
    }
  }
  return (
    <Dialog
      open
      onClose={dismiss}
      fullWidth
      maxWidth="xs"
      aria-labelledby="action-title"
    >
      <DialogTitle id="action-title" sx={{ overflowWrap: "anywhere" }}>
        {action.reference} · {label}
      </DialogTitle>
      <DialogContent dividers>
        <Stack spacing={2} sx={{ overflowWrap: "anywhere" }}>
          <Typography>
            {journal.kind} · {journal.effectiveAt}
          </Typography>
          <Typography>
            Journal {journal.id} · Version {journal.version}
          </Typography>
          {wallet.data && (
            <Typography>
              {wallet.data.name} ({wallet.data.code}) · {wallet.data.currency}
            </Typography>
          )}
          {action.kind === "recovery" && (
            <Typography>
              Original fee {action.feeIndex + 1}:{" "}
              {journal.facts.fees[action.feeIndex].amount}
            </Typography>
          )}
          {voiding && (
            <Alert severity="warning">
              Voiding removes this journal from current balances and can change
              later postings. Earlier revisions remain available.
            </Alert>
          )}
          {correcting && (
            <>
              {wallet.data?.archived && (
                <Alert severity="warning">
                  Restore the wallet before correcting the amount.
                </Alert>
              )}
              <Alert severity="warning">
                This replaces the amount and can change later balances. Fees,
                rate settings and the original date stay unchanged.
              </Alert>
              {wallet.isError && (
                <Alert
                  severity="error"
                  action={
                    <Button onClick={() => void wallet.refetch()}>Retry</Button>
                  }
                >
                  Wallet unavailable.
                </Alert>
              )}
              {review ? (
                <Typography>
                  {journal.facts.amount} {wallet.data?.currency} to{" "}
                  {amount.trim()} {wallet.data?.currency}
                </Typography>
              ) : (
                <TextField
                  required
                  label="Corrected amount"
                  value={amount}
                  onChange={(e) => setAmount(e.target.value)}
                  slotProps={{ htmlInput: { inputMode: "decimal" } }}
                />
              )}
            </>
          )}
          {review ? (
            "changes" in review.body ? (
              <Typography>Reason: {review.body.reason}</Typography>
            ) : (
              <>
                <Typography>
                  {review.body.amount} {wallet.data?.currency} ·{" "}
                  {review.body.effectiveAt}
                </Typography>
                {review.body.rate && (
                  <Typography>
                    Rate: {review.body.rate} {baseCurrency}
                  </Typography>
                )}
              </>
            )
          ) : voiding || correcting ? (
            <TextField
              label="Reason"
              required
              slotProps={{ htmlInput: { maxLength: 512 } }}
              value={reason}
              onChange={(e) => setReason(e.target.value)}
            />
          ) : (
            <>
              {wallet.isError && (
                <Alert
                  severity="error"
                  action={
                    <Button onClick={() => void wallet.refetch()}>Retry</Button>
                  }
                >
                  Wallet unavailable.
                </Alert>
              )}
              {wallet.data?.archived && (
                <Alert severity="warning">
                  Restore the wallet before posting.
                </Alert>
              )}
              <TextField
                required
                label="Refund amount"
                value={amount}
                onChange={(e) => setAmount(e.target.value)}
                slotProps={{ htmlInput: { inputMode: "decimal" } }}
              />
              {wallet.data && wallet.data.currency !== baseCurrency && (
                <TextField
                  label="Deal rate (optional)"
                  value={rate}
                  onChange={(e) => setRate(e.target.value)}
                />
              )}
            </>
          )}
          {save.isError && (
            <Alert severity="error">
              {uncertain
                ? "Posting could not be confirmed. Retry the same command."
                : save.error instanceof ApiError
                  ? Object.values(save.error.fieldErrors).flat().join(" ") ||
                    save.error.message
                  : "Unable to post."}
            </Alert>
          )}
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button disabled={save.isPending} onClick={dismiss}>
          {uncertain ? "Close for now" : "Cancel"}
        </Button>
        {review ? (
          <Button
            variant="contained"
            color={voiding ? "error" : "primary"}
            disabled={save.isPending}
            onClick={() => save.mutate(review)}
          >
            {uncertain ? "Retry" : `Confirm ${label}`}
          </Button>
        ) : (
          <Button
            variant="contained"
            disabled={
              correcting
                ? !reason.trim() ||
                  !amount.trim() ||
                  amount.trim() === journal.facts.amount ||
                  !wallet.data ||
                  wallet.data.archived
                : voiding
                  ? !reason.trim()
                  : !amount.trim() || !wallet.data || wallet.data.archived
            }
            onClick={propose}
          >
            Review {label}
          </Button>
        )}
      </DialogActions>
    </Dialog>
  );
}
