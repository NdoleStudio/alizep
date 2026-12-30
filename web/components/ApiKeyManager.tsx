"use client";

import { useAuth } from "@clerk/react";
import {
  Alert,
  Box,
  Button,
  Checkbox,
  Dialog,
  DialogActions,
  DialogContent,
  DialogContentText,
  DialogTitle,
  FormControl,
  FormControlLabel,
  FormGroup,
  FormHelperText,
  FormLabel,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { ApiError } from "@/lib/api";
import type { ApiKeySummary } from "@/lib/generated/api";
import { useApi } from "@/lib/use-api";

export function ApiKeyManager({ organisationId }: { organisationId: string }) {
  const { isLoaded, isSignedIn, userId, sessionId, orgId, orgRole } = useAuth();
  const scope = JSON.stringify([
    organisationId,
    isLoaded,
    isSignedIn,
    userId,
    sessionId,
    orgId,
    orgRole,
  ]);
  if (!isLoaded || !isSignedIn || !userId || !orgId || !organisationId)
    return null;
  if (orgRole !== "org:admin")
    return (
      <Typography color="text.secondary">
        Only organisation admins can manage integration keys.
      </Typography>
    );
  // Remount synchronously, even if a caller changes organisation without replacing Providers.
  return (
    <ScopedKeyManager
      key={scope}
      scope={scope}
      organisationId={organisationId}
    />
  );
}

function ScopedKeyManager({
  organisationId,
  scope,
}: {
  organisationId: string;
  scope: string;
}) {
  const api = useApi();
  const client = useQueryClient();
  const queryKey = ["api-keys", scope];
  const list = useQuery({
    queryKey,
    queryFn: async ({ signal }) => {
      const { data } = await api.apiKeys.listApiKeys(organisationId, {
        signal,
        cache: "no-store",
      });
      // Cache metadata only, even if an unexpected extra property appears in a response.
      return data.map(({ id, name, scopes, createdAt, revokedAt }) => ({
        id,
        name,
        scopes,
        createdAt,
        revokedAt,
      }));
    },
  });
  const [name, setName] = useState("");
  const [scopes, setScopes] = useState<string[]>([]);
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [createError, setCreateError] = useState(false);
  const [revokeError, setRevokeError] = useState(false);
  const [pending, setPending] = useState(false);
  const [confirmation, setConfirmation] = useState<ApiKeySummary | null>(null);
  const [createdKey, setCreatedKey] = useState<{
    scope: string;
    id: string;
    token: string;
  } | null>(null);
  const [copyStatus, setCopyStatus] = useState<"copied" | "failed" | null>(
    null,
  );
  const [copying, setCopying] = useState(false);
  const operation = useRef<AbortController | null>(null);
  const cancelButton = useRef<HTMLButtonElement>(null);
  const mounted = useRef(false);
  const secretVersion = useRef(0);
  const newKey = createdKey?.scope === scope ? createdKey : null;

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      operation.current?.abort();
    };
  }, []);

  function dismiss() {
    secretVersion.current++;
    setCreatedKey(null);
    setCopyStatus(null);
    setCopying(false);
  }
  function begin() {
    if (operation.current) return null;
    const controller = new AbortController();
    operation.current = controller;
    setPending(true);
    return controller;
  }
  function finish(controller: AbortController) {
    if (!mounted.current || controller.signal.aborted) return;
    operation.current = null;
    setPending(false);
  }
  function refresh() {
    void client.invalidateQueries({ queryKey });
  }
  async function create(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (operation.current) return;
    const fields: Record<string, string[]> = {};
    if (!name.trim() || name.trim().length > 100)
      fields.name = ["Use a name of 1 to 100 characters."];
    if (scopes.length === 0) fields.scopes = ["Select at least one scope."];
    setErrors(fields);
    setCreateError(false);
    if (Object.keys(fields).length) return;
    const controller = begin();
    if (!controller) return;
    dismiss();
    try {
      // Deliberately not a Query mutation: the raw response must never enter its cache.
      const { data } = await api.apiKeys.createApiKey(
        organisationId,
        { name: name.trim(), scopes },
        { signal: controller.signal, cache: "no-store" },
      );
      if (!mounted.current || controller.signal.aborted) return;
      if (
        !data ||
        typeof data.token !== "string" ||
        !data.token.trim() ||
        typeof data.key?.id !== "string" ||
        !data.key.id
      )
        throw new Error("Invalid key response");
      setCreatedKey({ scope, id: data.key.id, token: data.token });
      setName("");
      setScopes([]);
      refresh();
    } catch (error) {
      if (!mounted.current || controller.signal.aborted) return;
      setCreateError(true);
      if (error instanceof ApiError) setErrors(error.fieldErrors);
    } finally {
      finish(controller);
    }
  }
  async function revoke() {
    if (!confirmation) return;
    const controller = begin();
    if (!controller) return;
    setRevokeError(false);
    try {
      await api.apiKeys.revokeApiKey(organisationId, confirmation.id, {
        signal: controller.signal,
        cache: "no-store",
      });
      if (!mounted.current || controller.signal.aborted) return;
      if (newKey?.id === confirmation.id) dismiss();
      setConfirmation(null);
      refresh();
    } catch {
      if (mounted.current && !controller.signal.aborted) setRevokeError(true);
    } finally {
      finish(controller);
    }
  }
  async function copy() {
    if (!newKey || copying) return;
    const version = secretVersion.current;
    setCopying(true);
    setCopyStatus(null);
    try {
      await navigator.clipboard.writeText(newKey.token);
      if (mounted.current && version === secretVersion.current)
        setCopyStatus("copied");
    } catch {
      if (mounted.current && version === secretVersion.current)
        setCopyStatus("failed");
    } finally {
      if (mounted.current && version === secretVersion.current)
        setCopying(false);
    }
  }
  return (
    <Stack spacing={3}>
      <Typography color="text.secondary">
        Keys grant access to this organisation only. Read and write scopes are
        independent. Financial operations are not available in this foundation.
      </Typography>
      {newKey && (
        <Stack spacing={2}>
          <Typography role="status">
            Copy this key now. It will not be shown again.
          </Typography>
          <TextField
            label="New API key"
            value={newKey.token}
            fullWidth
            slotProps={{ input: { readOnly: true } }}
          />
          <Stack
            direction="row"
            spacing={1}
            useFlexGap
            sx={{ flexWrap: "wrap" }}
          >
            <Button onClick={() => void copy()} disabled={copying}>
              Copy key
            </Button>
            <Button onClick={dismiss}>Dismiss key</Button>
          </Stack>
          {copyStatus === "copied" && (
            <Typography role="status">Key copied.</Typography>
          )}
          {copyStatus === "failed" && (
            <Alert severity="error">
              Could not copy. Select the key and copy it manually.
            </Alert>
          )}
        </Stack>
      )}
      <Box component="form" noValidate onSubmit={(event) => void create(event)}>
        <Stack spacing={2}>
          <Typography
            component="h3"
            variant="subtitle1"
            sx={{ fontWeight: 600 }}
          >
            Create integration key
          </Typography>
          {createError && (
            <Alert severity="error">
              Unable to create API key. Check the fields and your connection.
              Creation is not retried automatically; if the response was lost,
              refresh the list and revoke any unwanted key before trying again.
            </Alert>
          )}
          <TextField
            label="Key name"
            value={name}
            required
            disabled={pending}
            onChange={(event) => setName(event.target.value)}
            error={Boolean(errors.name?.length)}
            helperText={errors.name?.join(" ")}
            slotProps={{ htmlInput: { maxLength: 100 } }}
          />
          <FormControl
            component="fieldset"
            error={Boolean(errors.scopes?.length)}
            disabled={pending}
            aria-describedby="key-scope-help"
          >
            <FormLabel component="legend">
              Key scopes (select at least one)
            </FormLabel>
            <FormGroup>
              {[
                ["financial:read", "Read financial data"],
                ["financial:write", "Write financial data"],
              ].map(([value, label]) => (
                <FormControlLabel
                  key={value}
                  label={label}
                  control={
                    <Checkbox
                      checked={scopes.includes(value)}
                      onChange={(_, checked) => {
                        setScopes((current) =>
                          checked
                            ? [...current, value]
                            : current.filter((item) => item !== value),
                        );
                      }}
                    />
                  }
                />
              ))}
            </FormGroup>
            <FormHelperText id="key-scope-help">
              {errors.scopes?.join(" ") ??
                "Write does not include read access."}
            </FormHelperText>
          </FormControl>
          {Object.entries(errors)
            .filter(([field]) => field !== "name" && field !== "scopes")
            .map(([field, messages]) => (
              <Alert key={field} severity="error">
                {messages.join(" ")}
              </Alert>
            ))}
          <Button
            type="submit"
            variant="contained"
            disabled={pending}
            sx={{ alignSelf: "flex-start" }}
          >
            Create API key
          </Button>
          {pending && <Typography role="status">Saving key change…</Typography>}
        </Stack>
      </Box>
      <Stack spacing={2}>
        <Typography component="h3" variant="subtitle1" sx={{ fontWeight: 600 }}>
          Key history
        </Typography>
        {list.isPending && (
          <Typography role="status">Loading integration keys…</Typography>
        )}
        {list.error && (
          <Alert
            severity="error"
            action={
              <Button
                onClick={() => void list.refetch()}
                disabled={list.isFetching}
              >
                Retry key list
              </Button>
            }
          >
            Unable to load integration keys. Your key history may be out of
            date.
          </Alert>
        )}
        {list.data?.length === 0 && !list.error && (
          <Typography>No integration keys yet.</Typography>
        )}
        {list.data?.map((item) => (
          <Stack
            key={item.id}
            spacing={1}
            sx={{
              borderBottom: 1,
              borderColor: "divider",
              pb: 2,
              overflowWrap: "anywhere",
            }}
          >
            <Typography sx={{ fontWeight: 600 }}>{item.name}</Typography>
            <Typography color="text.secondary">
              Scopes: {item.scopes.join(", ")}
            </Typography>
            <Typography color="text.secondary">
              Created: {new Date(item.createdAt).toLocaleString()}
            </Typography>
            <Typography>{item.revokedAt ? "Revoked" : "Active"}</Typography>
            {item.revokedAt ? (
              <Typography color="text.secondary">
                Revoked: {new Date(item.revokedAt).toLocaleString()}
              </Typography>
            ) : (
              <Button
                aria-label={`Revoke ${item.name}`}
                color="error"
                disabled={pending}
                sx={{ alignSelf: "flex-start" }}
                onClick={() => {
                  setRevokeError(false);
                  setConfirmation(item);
                }}
              >
                Revoke
              </Button>
            )}
          </Stack>
        ))}
      </Stack>
      <Dialog
        open={Boolean(confirmation)}
        onClose={() => {
          if (!pending) setConfirmation(null);
        }}
        slotProps={{
          transition: { onEntered: () => cancelButton.current?.focus() },
        }}
        aria-labelledby="revoke-key-title"
        aria-describedby="revoke-key-description"
      >
        <DialogTitle id="revoke-key-title">Revoke API key?</DialogTitle>
        <DialogContent>
          <DialogContentText id="revoke-key-description">
            Revoke “{confirmation?.name}”? Integrations using this key will lose
            access immediately. This cannot be undone. Its history will remain.
          </DialogContentText>
          {revokeError && (
            <Alert severity="error">
              Unable to revoke API key. Check your connection and try again.
            </Alert>
          )}
        </DialogContent>
        <DialogActions>
          <Button
            ref={cancelButton}
            autoFocus
            disabled={pending}
            onClick={() => setConfirmation(null)}
          >
            Cancel
          </Button>
          <Button
            color="error"
            disabled={pending}
            onClick={() => void revoke()}
          >
            Revoke key
          </Button>
        </DialogActions>
      </Dialog>
    </Stack>
  );
}
