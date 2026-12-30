"use client";

import {
  Alert,
  Button,
  Checkbox,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  FormControlLabel,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import {
  useMutation,
  useQueries,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import { useState } from "react";
import { useApi } from "@/lib/use-api";
import { ApiError } from "@/lib/api";
import { useOrganisation } from "@/components/OrganisationBoundary";
import type {
  JournalPostingResponse,
  JournalRequest,
  CorrectionRequest,
  CorrectionJobReceipt,
} from "@/lib/generated/api";

export type JournalAction = {
  journal: JournalPostingResponse;
  reference: string;
} & (
  | { kind: "refund" | "void" | "correction" }
  | { kind: "recovery"; feeIndex: number }
  | { kind: "changes"; selected: JournalPostingResponse[] }
);
type Command = {
  key: string;
  body: JournalRequest | CorrectionRequest;
  replay?: boolean;
  background?: boolean;
};

export function JournalActionDialog({
  action,
  close,
  onSuccess,
  onQueued,
}: {
  action: JournalAction;
  close: () => void;
  onSuccess: (revision: number | string) => void;
  onQueued: (receipt: CorrectionJobReceipt) => void;
}) {
  const { id, baseCurrency } = useOrganisation();
  const { journal, kind } = action;
  const api = useApi();
  const client = useQueryClient();
  const [reason, setReason] = useState("");
  const correcting = kind === "correction";
  const [amount, setAmount] = useState(correcting ? journal.facts.amount : "");
  const [rate, setRate] = useState("");
  const [refundTime, setRefundTime] = useState("");
  const [review, setReview] = useState<Command | null>(null);
  const [uncertain, setUncertain] = useState(false);
  const [hidden, setHidden] = useState(false);
  const selected = action.kind === "changes" ? action.selected : [];
  const [edits, setEdits] = useState(() =>
    selected.map((item) => ({ amount: item.facts.amount, void: false })),
  );
  const walletIds = [...new Set(selected.map((item) => item.facts.walletId))];
  const wallets = useQueries({
    queries: walletIds.map((walletId) => ({
      queryKey: ["accounts", id, "wallet", walletId],
      queryFn: async ({ signal }: { signal: AbortSignal }) =>
        (await api.accounts.getAccount(id, walletId, { signal })).data,
    })),
  });
  const wallet = useQuery({
    enabled: kind !== "changes",
    queryKey: ["accounts", id, "wallet", journal.facts.walletId],
    queryFn: async ({ signal }) =>
      (await api.accounts.getAccount(id, journal.facts.walletId, { signal }))
        .data,
  });
  const save = useMutation({
    mutationFn: async ({ key, body, replay, background }: Command) => {
      const params = { headers: { "Idempotency-Key": key } };
      if (background && !("changes" in body)) {
        const { data } = await api.journals.queueHistoricalAppend(
          id,
          journal.groupId,
          body,
          params,
        );
        if (
          typeof data?.id !== "string" ||
          !data.id.trim() ||
          data.sourceRevision == null ||
          data.groupId !== journal.groupId ||
          !Array.isArray(data.journals) ||
          data.journals.length !== 1 ||
          typeof data.journals[0] !== "string" ||
          !data.journals[0].trim()
        )
          throw new Error("Incomplete append receipt");
        return data;
      }
      if (background && "changes" in body) {
        const { data } = await api.journals.startCorrectionJob(
          id,
          body,
          params,
        );
        if (
          typeof data?.id !== "string" ||
          !data.id.trim() ||
          data.sourceRevision == null
        )
          throw new Error("Incomplete correction receipt");
        return data;
      }
      const result =
        "changes" in body
          ? await api.journals.correctJournals(id, body, params)
          : await api.journals.appendJournal(
              id,
              journal.groupId,
              body,
              replay ? { replay: true } : undefined,
              params,
            );
      const ids = result.data?.journals;
      if (
        !result.data?.revision ||
        !Array.isArray(ids) ||
        ids.some((item) => typeof item !== "string" || !item.trim()) ||
        ("changes" in body
          ? ids.length !== body.changes.length ||
            !body.changes.every((change) => ids.includes(change.journalId))
          : ids.length !== 1 ||
            !("id" in result.data) ||
            result.data.id !== journal.groupId)
      )
        throw new Error("Incomplete receipt");
      return result.data.revision;
    },
    onError: (error, command) => {
      if (
        error instanceof ApiError &&
        ((command.background &&
          error.status === 503 &&
          error.code === "jobs_unavailable") ||
          (error.status === 409 &&
            (error.code === "stale_revision" ||
              error.code === "stale_version" ||
              (!command.replay && error.code === "replay_required") ||
              (!command.background &&
                error.code === "replay_requires_background"))))
      ) {
        setUncertain(false);
        return;
      }
      if (
        !(error instanceof ApiError) ||
        error.status < 400 ||
        error.status >= 500 ||
        error.status === 408
      )
        setUncertain(true);
    },
    onSuccess: (revision) => {
      if (typeof revision === "object") {
        onQueued(revision);
        return;
      }
      for (const name of [
        "accounts",
        "transactions",
        "group",
        "journal",
        "statement",
        "daily",
        "monthly",
        "report-job",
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
  const needsBackground =
    review &&
    ("changes" in review.body || review.replay) &&
    !review.background &&
    !uncertain &&
    save.error instanceof ApiError &&
    save.error.status === 409 &&
    save.error.code === "replay_requires_background";
  const needsReplay =
    review &&
    !("changes" in review.body) &&
    !review.replay &&
    !uncertain &&
    save.error instanceof ApiError &&
    save.error.status === 409 &&
    save.error.code === "replay_required";
  const label = kind === "recovery" ? "fee recovery" : kind;
  const dismiss = () => {
    if (!save.isPending) {
      if (uncertain) setHidden(true);
      else close();
    }
  };
  function propose() {
    if (kind === "changes") {
      setReview({
        key: crypto.randomUUID(),
        body: {
          reason: reason.trim(),
          changes: selected.map((item, index) => ({
            journalId: item.id,
            expectedVersion: item.version,
            ...(edits[index].void
              ? { void: true }
              : {
                  replacement: {
                    ...item.facts,
                    categoryId: item.facts.refundOf
                      ? undefined
                      : item.facts.categoryId,
                    amount: edits[index].amount.trim(),
                    kind: item.kind,
                    effectiveAt: item.effectiveAt,
                    source: item.source,
                    externalId: item.externalId,
                  },
                }),
          })),
        },
      });
    } else if (voiding || correcting) {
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
          effectiveAt: refundTime
            ? `${refundTime.length === 16 ? refundTime + ":00" : refundTime}Z`
            : new Date().toISOString(),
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
          {kind === "changes" ? (
            <>
              <Alert severity="warning">
                These changes apply together and can affect later balances.
                Change each selected amount or mark the journal void. Earlier
                revisions remain available.
              </Alert>
              {selected.map((item, index) => {
                const edit = edits[index];
                const account = wallets[walletIds.indexOf(item.facts.walletId)];
                const update = (patch: Partial<typeof edit>) =>
                  setEdits((previous) =>
                    previous.map((value, i) =>
                      i === index ? { ...value, ...patch } : value,
                    ),
                  );
                const editable = [
                  "collection",
                  "expense",
                  "providerRefund",
                  "customerRefund",
                  "feeRecovery",
                ].includes(item.kind);
                return (
                  <Stack
                    spacing={1}
                    key={item.id}
                    sx={{ borderTop: 1, borderColor: "divider", pt: 1.5 }}
                  >
                    <Typography>
                      {item.kind} · {item.effectiveAt}
                    </Typography>
                    <Typography variant="body2">
                      Journal {item.id} · Version {item.version}
                    </Typography>
                    {item.facts.refundOf && (
                      <Typography variant="body2">
                        Linked to {item.facts.refundOf}
                      </Typography>
                    )}
                    {account.isError && (
                      <Alert
                        severity="error"
                        action={
                          <Button onClick={() => void account.refetch()}>
                            Retry
                          </Button>
                        }
                      >
                        Wallet unavailable.
                      </Alert>
                    )}
                    {account.data && (
                      <Typography>
                        {account.data.name} ({account.data.code}) ·{" "}
                        {account.data.currency}
                      </Typography>
                    )}
                    {review ? (
                      <Typography>
                        {item.facts.amount} {account.data?.currency} to{" "}
                        {edit.void
                          ? "void"
                          : `${edit.amount.trim()} ${account.data?.currency}`}
                      </Typography>
                    ) : (
                      <>
                        {editable && !edit.void && (
                          <TextField
                            required
                            label="Corrected amount"
                            value={edit.amount}
                            onChange={(event) =>
                              update({ amount: event.target.value })
                            }
                            slotProps={{
                              htmlInput: {
                                inputMode: "decimal",
                                "aria-label": `Amount for ${item.id}`,
                              },
                            }}
                          />
                        )}
                        <FormControlLabel
                          label={`Void this journal (${item.facts.amount} ${account.data?.currency ?? ""})`}
                          control={
                            <Checkbox
                              checked={edit.void}
                              onChange={(_, checked) =>
                                update({ void: checked })
                              }
                            />
                          }
                        />
                      </>
                    )}
                  </Stack>
                );
              })}
            </>
          ) : (
            <>
              <Typography>
                {journal.kind} · {journal.effectiveAt}
              </Typography>
              <Typography>
                Journal {journal.id} · Version {journal.version}
              </Typography>
              {wallet.data && (
                <Typography>
                  {wallet.data.name} ({wallet.data.code}) ·{" "}
                  {wallet.data.currency}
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
                  Voiding removes this journal from current balances and can
                  change later postings. Earlier revisions remain available.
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
                    This replaces the amount and can change later balances.
                    Fees, rate settings and the original date stay unchanged.
                  </Alert>
                  {wallet.isError && (
                    <Alert
                      severity="error"
                      action={
                        <Button onClick={() => void wallet.refetch()}>
                          Retry
                        </Button>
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
          ) : voiding || correcting || kind === "changes" ? (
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
              <TextField
                label="Refund time (UTC)"
                type="datetime-local"
                helperText="Leave blank to use the time you review this request."
                value={refundTime}
                onChange={(e) => setRefundTime(e.target.value)}
                slotProps={{
                  inputLabel: { shrink: true },
                  htmlInput: { step: 1 },
                }}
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
          {(needsReplay || review?.replay) && (
            <Alert severity="warning">
              Posting at this time will recalculate later balances and may
              change realised FX.
            </Alert>
          )}
          {(needsBackground || review?.background) && (
            <Alert severity="info">
              This request needs background processing. Published balances stay
              unchanged until the entire replay succeeds.
            </Alert>
          )}
          {save.isError && !needsReplay && !needsBackground && (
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
      <DialogActions sx={{ flexWrap: "wrap", rowGap: 1 }}>
        <Button disabled={save.isPending} onClick={dismiss}>
          {uncertain ? "Close for now" : "Cancel"}
        </Button>
        {review && !uncertain && kind === "changes" && (
          <Button
            disabled={save.isPending}
            onClick={() => {
              save.reset();
              setReview(null);
            }}
          >
            Edit
          </Button>
        )}
        {review ? (
          <Button
            variant="contained"
            color={
              voiding || edits.some((edit) => edit.void) ? "error" : "primary"
            }
            disabled={save.isPending}
            onClick={() => {
              const command = needsBackground
                ? { ...review, key: crypto.randomUUID(), background: true }
                : needsReplay
                  ? { ...review, key: crypto.randomUUID(), replay: true }
                  : review;
              setReview(command);
              save.mutate(command);
            }}
          >
            {uncertain
              ? "Retry"
              : needsBackground || review.background
                ? "changes" in review.body
                  ? "Queue correction"
                  : `Queue ${label}`
                : needsReplay || review.replay
                  ? "Post and recalculate"
                  : `Confirm ${label}`}
          </Button>
        ) : (
          <Button
            variant="contained"
            disabled={
              kind === "changes"
                ? !reason.trim() ||
                  wallets.some((account) => !account.data || account.isError) ||
                  edits.some(
                    (edit, i) =>
                      !edit.void &&
                      (!edit.amount.trim() ||
                        edit.amount.trim() === selected[i].facts.amount),
                  )
                : correcting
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
