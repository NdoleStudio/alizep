"use client";

import { Box, Typography } from "@mui/material";
import { useWorkspace } from "@/components/WorkspaceBoundary";

export function WorkspaceDetails() {
  const workspace = useWorkspace();
  return (
    <Box
      component="dl"
      sx={{
        m: 0,
        display: "grid",
        gridTemplateColumns: { xs: "1fr", sm: "12rem 1fr" },
        gap: 1,
      }}
    >
      {Object.entries({
        "Alizep organisation ID": workspace.id,
        "Base currency": workspace.baseCurrency,
        "Time zone": workspace.timeZone,
      }).map(([label, value]) => (
        <Box key={label} sx={{ display: "contents" }}>
          <Typography component="dt" color="text.secondary">
            {label}
          </Typography>
          <Typography
            component="dd"
            sx={{ m: 0, mb: 2, overflowWrap: "anywhere" }}
          >
            {value}
          </Typography>
        </Box>
      ))}
    </Box>
  );
}
