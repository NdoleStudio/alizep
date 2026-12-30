"use client";

import { useAuth } from "@clerk/react";
import {
  Alert,
  Button,
  MenuItem,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import type { CreateOrganisationRequest } from "@/lib/generated/api";
import { organisationKey } from "@/components/OrganisationBoundary";

export function OnboardingForm() {
  const { userId, orgId, orgRole } = useAuth();
  const api = useApi();
  const client = useQueryClient();
  const [baseCurrency, setBaseCurrency] = useState("XAF");
  const [timeZone, setTimeZone] = useState("");
  const request = useRef<AbortController | null>(null);
  const submitting = useRef(false);
  const errorFocus = useRef<HTMLDivElement>(null);
  const mutation = useMutation({
    mutationFn: async (settings: CreateOrganisationRequest) => {
      const controller = new AbortController();
      request.current = controller;
      const { data } = await api.organisations.createCurrentOrganisation(
        settings,
        { signal: controller.signal },
      );
      controller.signal.throwIfAborted();
      if (data.clerkOrganisationId !== orgId)
        throw new Error("Organisation identity mismatch");
      return data;
    },
    onSuccess: (data) => {
      client.setQueryData(organisationKey(userId, orgId), data);
    },
    onSettled: () => {
      submitting.current = false;
    },
  });
  useEffect(
    () => () => {
      request.current?.abort();
    },
    [],
  );
  useEffect(() => {
    if (mutation.error) errorFocus.current?.focus();
  }, [mutation.error]);
  const error = mutation.error;
  const fields = error instanceof ApiError ? error.fieldErrors : {};
  const fieldError = (name: string) =>
    (fields[name] ?? fields[name[0].toUpperCase() + name.slice(1)])?.join(" ");
  const message =
    error instanceof ApiError && error.status === 409
      ? "This organisation already has different settings. Open the dashboard to review them; nothing was replaced."
      : error instanceof ApiError && error.status === 403
        ? "Access denied. Only an organisation admin can set up accounting."
        : error instanceof ApiError && error.status === 401
          ? "Sign in again. Your session could not be verified."
          : error instanceof ApiError && error.status === 503
            ? "Service temporarily unavailable. Try again shortly."
            : "Unable to save accounting settings. Check the settings and your connection, then try again.";
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (submitting.current) return;
    if (orgRole !== "org:admin") return;
    submitting.current = true;
    mutation.mutate({ baseCurrency, timeZone: timeZone.trim() });
  }
  return (
    <Stack
      component="form"
      onSubmit={submit}
      spacing={3}
      sx={{ maxWidth: "32rem" }}
    >
      <Typography>
        Choose the base currency and time zone for this organisation. You cannot
        change them after saving.
      </Typography>
      {error && (
        <Alert severity="error" ref={errorFocus} tabIndex={-1}>
          {message}
          {error instanceof ApiError && error.status === 409 && (
            <Button href="/dashboard/">Open dashboard</Button>
          )}
        </Alert>
      )}
      <TextField
        select
        label="Base currency"
        value={baseCurrency}
        onChange={(event) => setBaseCurrency(event.target.value)}
        disabled={mutation.isPending}
        error={!!fieldError("baseCurrency")}
        helperText={
          fieldError("baseCurrency") ??
          "Used for book values and financial reports."
        }
      >
        {["XAF", "NGN", "USD", "EUR"].map((currency) => (
          <MenuItem key={currency} value={currency}>
            {currency}
          </MenuItem>
        ))}
      </TextField>
      <TextField
        label="Time zone"
        value={timeZone}
        onChange={(event) => setTimeZone(event.target.value)}
        required
        disabled={mutation.isPending}
        error={!!fieldError("timeZone")}
        helperText={
          fieldError("timeZone") ??
          "Use an IANA time zone, for example Africa/Douala or UTC."
        }
        autoComplete="off"
      />
      <Button
        type="submit"
        variant="contained"
        disabled={mutation.isPending || !timeZone.trim()}
        sx={{ alignSelf: "flex-start" }}
      >
        {mutation.isPending ? "Saving…" : "Save accounting settings"}
      </Button>
      {mutation.isPending && (
        <Typography role="status">Saving accounting settings…</Typography>
      )}
    </Stack>
  );
}
