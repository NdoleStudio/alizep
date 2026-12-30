"use client";

import { CreateOrganization, useAuth } from "@clerk/react";
import { Alert, Button, Stack, Typography } from "@mui/material";
import { useQuery } from "@tanstack/react-query";
import { createContext, useContext, type ReactNode } from "react";
import { ApiError } from "@/lib/api";
import { validateApiUrl } from "@/lib/api-config";
import { useApi } from "@/lib/use-api";
import type { OrganisationResponse } from "@/lib/generated/api";
import { SignInControl } from "@/components/AppShell";

const OrganisationContext = createContext<OrganisationResponse | null>(null);
export const organisationKey = (
  userId: string | null | undefined,
  orgId: string | null | undefined,
) => ["organisation", userId, orgId] as const;

export function useOrganisation() {
  const organisation = useContext(OrganisationContext);
  if (!organisation) throw new Error("OrganisationBoundary is required");
  return organisation;
}

export function LoadingState({ children }: { children: ReactNode }) {
  return (
    <Typography role="status" aria-live="polite">
      {children}
    </Typography>
  );
}

export function OrganisationError({
  error,
  retry,
}: {
  error: unknown;
  retry: () => void;
}) {
  const status = error instanceof ApiError ? error.status : 0;
  const title =
    {
      401: "Sign in again",
      403: "Access denied",
      404: "Organisation unavailable",
      503: "Service temporarily unavailable",
    }[status] ?? "Unable to load organisation";
  const message =
    {
      401: "Your session could not be verified. Use your account menu to sign out and sign in again.",
      403: "Your current role cannot access this organisation. Contact an admin.",
      404: "This organisation is unavailable. Choose another organisation or contact an admin.",
      503: "A required service is unavailable. Please try again shortly.",
    }[status] ??
    "Check your connection and try again. No accounting settings have been changed.";
  return (
    <Stack spacing={2}>
      <Alert severity="error">
        <strong>{title}</strong>
        <br />
        {message}
      </Alert>
      <Button onClick={retry} sx={{ alignSelf: "flex-start" }}>
        Try again
      </Button>
    </Stack>
  );
}

function OrganisationQuery({
  children,
  onboarding,
}: {
  children: ReactNode;
  onboarding?: ReactNode;
}) {
  const { userId, orgId, orgRole } = useAuth();
  const api = useApi();
  const query = useQuery({
    queryKey: organisationKey(userId, orgId),
    queryFn: async ({ signal }) => {
      const { data } = await api.organisations.getCurrentOrganisation({
        signal,
      });
      if (data.clerkOrganisationId !== orgId)
        throw new Error("Organisation identity mismatch");
      return data;
    },
  });
  if (query.isPending)
    return <LoadingState>Loading organisation…</LoadingState>;
  if (query.error) {
    if (
      query.error instanceof ApiError &&
      query.error.status === 404 &&
      query.error.code === "organisation_not_initialised"
    ) {
      if (orgRole !== "org:admin")
        return (
          <Alert severity="info">
            An admin must set up accounting for this organisation.
          </Alert>
        );
      return (
        onboarding ?? (
          <Stack spacing={2}>
            <Typography>
              Choose a base currency and time zone for this organisation first.
            </Typography>
            <Button
              href="/onboarding/"
              variant="contained"
              sx={{ alignSelf: "flex-start" }}
            >
              Set up accounting
            </Button>
          </Stack>
        )
      );
    }
    return (
      <OrganisationError
        error={query.error}
        retry={() => {
          void query.refetch();
        }}
      />
    );
  }
  return (
    <OrganisationContext.Provider value={query.data}>
      {children}
    </OrganisationContext.Provider>
  );
}

export function OrganisationBoundary({
  children,
  onboarding,
}: {
  children: ReactNode;
  onboarding?: ReactNode;
}) {
  const { isLoaded, isSignedIn, orgId } = useAuth();
  if (!isLoaded) return <LoadingState>Loading sign-in…</LoadingState>;
  if (!isSignedIn)
    return (
      <Stack spacing={2}>
        <Typography>Sign in to access your organisation.</Typography>
        <BoxedSignIn />
      </Stack>
    );
  if (!orgId)
    return (
      <Stack spacing={3}>
        <Typography variant="h2">Choose an organisation</Typography>
        <Typography>
          Select an organisation from the menu or create one for your business.
          Use a separate organisation for each business.
        </Typography>
        <CreateOrganization
          routing="hash"
          afterCreateOrganizationUrl="/dashboard/"
        />
      </Stack>
    );
  try {
    validateApiUrl(process.env.NEXT_PUBLIC_API_URL);
  } catch {
    return (
      <Alert severity="error">
        The API connection is not configured. Ask the site administrator to
        configure NEXT_PUBLIC_API_URL and rebuild the site.
      </Alert>
    );
  }
  return (
    <OrganisationQuery onboarding={onboarding}>{children}</OrganisationQuery>
  );
}

function BoxedSignIn() {
  return (
    <div>
      <SignInControl />
    </div>
  );
}
