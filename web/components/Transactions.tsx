"use client";

import { useAuth } from "@clerk/react";
import {
  Alert,
  Box,
  Button,
  Checkbox,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  FormControlLabel,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { useInfiniteQuery, useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useApi } from "@/lib/use-api";
import { CorrectionProgress } from "@/components/CorrectionProgress";
import { useOrganisation } from "@/components/OrganisationBoundary";
import {
  TransactionEditor,
  eventLabel,
  transactionDialog,
  type Proposal,
} from "@/components/TransactionEditor";
import type {
  JournalGroupItem,
  JournalPostingResponse,
} from "@/lib/generated/api";
import {
  JournalActionDialog,
  type JournalAction,
} from "@/components/JournalActionDialog";

type Cursor = { after: string; revision: string | number };
type SelectedGroup = JournalGroupItem & { revision: Cursor["revision"] };

export function Transactions() {
  const { id, timeZone } = useOrganisation();
  const api = useApi();
  const admin = useAuth().orgRole === "org:admin";
  const [broad, setBroad] = useState(false);
  const [filter, setFilter] = useState<{ reference?: string; search?: string }>(
    {},
  );
  const [order, setOrder] = useState<"newest" | "oldest">("newest");
  const dates = new Intl.DateTimeFormat(undefined, {
    dateStyle: "medium",
    timeStyle: "medium",
    timeZone,
  });
  const [selected, setSelected] = useState<SelectedGroup | null>(null);
  const [editing, setEditing] = useState(false);
  const [append, setAppend] = useState<JournalGroupItem>();
  const [unresolved, setUnresolved] = useState<Proposal | null>(null);
  const [posted, setPosted] = useState<string | null>(null);
  const [action, setAction] = useState<JournalAction | null>(null);
  const [jobs, setJobs] = useState<string[]>([]);
  const [resumeKeys] = useState(() => new Map<string, string>());
  const track = (jobId: string) =>
    setJobs((items) => [jobId, ...items.filter((item) => item !== jobId)]);
  const history = useInfiniteQuery({
    queryKey: ["transactions", id, filter, order],
    initialPageParam: undefined as Cursor | undefined,
    queryFn: async ({ pageParam, signal }) =>
      (
        await api.journals.listJournalGroups(
          id,
          { ...filter, order, ...pageParam },
          { signal },
        )
      ).data,
    getNextPageParam: (page) =>
      page.next ? { after: page.next, revision: page.revision } : undefined,
  });
  return (
    <Stack spacing={2}>
      <Stack
        component="form"
        direction="row"
        sx={{ gap: 1.5, flexWrap: "wrap" }}
        onSubmit={(e) => {
          e.preventDefault();
          const term = String(new FormData(e.currentTarget).get("term")).trim();
          setFilter(
            !term ? {} : broad ? { search: term } : { reference: term },
          );
        }}
      >
        <TextField
          size="small"
          type="search"
          label={
            broad ? "Reference, description or account" : "Exact reference"
          }
          name="term"
          helperText={
            broad
              ? "Case-sensitive. Includes statement references and account codes or IDs."
              : undefined
          }
          sx={{ flex: "1 1 180px" }}
        />
        <FormControlLabel
          control={
            <Checkbox
              checked={broad}
              onChange={(_, checked) => setBroad(checked)}
            />
          }
          label="Broader search"
        />
        <Button type="submit" variant="outlined">
          Search
        </Button>
        <Button
          type="button"
          variant="outlined"
          onClick={() => setOrder(order === "newest" ? "oldest" : "newest")}
        >
          {order === "newest" ? "Newest first" : "Oldest first"}
        </Button>
        {admin && !action && (
          <Button
            variant="contained"
            onClick={() => {
              setPosted(null);
              if (!unresolved) setAppend(undefined);
              setEditing(true);
            }}
          >
            {unresolved ? "Resume posting" : "New transaction"}
          </Button>
        )}
      </Stack>
      {unresolved && !editing && (
        <Alert severity="warning" sx={{ overflowWrap: "anywhere" }}>
          Posting {unresolved.body.reference} is unconfirmed. Resume here before
          leaving this page to retry without duplicating it.
        </Alert>
      )}
      {posted && (
        <Alert severity="success" onClose={() => setPosted(null)}>
          Posted {posted}.
        </Alert>
      )}
      <Box component="details">
        <Typography component="summary" sx={{ cursor: "pointer" }}>
          Find a background correction
        </Typography>
        <Stack
          component="form"
          direction="row"
          sx={{ gap: 1, mt: 2, flexWrap: "wrap" }}
          onSubmit={(event) => {
            event.preventDefault();
            track(
              String(
                new FormData(event.currentTarget).get("job"),
              ).toLowerCase(),
            );
          }}
        >
          <TextField
            required
            name="job"
            size="small"
            label="Correction job ID"
            slotProps={{
              htmlInput: {
                pattern: "[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}",
              },
            }}
          />
          <Button type="submit">Check status</Button>
        </Stack>
      </Box>
      {jobs.map((job) => (
        <CorrectionProgress
          key={job}
          jobId={job}
          resumeKeys={resumeKeys}
          dismiss={() =>
            setJobs((items) => items.filter((item) => item !== job))
          }
        />
      ))}
      {history.isPending && (
        <Typography role="status">Loading transactions…</Typography>
      )}
      {history.isError && (
        <Alert
          severity="error"
          action={<Button onClick={() => void history.refetch()}>Retry</Button>}
        >
          Unable to load transactions.
        </Alert>
      )}
      {history.isSuccess && !history.data.pages[0].items.length && (
        <Typography>No transactions found.</Typography>
      )}
      {history.data?.pages
        .flatMap((p) =>
          p.items.map((item) => ({ ...item, revision: p.revision })),
        )
        .map((item) => (
          <Box
            key={item.id}
            sx={{
              borderTop: 1,
              borderColor: "divider",
              pt: 2,
              overflowWrap: "anywhere",
            }}
          >
            <Button
              sx={{ textTransform: "none", fontSize: "1rem", px: 0 }}
              onClick={() => setSelected(item)}
            >
              {item.reference}
            </Button>
            {item.effectiveAt && (
              <Typography variant="body2" color="text.secondary">
                <time dateTime={item.effectiveAt}>
                  {dates.format(new Date(item.effectiveAt))} · {timeZone}
                </time>
              </Typography>
            )}
            {item.description && (
              <Typography variant="body2" color="text.secondary">
                {item.description}
              </Typography>
            )}
          </Box>
        ))}
      {history.hasNextPage && (
        <Button
          disabled={history.isFetching}
          onClick={() => void history.fetchNextPage()}
        >
          Load more transactions
        </Button>
      )}
      {action && admin && (
        <JournalActionDialog
          action={action}
          onQueued={(job) => {
            setPosted(null);
            setAction(null);
            track(job.id);
          }}
          close={() => setAction(null)}
          onSuccess={(revision) => {
            setAction(null);
            setPosted(`${action.reference} · revision ${revision}`);
          }}
        />
      )}
      {selected && (
        <GroupDetails
          group={selected}
          append={
            admin && !unresolved && !action
              ? () => {
                  setAppend(selected);
                  setSelected(null);
                  setPosted(null);
                  setEditing(true);
                }
              : undefined
          }
          close={() => setSelected(null)}
          act={
            admin && !unresolved && !action
              ? (choice) => {
                  setSelected(null);
                  setAction(choice);
                }
              : undefined
          }
        />
      )}
      {editing && admin && (
        <TransactionEditor
          append={append}
          close={() => setEditing(false)}
          posted={setPosted}
          queued={(jobId) => {
            setPosted(null);
            track(jobId);
          }}
          unresolved={unresolved}
          retain={setUnresolved}
        />
      )}
    </Stack>
  );
}

function GroupDetails({
  group,
  append,
  close,
  act,
}: {
  group: SelectedGroup;
  append?: () => void;
  close: () => void;
  act?: (choice: JournalAction) => void;
}) {
  const { id, baseCurrency } = useOrganisation();
  const api = useApi();
  const [index, setIndex] = useState(0);
  const [chosen, setChosen] = useState<JournalPostingResponse[]>([]);
  const query = useQuery({
    queryKey: ["group", id, group.id, group.revision],
    queryFn: async ({ signal }) =>
      (
        await api.journals.getJournalGroup(
          id,
          group.id,
          { revision: group.revision },
          { signal },
        )
      ).data,
  });
  const journals = query.data?.journals ?? [];
  const journalId = journals[index];
  const detail = useQuery({
    queryKey: ["journal", id, journalId, group.revision],
    enabled: !!journalId,
    queryFn: async ({ signal }) =>
      (
        await api.journals.getJournal(
          id,
          journalId,
          { revision: group.revision },
          { signal },
        )
      ).data,
  });
  return (
    <Dialog
      open
      onClose={close}
      fullWidth
      maxWidth="sm"
      sx={transactionDialog}
      aria-labelledby="group-title"
    >
      <DialogTitle id="group-title" sx={{ overflowWrap: "anywhere" }}>
        {group.reference}
      </DialogTitle>
      <DialogContent dividers>
        {group.description && (
          <Typography sx={{ overflowWrap: "anywhere", mb: 1, fontWeight: 500 }}>
            {group.description}
          </Typography>
        )}
        {query.isError || detail.isError ? (
          <Alert severity="error">This journal is unavailable or voided.</Alert>
        ) : detail.isPending ? (
          <Typography role="status">Loading entries…</Typography>
        ) : (
          <Stack spacing={2} sx={{ overflowWrap: "anywhere" }}>
            <Typography variant="body2" color="text.secondary">
              {eventLabel(detail.data.kind)} · {detail.data.effectiveAt}
            </Typography>
            {detail.data.facts?.notes && (
              <Typography>Notes: {detail.data.facts.notes}</Typography>
            )}
            {act && detail.data.facts && (
              <Stack
                direction="row"
                sx={{ flexWrap: "wrap", gap: 1, alignItems: "center" }}
              >
                {journals.length > 1 && (
                  <FormControlLabel
                    label="Include in correction"
                    control={
                      <Checkbox
                        checked={chosen.some(
                          (item) => item.id === detail.data.id,
                        )}
                        disabled={
                          chosen.length >= 50 &&
                          !chosen.some((item) => item.id === detail.data.id)
                        }
                        onChange={(_, checked) => {
                          const journal = detail.data;
                          setChosen((items) =>
                            checked
                              ? [...items, journal]
                              : items.filter((item) => item.id !== journal.id),
                          );
                        }}
                      />
                    }
                  />
                )}
                {!chosen.length && (
                  <>
                    <Button
                      variant="outlined"
                      onClick={() =>
                        act({
                          kind: "changes",
                          journal: detail.data,
                          selected: [detail.data],
                          reference: group.reference,
                        })
                      }
                    >
                      Edit details
                    </Button>
                    {["expense", "collection"].includes(detail.data.kind) && (
                      <>
                        <Button
                          onClick={() =>
                            act({
                              kind: "correction",
                              journal: detail.data,
                              reference: group.reference,
                            })
                          }
                        >
                          Correct amount
                        </Button>
                        <Button
                          onClick={() =>
                            act({
                              kind: "refund",
                              journal: detail.data,
                              reference: group.reference,
                            })
                          }
                        >
                          Refund
                        </Button>
                      </>
                    )}
                    {detail.data.facts.fees.map((fee, i) => (
                      <Button
                        key={i}
                        onClick={() =>
                          act({
                            kind: "recovery",
                            feeIndex: i,
                            journal: detail.data,
                            reference: group.reference,
                          })
                        }
                      >
                        Recover fee {i + 1} ({fee.amount})
                      </Button>
                    ))}
                    <Button
                      color="error"
                      onClick={() =>
                        act({
                          kind: "void",
                          journal: detail.data,
                          reference: group.reference,
                        })
                      }
                    >
                      Void journal
                    </Button>
                  </>
                )}
              </Stack>
            )}
            {detail.data.entries.map((line) => (
              <Box
                key={line.ordinal}
                sx={{ borderTop: 1, borderColor: "divider", pt: 1 }}
              >
                <Typography variant="body2" color="text.secondary">
                  {line.accountId}
                </Typography>
                {line.statementReference && (
                  <Typography variant="body2" color="text.secondary">
                    {line.statementReference}
                  </Typography>
                )}
                <Stack
                  direction="row"
                  sx={{
                    flexWrap: "wrap",
                    justifyContent: "space-between",
                    alignItems: "baseline",
                    gap: 1,
                  }}
                >
                  <Typography sx={{ fontWeight: 500 }}>
                    {line.native} {line.currency}
                  </Typography>
                  <Typography variant="body2" color="text.secondary">
                    Book: {line.book} {baseCurrency}
                  </Typography>
                </Stack>
              </Box>
            ))}
          </Stack>
        )}
      </DialogContent>
      <DialogActions sx={{ flexWrap: "wrap", rowGap: 1 }}>
        {append && query.isSuccess && !chosen.length && (
          <Button onClick={append}>Append event</Button>
        )}
        {act && chosen.length > 0 && (
          <Button
            disabled={chosen.length < 2}
            onClick={() =>
              act({
                kind: "changes",
                journal: chosen[0],
                selected: chosen,
                reference: group.reference,
              })
            }
          >
            {chosen.length === 1
              ? "Select another journal"
              : `Correct ${chosen.length} journals`}
          </Button>
        )}
        {journals.length > 1 && (
          <>
            <Button disabled={!index} onClick={() => setIndex(index - 1)}>
              Previous
            </Button>
            <Typography>
              {index + 1} / {journals.length}
            </Typography>
            <Button
              disabled={index >= journals.length - 1}
              onClick={() => setIndex(index + 1)}
            >
              Next
            </Button>
          </>
        )}
        <Button onClick={close}>Close</Button>
      </DialogActions>
    </Dialog>
  );
}
