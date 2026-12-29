"use client";

import { useAuth } from "@clerk/react";
import { Alert, Box, Button, Stack, Typography } from "@mui/material";
import { useInfiniteQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useWorkspace } from "@/components/WorkspaceBoundary";
import { useApi } from "@/lib/use-api";

const labels = new Map([
  ["workspace.created", "Workspace created"],
  ["key.created", "Integration key created"],
  ["key.revoked", "Integration key revoked"],
  ["journalGroup.created", "Transaction group posted"],
  ["journalGroup.inserted", "Historical transaction group posted"],
  ["journal.appended", "Journal appended"],
  ["journal.inserted", "Historical journal appended"],
  ["journals.corrected", "Journals corrected"],
  ["correctionJob.requested", "Background correction requested"],
  ["correctionJob.resumed", "Background correction resumed"],
  ["correctionJob.completed", "Background correction completed"],
  ["account.created", "Account created"],
  ["account.archived", "Account archived"],
  ["account.restored", "Account restored"],
  ["rate.previewed", "Exchange rate previewed"],
  ["rate.confirmed", "Exchange rate confirmed"],
  ["dailyMovements.published", "Daily report published"],
  ["reportJob.requested", "Report queued"],
  ["reportMonth.requested", "Monthly reports requested"],
  ["reportJob.resumed", "Report resumed"],
  ["reportJob.completed", "Background report completed"],
]);

export function AuditHistory() {
  const [open, setOpen] = useState(false);
  const { id, timeZone } = useWorkspace();
  const admin = useAuth().orgRole === "org:admin";
  const api = useApi();
  const history = useInfiniteQuery({
    queryKey: ["audit", id],
    enabled: admin && open,
    initialPageParam: undefined as string | undefined,
    queryFn: async ({ pageParam, signal }) =>
      (
        await api.organisations.listAuditEvents(
          id,
          { after: pageParam },
          { signal },
        )
      ).data,
    getNextPageParam: (page) => page.next ?? undefined,
  });
  if (!admin) return null;
  const dates = new Intl.DateTimeFormat(undefined, {
    dateStyle: "medium",
    timeStyle: "medium",
    timeZone,
  });
  return (
    <Stack spacing={2} sx={{ alignItems: "flex-start" }}>
      <Button
        variant="outlined"
        aria-expanded={open}
        onClick={() => setOpen(!open)}
      >
        {open ? "Hide audit history" : "Show audit history"}
      </Button>
      {open && (
        <Stack spacing={2} sx={{ width: "100%", overflowWrap: "anywhere" }}>
          <Typography variant="h2">Audit history</Typography>
          <Typography color="text.secondary">
            Newest first · {timeZone}
          </Typography>
          {history.isPending && (
            <Typography role="status">Loading events…</Typography>
          )}
          {history.data?.pages[0].items.length === 0 && (
            <Typography>No events recorded.</Typography>
          )}
          {history.data?.pages
            .flatMap((page) => page.items)
            .map((event) => (
              <Box
                key={event.id}
                sx={{ borderTop: 1, borderColor: "divider", pt: 1.5 }}
              >
                <Typography sx={{ fontWeight: 600 }}>
                  {labels.get(event.action) ?? event.action}
                </Typography>
                <Typography
                  variant="body2"
                  color="text.secondary"
                  component="time"
                  dateTime={event.recordedAt}
                >
                  {dates.format(new Date(event.recordedAt))}
                </Typography>
                <Typography variant="body2">
                  {event.action === "reportJob.completed" ||
                  event.action === "correctionJob.completed"
                    ? "Requested by"
                    : "Actor"}
                  : {event.actorId}
                </Typography>
                <Typography variant="body2">
                  Target: {event.targetId}
                </Typography>
              </Box>
            ))}
          {history.isError ? (
            <Alert
              severity="error"
              action={
                <Button
                  onClick={() =>
                    void (history.isFetchNextPageError
                      ? history.fetchNextPage()
                      : history.refetch())
                  }
                >
                  Retry
                </Button>
              }
            >
              Could not load audit history.
            </Alert>
          ) : (
            history.hasNextPage && (
              <Button
                disabled={history.isFetching}
                onClick={() => void history.fetchNextPage()}
              >
                Load older events
              </Button>
            )
          )}
        </Stack>
      )}
    </Stack>
  );
}
