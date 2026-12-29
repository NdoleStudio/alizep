"use client";

import { Stack, Typography } from "@mui/material";
import { WorkspaceBoundary } from "@/components/WorkspaceBoundary";
import { AccountChart } from "@/components/AccountChart";

export default function AccountsPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Accounts</Typography>
      <WorkspaceBoundary>
        <AccountChart />
      </WorkspaceBoundary>
    </Stack>
  );
}
