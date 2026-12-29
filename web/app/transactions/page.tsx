"use client";

import { Stack, Typography } from "@mui/material";
import { WorkspaceBoundary } from "@/components/WorkspaceBoundary";
import { Transactions } from "@/components/Transactions";

export default function TransactionsPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Transactions</Typography>
      <WorkspaceBoundary>
        <Transactions />
      </WorkspaceBoundary>
    </Stack>
  );
}
