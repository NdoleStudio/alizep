"use client";

import { Stack, Typography } from "@mui/material";
import { WorkspaceBoundary } from "@/components/WorkspaceBoundary";
import { WorkspaceDetails } from "@/components/WorkspaceDetails";

export default function DashboardPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Workspace</Typography>
      <WorkspaceBoundary>
        <WorkspaceDetails />
        <Typography color="text.secondary">
          Your workspace configuration is ready. Financial activity is not part
          of this foundation.
        </Typography>
      </WorkspaceBoundary>
    </Stack>
  );
}
