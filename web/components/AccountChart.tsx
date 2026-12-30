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
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import { useRef, useState, type FormEvent } from "react";
import { useOrganisation } from "@/components/OrganisationBoundary";
import { AccountStatementDialog } from "@/components/AccountStatementDialog";
import { ApiError } from "@/lib/api";
import type {
  AccountResponse,
  CreateAccountRequest,
} from "@/lib/generated/api";
import { useApi } from "@/lib/use-api";

type Cursor = { after: string; revision: string | number };
type Action =
  { create: CreateAccountRequest } | { id: string; archive: boolean };

function message(error: unknown) {
  if (error instanceof ApiError)
    return Object.values(error.fieldErrors).flat().join(" ") || error.message;
  return "Could not reach the API. Check your connection and retry.";
}

export function AccountChart() {
  const { id, baseCurrency } = useOrganisation();
  const api = useApi();
  const admin = useAuth().orgRole === "org:admin";
  const client = useQueryClient();
  const key = ["accounts", id] as const;
  const chart = useInfiniteQuery({
    queryKey: key,
    initialPageParam: undefined as Cursor | undefined,
    queryFn: async ({ pageParam, signal }) =>
      (await api.accounts.listAccounts(id, pageParam, { signal })).data,
    getNextPageParam: (page) =>
      page.next ? { after: page.next, revision: page.revision } : undefined,
  });
  const accounts = chart.data?.pages.flatMap((page) => page.items) ?? [];
  const [editing, setEditing] = useState(false);
  const [statement, setStatement] = useState<AccountResponse | null>(null);
  const retry = useRef<{ body: string; key: string } | null>(null);
  const save = useMutation({
    mutationFn: async (action: Action) => {
      const body = JSON.stringify(action);
      if (retry.current?.body !== body)
        retry.current = { body, key: crypto.randomUUID() };
      const params = { headers: { "Idempotency-Key": retry.current.key } };
      if ("create" in action)
        return api.accounts.createAccount(id, action.create, params);
      return action.archive
        ? api.accounts.archiveAccount(id, action.id, params)
        : api.accounts.restoreAccount(id, action.id, params);
    },
    onSuccess: async () => {
      retry.current = null;
      setEditing(false);
      await client.invalidateQueries({ queryKey: key });
    },
  });
  return (
    <Stack spacing={2}>
      <Stack
        direction="row"
        sx={{
          alignItems: "center",
          justifyContent: "space-between",
          gap: 2,
          flexWrap: "wrap",
        }}
      >
        <Typography color="text.secondary">
          Book values in {baseCurrency}
        </Typography>
        {admin && (
          <Button
            variant="contained"
            disabled={save.isPending}
            onClick={() => {
              save.reset();
              setEditing(true);
            }}
          >
            New account
          </Button>
        )}
      </Stack>
      {chart.isPending && (
        <Typography role="status">Loading accounts…</Typography>
      )}
      {chart.isError && (
        <Alert
          severity="error"
          action={
            <Button onClick={() => void client.resetQueries({ queryKey: key })}>
              Reload
            </Button>
          }
        >
          {message(chart.error)}
        </Alert>
      )}
      {save.isError && !editing && (
        <Alert severity="error">{message(save.error)}</Alert>
      )}
      {chart.isSuccess && !accounts.length && (
        <Typography>No accounts yet.</Typography>
      )}
      <Box component="ul" sx={{ listStyle: "none", p: 0 }}>
        {accounts.map((account) => (
          <Box
            component="li"
            key={account.id}
            sx={{
              display: "grid",
              gridTemplateColumns: {
                xs: "minmax(0, 1fr)",
                sm: "minmax(0, 1fr) minmax(0, 1fr) 110px",
              },
              alignItems: "center",
              gap: 1.5,
              py: 2,
              borderTop: 1,
              borderColor: "divider",
              overflowWrap: "anywhere",
            }}
          >
            <Box>
              <Typography sx={{ fontWeight: 600 }}>
                {account.name}
                {account.archived && " (archived)"}
              </Typography>
              <Typography variant="body2" color="text.secondary">
                {account.code} · {account.classification} · {account.kind}
              </Typography>
              {account.kind !== "group" && (
                <Button
                  size="small"
                  sx={{ px: 0, textTransform: "none" }}
                  aria-label={`View statement for ${account.name}`}
                  onClick={() => setStatement(account)}
                >
                  View statement
                </Button>
              )}
            </Box>
            <Box
              sx={{
                textAlign: { sm: "right" },
                fontVariantNumeric: "tabular-nums",
              }}
            >
              {account.kind === "wallet" && (
                <>
                  <Typography>
                    {account.native} {account.currency}
                  </Typography>
                  <Typography variant="body2" color="text.secondary">
                    Book: {account.book} {baseCurrency}
                  </Typography>
                </>
              )}
            </Box>
            {admin && !account.code.startsWith("SYS-") && (
              <Button
                sx={{ justifySelf: { xs: "start", sm: "end" } }}
                disabled={save.isPending}
                aria-label={`${account.archived ? "Restore" : "Archive"} ${account.name}`}
                onClick={() =>
                  save.mutate({ id: account.id, archive: !account.archived })
                }
              >
                {account.archived ? "Restore" : "Archive"}
              </Button>
            )}
          </Box>
        ))}
      </Box>
      {chart.hasNextPage && (
        <Button
          disabled={chart.isFetching}
          onClick={() => void chart.fetchNextPage()}
        >
          Load more accounts
        </Button>
      )}
      {statement && (
        <AccountStatementDialog
          account={statement}
          onClose={() => setStatement(null)}
        />
      )}
      {editing && admin && (
        <AccountForm
          currency={baseCurrency}
          pending={save.isPending}
          error={save.error}
          onClose={() => {
            save.reset();
            setEditing(false);
          }}
          onSave={(create) => save.mutate({ create })}
        />
      )}
    </Stack>
  );
}

