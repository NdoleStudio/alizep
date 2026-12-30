"use client";

import { Button, Stack, Typography } from "@mui/material";
import { OrganisationBoundary } from "@/components/OrganisationBoundary";
import { OrganisationDetails } from "@/components/OrganisationDetails";
import { OnboardingForm } from "@/components/OnboardingForm";

export default function OnboardingPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Organisation accounting settings</Typography>
      <OrganisationBoundary onboarding={<OnboardingForm />}>
        <Typography>
          Accounting is already set up for this organisation.
        </Typography>
        <OrganisationDetails />
        <Button
          href="/dashboard/"
          variant="contained"
          sx={{ alignSelf: "flex-start" }}
        >
          Open dashboard
        </Button>
      </OrganisationBoundary>
    </Stack>
  );
}
