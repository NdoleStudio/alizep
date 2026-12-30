"use client";

import { useAuth } from "@clerk/react";
import { Button, Stack, Typography } from "@mui/material";
import { SignInControl } from "@/components/AppShell";
import { LoadingState } from "@/components/OrganisationBoundary";

export default function Home() {
  const { isLoaded, isSignedIn } = useAuth();
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Alizep</Typography>
      <Typography>
        {isSignedIn
          ? "Open the dashboard to manage your organisation’s accounts."
          : "Sign in to manage your organisation’s accounts."}
      </Typography>
      {!isLoaded ? (
        <LoadingState>Loading sign-in…</LoadingState>
      ) : (
        <div>
          {isSignedIn ? (
            <Button href="/dashboard/" variant="contained">
              Open dashboard
            </Button>
          ) : (
            <SignInControl />
          )}
        </div>
      )}
    </Stack>
  );
}
