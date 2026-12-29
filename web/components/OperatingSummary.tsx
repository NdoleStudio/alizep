import { Box, Typography } from "@mui/material";
import type { OperatingTotals } from "@/lib/generated/api";

export function OperatingSummary({
  totals,
  currency,
}: {
  totals: OperatingTotals;
  currency: string;
}) {
  return (
    <Box
      component="dl"
      sx={{
        display: "grid",
        gap: 2,
        py: 1,
        gridTemplateColumns: {
          xs: "repeat(2,minmax(0,1fr))",
          md: "repeat(4,minmax(0,1fr))",
        },
      }}
    >
      {[
        ["Income", totals.income],
        ["Expenses", totals.expenses],
        ["Operating profit", totals.profit],
        ["Realised FX", totals.realisedFx],
      ].map(([label, value]) => (
        <Box key={label}>
          <Typography component="dt" variant="body2" color="text.secondary">
            {label}
          </Typography>
          <Typography
            component="dd"
            sx={{
              m: 0,
              fontWeight: 600,
              fontVariantNumeric: "tabular-nums",
              overflowWrap: "anywhere",
            }}
          >
            {value} {currency}
          </Typography>
        </Box>
      ))}
    </Box>
  );
}
