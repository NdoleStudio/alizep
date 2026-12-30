"use client";

import { Button, Stack, Typography } from "@mui/material";
import { OrganisationBoundary } from "@/components/OrganisationBoundary";
import { OrganisationDetails } from "@/components/OrganisationDetails";
import { OnboardingForm } from "@/components/OnboardingForm";
import { WalletOverview } from "@/components/WalletOverview";
import { MonthlyReport } from "@/components/MonthlyReport";

export default function DashboardPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Dashboard</Typography>
      <OrganisationBoundary onboarding={<OnboardingForm />}>
        <WalletOverview />
        <Button
          variant="outlined"
          href="/accounts/"
          sx={{ alignSelf: "flex-start" }}
        >
          View accounts
        </Button>
        <MonthlyReport readOnly />
        <OrganisationDetails />
      </OrganisationBoundary>
    </Stack>
  );
}
