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
        <Box
          key={label}
          sx={{
            minWidth: 0,
            display: "flex",
            flexDirection: "column",
            justifyContent: "space-between",
            gap: 0.5,
          }}
        >
          <Typography component="dt" variant="body2" color="text.secondary">
            {label}
          </Typography>
          <Typography
            component="dd"
            sx={{
              m: 0,
              fontSize: { xs: "1.125rem", md: "1.25rem" },
              fontWeight: label === "Operating profit" ? 600 : 500,
              color:
                label === "Operating profit" ? "primary.main" : "text.primary",
              fontVariantNumeric: "tabular-nums",
              overflowWrap: "anywhere",
            }}
          >
            {value}{" "}
            <Box
              component="span"
              sx={{
                fontSize: "0.875rem",
                fontWeight: 400,
                color: "text.secondary",
              }}
            >
              {currency}
            </Box>
          </Typography>
        </Box>
      ))}
    </Box>
  );
}
