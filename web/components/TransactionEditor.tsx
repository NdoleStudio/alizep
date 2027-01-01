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
                    {kinds[line.kind as keyof typeof kinds]} ·{" "}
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
                <Typography>
                  {append.reference} · {append.id}
                </Typography>
              ) : (
                <>
                  <TextField
                    required
                    label="Order reference"
                    value={reference}
                    onChange={(e) => setReference(e.target.value)}
                  />
                  <TextField
                    label="Group description"
                    value={description}
                    slotProps={{ htmlInput: { maxLength: 512 } }}
                    onChange={(e) => setDescription(e.target.value)}
                  />
                </>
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
    <Stack spacing={2} sx={{ borderTop: 1, borderColor: "divider", pt: 2 }}>
      {!linked && (
        <TextField
          select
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
          label="Effective time (ISO 8601)"
          helperText="Include Z or an explicit offset. Up to six fractional digits."
          value={line.effectiveAt}
          onChange={(e) => update({ ...line, effectiveAt: e.target.value })}
        />
      ) : (
        <TextField
          required
          type="datetime-local"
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
          value={line.destinationAmount ?? ""}
          onChange={(e) =>
            update({ ...line, destinationAmount: e.target.value })
          }
        />
      )}
      {foreign &&
        (opening ||
          (exchange && destination && destination.currency !== base)) && (
          <TextField
            required={!line.rate}
            label={`Base value in ${base}`}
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
      {foreign &&
        !opening &&
        (!exchange || (destination && destination.currency !== base)) && (
          <TextField
            label="Deal rate (optional)"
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
        value={line.notes ?? ""}
        slotProps={{ htmlInput: { maxLength: 512 } }}
        onChange={(e) =>
          update({ ...line, notes: e.target.value || undefined })
        }
      />
      <TextField
        label="Statement reference"
        value={line.statementReference ?? ""}
        onChange={(e) =>
          update({ ...line, statementReference: e.target.value || undefined })
        }
      />
      {line.fees?.map((fee, i) => (
        <Stack key={i} spacing={1}>
          <TextField
            select
            required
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
            onClick={() =>
              update({ ...line, fees: line.fees?.filter((_, j) => j !== i) })
            }
          >
            Remove fee
          </Button>
        </Stack>
      ))}
      {!opening && !linked && (
        <Button
          type="button"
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
    </Stack>
  );
}
