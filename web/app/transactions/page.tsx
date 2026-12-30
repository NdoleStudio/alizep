"use client";

import { Stack, Typography } from "@mui/material";
import { OrganisationBoundary } from "@/components/OrganisationBoundary";
import { Transactions } from "@/components/Transactions";

export default function TransactionsPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Transactions</Typography>
      <OrganisationBoundary>
        <Transactions />
      </OrganisationBoundary>
    </Stack>
  );
}
