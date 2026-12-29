"use client";

import { Stack, Typography } from "@mui/material";
import { WorkspaceBoundary } from "@/components/WorkspaceBoundary";
import { RateSchedule } from "@/components/RateSchedule";

export default function RatesPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Exchange rates</Typography>
      <WorkspaceBoundary>
        <RateSchedule />
      </WorkspaceBoundary>
    </Stack>
  );
}
