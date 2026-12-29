"use client";

import { Stack, Typography } from "@mui/material";
import { WorkspaceBoundary } from "@/components/WorkspaceBoundary";
import { DailyReport } from "@/components/DailyReport";

export default function ReportsPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Daily movements</Typography>
      <WorkspaceBoundary>
        <DailyReport />
      </WorkspaceBoundary>
    </Stack>
  );
}
