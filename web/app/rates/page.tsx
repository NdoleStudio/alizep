"use client";

import { Stack, Typography } from "@mui/material";
import { OrganisationBoundary } from "@/components/OrganisationBoundary";
import { RateSchedule } from "@/components/RateSchedule";

export default function RatesPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Exchange rates</Typography>
      <OrganisationBoundary>
        <RateSchedule />
      </OrganisationBoundary>
    </Stack>
  );
}
