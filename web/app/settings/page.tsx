"use client";

import { OrganizationProfile } from "@clerk/react";
import { Box, Stack, Typography } from "@mui/material";
import {
  OrganisationBoundary,
  useOrganisation,
} from "@/components/OrganisationBoundary";
import { OrganisationDetails } from "@/components/OrganisationDetails";
import { OnboardingForm } from "@/components/OnboardingForm";
import { ApiKeyManager } from "@/components/ApiKeyManager";
import { AuditHistory } from "@/components/AuditHistory";

function OrganisationKeys() {
  const organisation = useOrganisation();
  return <ApiKeyManager organisationId={organisation.id} />;
}

export default function SettingsPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Settings</Typography>
      <OrganisationBoundary onboarding={<OnboardingForm />}>
        <Typography variant="h2">Organisation accounting settings</Typography>
        <OrganisationDetails />
        <Typography color="text.secondary">
          The base currency and time zone are read-only. Clerk manages
          membership and roles.
        </Typography>
        <Typography variant="h2">Organisation</Typography>
        <Box sx={{ minWidth: 0, maxWidth: "100%" }}>
          <OrganizationProfile routing="hash" />
        </Box>
        <Typography variant="h2">Integration keys</Typography>
        <OrganisationKeys />
        <AuditHistory />
      </OrganisationBoundary>
    </Stack>
  );
}
