"use client";

import { Button, Stack, Typography } from "@mui/material";
import { WorkspaceBoundary } from "@/components/WorkspaceBoundary";
import { WorkspaceDetails } from "@/components/WorkspaceDetails";
import { OnboardingForm } from "@/components/OnboardingForm";
import { WalletOverview } from "@/components/WalletOverview";
import { MonthlyReport } from "@/components/MonthlyReport";

export default function DashboardPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Dashboard</Typography>
      <WorkspaceBoundary onboarding={<OnboardingForm />}>
        <WalletOverview />
        <Button
          variant="outlined"
          href="/accounts/"
          sx={{ alignSelf: "flex-start" }}
        >
          View accounts
        </Button>
        <MonthlyReport readOnly />
        <WorkspaceDetails />
      </WorkspaceBoundary>
    </Stack>
  );
}
