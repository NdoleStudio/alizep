"use client";

import { Stack, Typography } from "@mui/material";
import { OrganisationBoundary } from "@/components/OrganisationBoundary";
import { DailyReport } from "@/components/DailyReport";
import { MonthlyReport } from "@/components/MonthlyReport";

export default function ReportsPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Daily movements</Typography>
      <OrganisationBoundary>
        <DailyReport />
        <MonthlyReport />
      </OrganisationBoundary>
    </Stack>
  );
}