function AccountForm({
  currency,
  pending,
  error,
  onClose,
  onSave,
}: {
  currency: string;
  pending: boolean;
  error: unknown;
  onClose: () => void;
  onSave: (input: CreateAccountRequest) => void;
}) {
  const [kind, setKind] = useState("wallet");
  const [classification, setClassification] = useState("asset");
  const { id } = useOrganisation();
  const api = useApi();
  const groups = useQuery({
    queryKey: ["accounts", id, "parents"],
    queryFn: async ({ signal }) => {
      const eligible: AccountResponse[] = [];
      let cursor: Cursor | undefined;
      do {
        const page = await api.accounts.listAccounts(
          id,
          { ...cursor, limit: 100 },
          { signal },
        );
        eligible.push(
          ...page.data.items.filter((x) => !x.archived && x.kind === "group"),
        );
        cursor = page.data.next
          ? { after: page.data.next, revision: page.data.revision }
          : undefined;
      } while (cursor);
      return eligible;
    },
    gcTime: 0,
    refetchOnWindowFocus: false,
  });
  const parents =
    groups.data?.filter((x) => x.classification === classification) ?? [];
  const roles =
    classification === "income"
      ? ["sales"]
      : classification === "expense"
        ? ["costOfGoods", "processorFee", "fulfilmentFee"]
        : [];
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending || !groups.isSuccess) return;
    const data = new FormData(event.currentTarget);
    const field = (name: string) => String(data.get(name) ?? "").trim();
    onSave({
      kind,
      classification,
      code: field("code"),
      name: field("name"),
      currency: field("currency") || null,
      role: field("role") || null,
      parentId: field("parentId") || null,
    });
  }
  return (
    <Dialog
      open
      fullWidth
      maxWidth="xs"
      onClose={pending ? undefined : onClose}
      aria-labelledby="new-account"
    >
      <form onSubmit={submit}>
        <DialogTitle id="new-account">New account</DialogTitle>
        <DialogContent>
          <Stack spacing={2} sx={{ pt: 1 }}>
            <TextField
              autoFocus
              required
              label="Account code"
              name="code"
              disabled={pending}
            />
            <TextField
              required
              label="Account name"
              name="name"
              disabled={pending}
            />
            <TextField
              select
              label="Account type"
              value={kind}
              disabled={pending}
              onChange={(e) => {
                setKind(e.target.value);
                setClassification("asset");
              }}
            >
              <MenuItem value="wallet">Wallet</MenuItem>
              <MenuItem value="category">Category</MenuItem>
              <MenuItem value="group">Group</MenuItem>
            </TextField>
            {kind === "wallet" ? (
              <TextField
                key="currency"
                select
                name="currency"
                label="Currency"
                defaultValue={currency}
                disabled={pending}
              >
                {["XAF", "NGN", "USD", "EUR"].map((c) => (
                  <MenuItem key={c} value={c}>
                    {c}
                  </MenuItem>
                ))}
              </TextField>
            ) : (
              <TextField
                key="classification"
                select
                label="Classification"
                value={classification}
                disabled={pending}
                onChange={(e) => setClassification(e.target.value)}
              >
                {["asset", "liability", "equity", "income", "expense"].map(
                  (c) => (
                    <MenuItem key={c} value={c}>
                      {c}
                    </MenuItem>
                  ),
                )}
              </TextField>
            )}
            {kind === "category" && roles.length > 0 && (
              <TextField
                key={classification}
                select
                name="role"
                label="Reporting role"
                defaultValue=""
                disabled={pending}
              >
                <MenuItem value="">None</MenuItem>
                {roles.map((role) => (
                  <MenuItem key={role} value={role}>
                    {role.replace(/([A-Z])/g, " $1")}
                  </MenuItem>
                ))}
              </TextField>
            )}
            {groups.isPending && (
              <Typography role="status">Loading parent groups…</Typography>
            )}
            {groups.isError && (
              <Alert
                severity="error"
                action={
                  <Button onClick={() => void groups.refetch()}>Retry</Button>
                }
              >
                {message(groups.error)}
              </Alert>
            )}
            {parents.length > 0 && (
              <TextField
                key={`parent-${classification}`}
                select
                name="parentId"
                label="Parent group"
                defaultValue=""
                disabled={pending}
              >
                <MenuItem value="">None</MenuItem>
                {parents.map((parent) => (
                  <MenuItem key={parent.id} value={parent.id}>
                    {parent.name} ({parent.code})
                  </MenuItem>
                ))}
              </TextField>
            )}
            {error != null && <Alert severity="error">{message(error)}</Alert>}
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button disabled={pending} onClick={onClose}>
            Cancel
          </Button>
          <Button
            variant="contained"
            disabled={pending || !groups.isSuccess}
            type="submit"
          >
            Create account
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}
