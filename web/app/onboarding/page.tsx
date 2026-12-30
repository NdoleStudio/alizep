"use client";

import { Button, Stack, Typography } from "@mui/material";
import { WorkspaceBoundary } from "@/components/WorkspaceBoundary";
import { WorkspaceDetails } from "@/components/WorkspaceDetails";
import { OnboardingForm } from "@/components/OnboardingForm";

export default function OnboardingPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Organisation accounting settings</Typography>
      <WorkspaceBoundary onboarding={<OnboardingForm />}>
        <Typography>
          Accounting is already set up for this organisation.
        </Typography>
        <WorkspaceDetails />
        <Button
          href="/dashboard/"
          variant="contained"
          sx={{ alignSelf: "flex-start" }}
        >
          Open dashboard
        </Button>
      </WorkspaceBoundary>
    </Stack>
  );
}
