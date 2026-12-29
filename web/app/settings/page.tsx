"use client";

import { OrganizationProfile } from "@clerk/react";
import { Box, Stack, Typography } from "@mui/material";
import {
  WorkspaceBoundary,
  useWorkspace,
} from "@/components/WorkspaceBoundary";
import { WorkspaceDetails } from "@/components/WorkspaceDetails";
import { ApiKeyManager } from "@/components/ApiKeyManager";
import { AuditHistory } from "@/components/AuditHistory";

function WorkspaceKeys() {
  const workspace = useWorkspace();
  return <ApiKeyManager organisationId={workspace.id} />;
}

export default function SettingsPage() {
  return (
    <Stack spacing={3}>
      <Typography variant="h1">Settings</Typography>
      <WorkspaceBoundary>
        <Typography variant="h2">Workspace configuration</Typography>
        <WorkspaceDetails />
        <Typography color="text.secondary">
          Workspace settings are read-only. Clerk manages organisation
          memberships and roles.
        </Typography>
        <Typography variant="h2">Organisation</Typography>
        <Box sx={{ minWidth: 0, maxWidth: "100%" }}>
          <OrganizationProfile routing="hash" />
        </Box>
        <Typography variant="h2">Integration keys</Typography>
        <WorkspaceKeys />
        <AuditHistory />
      </WorkspaceBoundary>
    </Stack>
  );
}
