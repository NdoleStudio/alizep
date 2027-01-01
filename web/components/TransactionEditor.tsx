"use client";

import {
  Alert,
  Box,
  Button,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  MenuItem,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { useQuery, useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useOrganisation } from "@/components/OrganisationBoundary";
import { useApi } from "@/lib/use-api";
import { ApiError } from "@/lib/api";
import type {
  AccountResponse,
  CreateJournalGroupRequest,
  JournalRequest,
} from "@/lib/generated/api";

const kinds = {
  collection: "Collection",
  expense: "Expense",
  openingFunds: "Opening funds",
  openingDebt: "Opening debt",
  funding: "Funding",
  repayment: "Loan repayment",
  transfer: "Transfer",
  exchange: "Currency exchange",
};
const eventLabels: Record<string, string> = {
  ...kinds,
  customerRefund: "Customer refund",
  providerRefund: "Provider refund",
  feeRecovery: "Fee recovery",
};
export const eventLabel = (kind: string) => eventLabels[kind] ?? kind;
const amountField = {
  "& input": { textAlign: "right", fontVariantNumeric: "tabular-nums" },
};
export const transactionDialog = {
  "& .MuiDialog-paper": {
    m: { xs: 1.5, sm: 4 },
    width: { xs: "calc(100% - 24px)", sm: "calc(100% - 64px)" },
    maxHeight: { xs: "calc(100% - 24px)", sm: "calc(100% - 64px)" },
    borderRadius: 3,
    bgcolor: "background.paper",
    backgroundImage: "none",
    fontVariantNumeric: "tabular-nums",
  },
  "& .MuiDialogTitle-root": { px: { xs: 2, sm: 3 }, overflowWrap: "anywhere" },
  "& .MuiDialogContent-root": { px: { xs: 2, sm: 3 } },
  "& .MuiDialogActions-root": { px: 2, py: 1.5 },
  "& .MuiButton-root": {
    textTransform: "none",
    borderRadius: 2,
    minHeight: 40,
  },
  "& .MuiOutlinedInput-root": { borderRadius: 2 },
  "& .MuiButton-root.Mui-focusVisible": {
    outline: "2px solid",
    outlineColor: "primary.main",
    outlineOffset: 2,
  },
};

const fields = {
  display: "grid",
  gridTemplateColumns: {
    xs: "minmax(0, 1fr)",
    sm: "repeat(2, minmax(0, 1fr))",
  },
  gap: 2,
  alignItems: "start",
  "& > *": { minWidth: 0 },
};

export type Proposal = {
  body: CreateJournalGroupRequest;
  appendId?: string;
  key: string;
  replay?: boolean;
  background?: boolean;
};
const event = (): JournalRequest => ({
  kind: "collection",
  walletId: "",
  amount: "",
  effectiveAt: `${new Date().toISOString().slice(0, 19)}Z`,
});

export function TransactionEditor({
  append,
  close,
  posted,
  queued,
  unresolved,
  retain,
}: {
  append?: { id: string; reference: string };
  close: () => void;
  posted: (reference: string) => void;
  queued: (jobId: string) => void;
  unresolved: Proposal | null;
  retain: (proposal: Proposal | null) => void;
}) {
  const { id, baseCurrency } = useOrganisation();
  const api = useApi();
  const client = useQueryClient();
  const [reference, setReference] = useState(append?.reference ?? "");
  const [description, setDescription] = useState("");
  const [events, setEvents] = useState<JournalRequest[]>(() => [event()]);
  const [review, setReview] = useState<Proposal | null>(unresolved);
  const uncertain = unresolved !== null;
  const chart = usePostingChart();
  const save = useMutation({
    mutationFn: async (proposal: Proposal) => {
      const params = { headers: { "Idempotency-Key": proposal.key } };
      const replay = proposal.replay ? { replay: true } : undefined;
      const { appendId, body } = proposal;
      const { data } = appendId
        ? proposal.background
          ? await api.journals.queueHistoricalAppend(
              id,
              appendId,
              body.journals[0],
              params,
            )
          : await api.journals.appendJournal(
              id,
              appendId,
              body.journals[0],
              replay,
              params,
            )
        : proposal.background
          ? await api.journals.queueHistoricalGroup(id, body, params)
          : await api.journals.createJournalGroup(id, body, replay, params);
      if (
        typeof data?.id !== "string" ||
        !data.id.trim() ||
        (proposal.background &&
          (!("sourceRevision" in data) ||
            data.sourceRevision == null ||
            typeof data.groupId !== "string" ||
            !data.groupId.trim() ||
            (appendId && data.groupId !== appendId))) ||
        (!proposal.background &&
          (!("revision" in data) ||
            !data.revision ||
            (appendId && data.id !== appendId))) ||
        !Array.isArray(data.journals) ||
        data.journals.length !== proposal.body.journals.length ||
        !data.journals.every((id) => typeof id === "string" && id.trim())
      )
        throw new Error("Incomplete journal receipt");
      return data;
    },
    onError: (error, proposal) => {
      if (
        error instanceof ApiError &&
        ((error.status === 409 &&
          [
            "replay_required",
            "replay_requires_background",
            "stale_revision",
          ].includes(error.code ?? "")) ||
          (proposal.background &&
            error.status === 503 &&
            error.code === "jobs_unavailable"))
      ) {
        retain(null);
        return;
      }
      // A later rejection cannot disprove an earlier commit whose receipt was lost.
      if (
        !(error instanceof ApiError) ||
        error.status < 400 ||
        error.status >= 500 ||
        error.status === 408
      )
        retain(proposal);
    },
    onSuccess: (data, proposal) => {
      retain(null);
      if (proposal.background) {
        queued(data.id);
        close();
        return;
      }
      for (const name of [
        "accounts",
        "transactions",
        "group",
        "monthly",
        "statement",
        "journal",
        "daily",
        "report-job",
      ])
        void client.invalidateQueries({ queryKey: [name, id] });
      posted(proposal.body.reference);
      close();
    },
  });
  const accounts = chart.data?.filter((account) => !account.archived) ?? [];
  const requiresBackground =
    !uncertain &&
    review?.replay &&
    !review.background &&
    save.error instanceof ApiError &&
    save.error.status === 409 &&
    save.error.code === "replay_requires_background";
  const requiresReplay =
    !uncertain &&
    !review?.replay &&
    save.error instanceof ApiError &&
    save.error.status === 409 &&
    save.error.code === "replay_required";
  const account = (key?: string | null) => accounts.find((x) => x.id === key);
  return (
    <Dialog
      open
      fullWidth
      maxWidth="sm"
      sx={transactionDialog}
      onClose={save.isPending || uncertain ? undefined : close}
      aria-labelledby="transaction-title"
    >
      <DialogTitle id="transaction-title">
        {review
          ? "Review transaction"
          : append
            ? "Append event"
            : "New transaction"}
      </DialogTitle>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          if (!review && chart.isSuccess && reference.trim())
            setReview({
              appendId: append?.id,
              body: {
                reference: reference.trim(),
                description: description.trim() || undefined,
                journals: events,
              },
              key: crypto.randomUUID(),
            });
        }}
        style={{ display: "flex", flexDirection: "column", minHeight: 0 }}
      >
        <DialogContent dividers>
          {!review && chart.isPending ? (
            <Typography role="status">Loading accounts…</Typography>
          ) : !review && chart.isError ? (
            <Alert
              severity="error"
              action={
                <Button onClick={() => void chart.refetch()}>Retry</Button>
              }
            >
              Unable to load accounts.
            </Alert>
          ) : !review && !accounts.some((x) => x.kind === "wallet") ? (
            <Alert severity="info">
              Create an active wallet in Accounts first.
            </Alert>
          ) : review ? (
            <Stack spacing={2} sx={{ overflowWrap: "anywhere" }}>
              <Typography variant="h2">{review.body.reference}</Typography>
              {review.appendId && (
                <Typography>Append to group {review.appendId}</Typography>
              )}
              {review.body.description && (
                <Typography>{review.body.description}</Typography>
              )}
              {review.body.journals.map((line, i) => (
                <Box
                  key={i}
                  sx={{ borderTop: 1, borderColor: "divider", pt: 1 }}
                >
                  <Typography>
                    {eventLabel(line.kind)} ·{" "}
                    {account(line.walletId)?.name ?? line.walletId} (
                    {account(line.walletId)?.code})
                  </Typography>
                  <Typography>
                    {line.amount} {account(line.walletId)?.currency}
                  </Typography>
                  {line.categoryId && (
                    <Typography>
                      Category:{" "}
                      {account(line.categoryId)?.name ?? line.categoryId} (
                      {account(line.categoryId)?.code})
                    </Typography>
                  )}
                  {line.destinationWalletId && (
                    <Typography>
                      To:{" "}
                      {account(line.destinationWalletId)?.name ??
                        line.destinationWalletId}{" "}
                      ({account(line.destinationWalletId)?.code}) ·{" "}
                      {line.destinationAmount ?? line.amount}{" "}
                      {account(line.destinationWalletId)?.currency}
                    </Typography>
                  )}
                  {line.rate && <Typography>Rate: {line.rate}</Typography>}
                  {line.baseValue && (
                    <Typography>
                      Base value: {line.baseValue} {baseCurrency}
                    </Typography>
                  )}
                  {line.fees?.map((fee, i) => (
                    <Typography key={i}>
                      Fee: {fee.amount} {account(line.walletId)?.currency} ·{" "}
                      {account(fee.categoryId)?.code ?? fee.categoryId}{" "}
                      {fee.statementReference}
                    </Typography>
                  ))}
                  {line.notes && <Typography>Notes: {line.notes}</Typography>}
                  <Typography color="text.secondary" variant="body2">
                    {line.effectiveAt} {line.statementReference}
                  </Typography>
                </Box>
              ))}
              {(requiresReplay || review.replay) && (
                <Alert severity="warning">
                  This transaction predates existing activity. Posting it will
                  recalculate later balances and may change realised FX.
                </Alert>
              )}
              {(requiresBackground || review.background) && (
                <Alert severity="info">
                  This transaction needs background processing. Published
                  balances stay unchanged until replay succeeds.
                </Alert>
              )}
              {save.isError && !requiresReplay && !requiresBackground && (
                <Alert severity="error">
                  {uncertain
                    ? "Posting could not be confirmed. Retry this request without re-entering it."
                    : save.error instanceof ApiError
                      ? Object.values(save.error.fieldErrors)
                          .flat()
                          .join(" ") || save.error.message
                      : "Unable to post."}
                </Alert>
              )}
            </Stack>
          ) : (
            <Stack spacing={2} sx={{ pt: 1 }}>
              {append ? (
                <Box sx={{ overflowWrap: "anywhere" }}>
                  <Typography sx={{ fontWeight: 500 }}>
                    {append.reference}
                  </Typography>
                  <Typography variant="body2" color="text.secondary">
                    Group {append.id}
                  </Typography>
                </Box>
              ) : (
                <Box sx={fields}>
                  <TextField
                    size="small"
                    required
                    label="Order reference"
                    value={reference}
                    onChange={(e) => setReference(e.target.value)}
                  />
                  <TextField
                    size="small"
                    label="Group description"
                    value={description}
                    slotProps={{ htmlInput: { maxLength: 512 } }}
                    onChange={(e) => setDescription(e.target.value)}
                  />
                </Box>
              )}
              {events.map((line, index) => (
                <EventForm
                  key={index}
                  accounts={accounts}
                  base={baseCurrency}
                  line={line}
                  update={(next) =>
                    setEvents(
                      events.map((item, i) => (i === index ? next : item)),
                    )
                  }
                />
              ))}
              {!append && (
                <Stack direction="row">
                  <Button
                    type="button"
                    disabled={events.length >= 50}
                    onClick={() => setEvents([...events, event()])}
                  >
                    Add event
                  </Button>
                  {events.length > 1 && (
                    <Button
                      type="button"
                      onClick={() => setEvents(events.slice(0, -1))}
                    >
                      Remove last event
                    </Button>
                  )}
                </Stack>
              )}
            </Stack>
          )}
        </DialogContent>
        <DialogActions sx={{ flexWrap: "wrap" }}>
          <Button type="button" disabled={save.isPending} onClick={close}>
            {uncertain ? "Close without retry" : "Cancel"}
          </Button>
          {review ? (
            <>
              {!uncertain && (
                <Button
                  type="button"
                  disabled={save.isPending}
                  onClick={() => {
                    save.reset();
                    setReview(null);
                  }}
                >
                  Edit
                </Button>
              )}
              <Button
                type="button"
                disabled={save.isPending}
                variant="contained"
                onClick={() => {
                  const proposal = requiresBackground
                    ? { ...review, key: crypto.randomUUID(), background: true }
                    : requiresReplay
                      ? { ...review, key: crypto.randomUUID(), replay: true }
                      : review;
                  setReview(proposal);
                  save.mutate(proposal);
                }}
              >
                {uncertain
                  ? "Retry posting"
                  : requiresBackground || review.background
                    ? "Queue transaction"
                    : requiresReplay || review.replay
                      ? "Post and recalculate"
                      : "Post transaction"}
              </Button>
            </>
          ) : (
            <Button
              type="submit"
              variant="contained"
              disabled={!reference.trim() || !chart.isSuccess}
            >
              Review transaction
            </Button>
          )}
        </DialogActions>
      </form>
    </Dialog>
  );
}

