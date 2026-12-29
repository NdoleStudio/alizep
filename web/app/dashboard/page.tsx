"use client";

import { Button, Stack, Typography } from "@mui/material";
import { WorkspaceBoundary } from "@/components/WorkspaceBoundary";
import { WorkspaceDetails } from "@/components/WorkspaceDetails";

export default function DashboardPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Workspace</Typography>
      <WorkspaceBoundary>
        <WorkspaceDetails />
        <Button
          variant="outlined"
          href="/accounts/"
          sx={{ alignSelf: "flex-start" }}
        >
          View accounts
        </Button>
      </WorkspaceBoundary>
    </Stack>
  );
}
