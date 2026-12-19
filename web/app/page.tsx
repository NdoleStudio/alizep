"use client";

import { useAuth } from "@clerk/react";
import { Button, Stack, Typography } from "@mui/material";
import { SignInControl } from "@/components/AppShell";
import { LoadingState } from "@/components/WorkspaceBoundary";

export default function Home() {
  const { isLoaded, isSignedIn } = useAuth();
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Alizep</Typography>
      <Typography>
        Sign in to choose an organisation and access its workspace
        configuration.
      </Typography>
      {!isLoaded ? (
        <LoadingState>Loading sign-in…</LoadingState>
      ) : (
        <div>
          {isSignedIn ? (
            <Button href="/dashboard/" variant="contained">
              Open workspace
            </Button>
          ) : (
            <SignInControl />
          )}
        </div>
      )}
    </Stack>
  );
}
