"use client";

import { Alert, Box, Button, Stack, Typography } from "@mui/material";
import { useQuery } from "@tanstack/react-query";
import { useOrganisation } from "@/components/OrganisationBoundary";
import { OperatingSummary } from "@/components/OperatingSummary";
import { useApi } from "@/lib/use-api";

export function WalletOverview() {
  const { id, timeZone } = useOrganisation();
  const api = useApi();
  const balances = useQuery({
    queryKey: ["accounts", id, "wallet-overview"],
    queryFn: async ({ signal }) =>
      (await api.reports.getWalletOverview(id, { signal })).data,
  });
  const report = balances.data;
  const missing = report?.currencies
    .filter((x) => x.marketValue === null)
    .map((x) => x.currency);
  const base = (value: string | null) =>
    value === null ? "Unavailable" : `${value} ${report?.baseCurrency}`;
  return (
    <Stack
      spacing={2}
      sx={{ fontVariantNumeric: "tabular-nums", overflowWrap: "anywhere" }}
    >
      <Stack
        direction="row"
        sx={{ alignItems: "center", gap: 1, flexWrap: "wrap" }}
      >
        <Typography variant="h2" sx={{ mr: "auto" }}>
          Wallet balances
        </Typography>
        <Button
          disabled={balances.isFetching}
          onClick={() => void balances.refetch()}
        >
          Refresh balances
        </Button>
      </Stack>
      {balances.isPending && (
        <Typography role="status">Loading balances…</Typography>
      )}
      {balances.isError && (
        <Alert severity="error">
          {report ? "Balances may be out of date." : "Could not load balances."}{" "}
          Refresh to retry.
        </Alert>
      )}
      {report &&
        (report.currencies.length === 0 ? (
          <Typography>No active wallets in this organisation.</Typography>
        ) : (
          <>
            <Typography variant="body2" color="text.secondary">
              {new Date(report.at).toLocaleString(undefined, { timeZone })} ·{" "}
              {timeZone} · Revision {report.revision}
            </Typography>
            {!!missing?.length && (
              <Alert severity="warning">
                Missing reporting rate: {missing.join(", ")}. The total market
                value is unavailable.
              </Alert>
            )}
            <Box
              component="dl"
              sx={{
                display: "grid",
                gap: 2,
                gridTemplateColumns: {
                  xs: "1fr 1fr",
                  md: "repeat(3,minmax(0,1fr))",
                },
              }}
            >
              {[
                ["Market value", base(report.marketValue)],
                ["Book value", base(report.book)],
                ["Unrealised FX", base(report.unrealisedFx)],
              ].map(([label, value], index) => (
                <Box
                  key={label}
                  sx={{
                    gridColumn:
                      index === 0 ? { xs: "1 / -1", md: "auto" } : "auto",
                    minWidth: 0,
                  }}
                >
                  <Typography
                    component="dt"
                    variant="body2"
                    color="text.secondary"
                  >
                    {label}
                  </Typography>
                  <Typography
                    component="dd"
                    sx={{
                      m: 0,
                      fontWeight: 600,
                      fontSize: index === 0 ? "1.5rem" : "1.125rem",
                    }}
                  >
                    {value}
                  </Typography>
                </Box>
              ))}
            </Box>
            {report.currencies.map((row) => (
              <Box
                key={row.currency}
                sx={{
                  display: "grid",
                  gridTemplateColumns: "repeat(2,minmax(0,1fr))",
                  gap: 1,
                  pt: 1.5,
                  borderTop: 1,
                  borderColor: "divider",
                }}
              >
                <Typography sx={{ fontWeight: 600 }}>
                  {row.native} {row.currency}
                </Typography>
                <Typography sx={{ textAlign: "right" }}>
                  {base(row.marketValue)}
                </Typography>
                <Typography variant="body2" color="text.secondary">
                  {row.wallets} {row.wallets === 1 ? "wallet" : "wallets"}
                </Typography>
                <Typography
                  variant="body2"
                  color="text.secondary"
                  sx={{ textAlign: "right" }}
                >
                  Book: {base(row.book)}
                </Typography>
              </Box>
            ))}
          </>
        ))}
      {report && <AllTimeResults revision={report.revision} />}
    </Stack>
  );
}

function AllTimeResults({ revision }: { revision: string | number }) {
  const { id, baseCurrency } = useOrganisation();
  const api = useApi();
  const allTime = useQuery({
    queryKey: ["accounts", id, "all-time-operating", revision],
    queryFn: async ({ signal }) => {
      const { data } = await api.reports.getAllTimeOperating(
        id,
        { revision },
        { signal },
      );
      if (
        !data?.operating ||
        String(data.revision) !== String(revision) ||
        data.baseCurrency !== baseCurrency
      )
        throw new Error("Inconsistent operating results");
      return data.operating;
    },
  });
  return (
    <Stack
      component="section"
      aria-labelledby="all-time-results"
      spacing={1}
      sx={{ borderTop: 1, borderColor: "divider", pt: 2 }}
    >
      <Typography variant="h2" id="all-time-results">
        All-time results
      </Typography>
      <Typography variant="body2" color="text.secondary">
        Revision {revision} · Operating profit excludes realised FX
      </Typography>
      {allTime.isPending ? (
        <Typography role="status">Loading all-time results…</Typography>
      ) : allTime.isError ? (
        <Alert
          severity="error"
          action={<Button onClick={() => void allTime.refetch()}>Retry</Button>}
        >
          Unable to load all-time results.
        </Alert>
      ) : (
        <OperatingSummary totals={allTime.data} currency={baseCurrency} />
      )}
    </Stack>
  );
}