export function usePostingChart(enabled = true) {
  const { id } = useOrganisation();
  const api = useApi();
  return useQuery({
    queryKey: ["accounts", id, "posting"],
    enabled,
    refetchOnWindowFocus: false,
    gcTime: 0,
    queryFn: async ({ signal }) => {
      const rows: AccountResponse[] = [];
      let cursor: { after: string; revision: string | number } | undefined;
      do {
        const page = await api.accounts.listAccounts(
          id,
          { ...cursor, limit: 100 },
          { signal },
        );
        rows.push(
          ...page.data.items.filter(
            (x) => x.kind !== "group" && !x.code.startsWith("SYS-"),
          ),
        );
        cursor = page.data.next
          ? { after: page.data.next, revision: page.data.revision }
          : undefined;
      } while (cursor);
      return rows;
    },
  });
}

export function EventForm({
  line,
  correcting = false,
  accounts,
  base,
  update,
}: {
  line: JournalRequest;
  correcting?: boolean;
  accounts: AccountResponse[];
  base: string;
  update: (line: JournalRequest) => void;
}) {
  const wallet = accounts.find((x) => x.id === line.walletId);
  const destination = accounts.find((x) => x.id === line.destinationWalletId);
  const opening = line.kind === "openingFunds" || line.kind === "openingDebt";
  const exchange = line.kind === "exchange";
  const move = exchange || line.kind === "transfer";
  const foreign = !!wallet && wallet.currency !== base;
  const needsConsideration =
    foreign &&
    (opening || (exchange && !!destination && destination.currency !== base));
  const linked = !!line.refundOf;
  const categories =
    line.kind === "funding"
      ? ["equity", "liability"]
      : line.kind === "repayment"
        ? ["liability"]
        : line.kind === "collection"
          ? ["income"]
          : ["expense"];
  const options = (rows: AccountResponse[]) =>
    rows.map((x) => (
      <MenuItem key={x.id} value={x.id} disabled={x.archived}>
        {x.name} ({x.code}) {x.kind === "wallet" && x.currency}
        {x.archived && " (archived)"}
      </MenuItem>
    ));
  return (
    <Box sx={{ ...fields, borderTop: 1, borderColor: "divider", pt: 2 }}>
      {!linked && (
        <TextField
          select
          size="small"
          label="Event"
          value={line.kind}
          onChange={(e) =>
            update({
              ...event(),
              kind: e.target.value,
              effectiveAt: line.effectiveAt,
              source: line.source,
              externalId: line.externalId,
              notes: line.notes,
              statementReference: line.statementReference,
            })
          }
        >
          {Object.entries(kinds).map(([value, label]) => (
            <MenuItem key={value} value={value}>
              {label}
            </MenuItem>
          ))}
        </TextField>
      )}
      {correcting ? (
        <TextField
          required
          size="small"
          label="Effective time (ISO 8601)"
          helperText="Use Z or a UTC offset, up to 6 fractional digits"
          value={line.effectiveAt}
          onChange={(e) => update({ ...line, effectiveAt: e.target.value })}
        />
      ) : (
        <TextField
          required
          type="datetime-local"
          size="small"
          label="Effective time (UTC)"
          value={line.effectiveAt.slice(0, 19)}
          slotProps={{ inputLabel: { shrink: true }, htmlInput: { step: 1 } }}
          onChange={(e) => {
            const value = e.target.value;
            update({
              ...line,
              effectiveAt: value
                ? `${value.length === 16 ? value + ":00" : value}Z`
                : "",
            });
          }}
        />
      )}
      <TextField
        select
        required
        label="Wallet"
        size="small"
        value={line.walletId}
        onChange={(e) =>
          update({
            ...line,
            walletId: e.target.value,
            destinationWalletId: undefined,
            rate: undefined,
            baseValue: undefined,
          })
        }
      >
        {options(accounts.filter((x) => x.kind === "wallet"))}
      </TextField>
      <TextField
        label={`Amount ${wallet?.currency ?? ""}`}
        size="small"
        sx={amountField}
        required
        value={line.amount}
        slotProps={{ htmlInput: { inputMode: "decimal" } }}
        onChange={(e) => update({ ...line, amount: e.target.value })}
      />
      {!opening && !move && !linked && (
        <TextField
          select
          required
          label="Category"
          size="small"
          sx={{ gridColumn: "1 / -1" }}
          value={line.categoryId ?? ""}
          onChange={(e) => update({ ...line, categoryId: e.target.value })}
        >
          {options(
            accounts.filter(
              (x) =>
                x.kind === "category" && categories.includes(x.classification),
            ),
          )}
        </TextField>
      )}
      {move && (
        <TextField
          select
          required
          label="Destination"
          size="small"
          value={line.destinationWalletId ?? ""}
          onChange={(e) =>
            update({
              ...line,
              destinationWalletId: e.target.value,
              baseValue: undefined,
              rate: undefined,
            })
          }
        >
          {options(
            accounts.filter(
              (x) =>
                x.kind === "wallet" &&
                x.id !== line.walletId &&
                !!wallet &&
                (x.currency !== wallet.currency) === exchange,
            ),
          )}
        </TextField>
      )}
      {exchange && (
        <TextField
          required
          label={`Received ${destination?.currency ?? ""}`}
          sx={amountField}
          size="small"
          value={line.destinationAmount ?? ""}
          onChange={(e) =>
            update({ ...line, destinationAmount: e.target.value })
          }
        />
      )}
      {(needsConsideration || (correcting && (opening || exchange))) && (
        <TextField
          required={needsConsideration && !line.rate}
          label={`Base value in ${base}`}
          sx={amountField}
          size="small"
          helperText={
            needsConsideration
              ? undefined
              : `Optional. Leave blank to use the ${base} amount.`
          }
          value={line.baseValue ?? ""}
          onChange={(e) =>
            update({
              ...line,
              baseValue: e.target.value || undefined,
              rate: undefined,
            })
          }
        />
      )}
      {foreign && !opening && (!exchange || needsConsideration) && (
        <TextField
          label="Deal rate (optional)"
          sx={amountField}
          size="small"
          helperText={
            exchange
              ? "Enter either a base value or a source rate."
              : "Leave blank to use the applicable schedule when needed."
          }
          value={line.rate ?? ""}
          onChange={(e) =>
            update({
              ...line,
              rate: e.target.value || undefined,
              baseValue: undefined,
            })
          }
        />
      )}
      <TextField
        label="Notes"
        size="small"
        value={line.notes ?? ""}
        slotProps={{ htmlInput: { maxLength: 512 } }}
        onChange={(e) =>
          update({ ...line, notes: e.target.value || undefined })
        }
      />
      <TextField
        label="Statement reference"
        size="small"
        value={line.statementReference ?? ""}
        onChange={(e) =>
          update({ ...line, statementReference: e.target.value || undefined })
        }
      />
      {line.fees?.map((fee, i) => (
        <Box
          key={i}
          sx={{
            ...fields,
            gridColumn: "1 / -1",
            borderTop: 1,
            borderColor: "divider",
            pt: 1.5,
          }}
        >
          <Typography
            variant="body2"
            color="text.secondary"
            sx={{ gridColumn: "1 / -1" }}
          >
            Fee {i + 1}
          </Typography>
          <TextField
            select
            required
            size="small"
            label="Fee category"
            value={fee.categoryId}
            onChange={(e) =>
              update({
                ...line,
                fees: line.fees?.map((x, j) =>
                  i === j ? { ...x, categoryId: e.target.value } : x,
                ),
              })
            }
          >
            {options(
              accounts.filter(
                (x) => x.kind === "category" && x.classification === "expense",
              ),
            )}
          </TextField>
          <TextField
            required
            label="Fee amount"
            size="small"
            sx={amountField}
            value={fee.amount}
            onChange={(e) =>
              update({
                ...line,
                fees: line.fees?.map((x, j) =>
                  i === j ? { ...x, amount: e.target.value } : x,
                ),
              })
            }
          />
          <TextField
            label="Fee statement reference"
            size="small"
            value={fee.statementReference ?? ""}
            slotProps={{ htmlInput: { maxLength: 128 } }}
            onChange={(e) =>
              update({
                ...line,
                fees: line.fees?.map((x, j) =>
                  i === j
                    ? { ...x, statementReference: e.target.value || undefined }
                    : x,
                ),
              })
            }
          />
          <Button
            type="button"
            color="inherit"
            sx={{ justifySelf: "end", color: "text.secondary" }}
            onClick={() =>
              update({ ...line, fees: line.fees?.filter((_, j) => j !== i) })
            }
          >
            Remove fee
          </Button>
        </Box>
      ))}
      {!opening && !linked && (
        <Button
          type="button"
          sx={{ justifySelf: "start" }}
          disabled={(line.fees?.length ?? 0) >= 16}
          onClick={() =>
            update({
              ...line,
              fees: [...(line.fees ?? []), { amount: "", categoryId: "" }],
            })
          }
        >
          Add fee
        </Button>
      )}
    </Box>
  );
}
