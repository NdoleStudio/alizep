"use client";

import { Stack, Typography } from "@mui/material";
import { OrganisationBoundary } from "@/components/OrganisationBoundary";
import { AccountChart } from "@/components/AccountChart";

export default function AccountsPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Accounts</Typography>
      <OrganisationBoundary>
        <AccountChart />
      </OrganisationBoundary>
    </Stack>
  );
}
