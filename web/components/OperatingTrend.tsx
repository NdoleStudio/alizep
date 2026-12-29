"use client";

import { Box, Button, Stack, Typography } from "@mui/material";
import { useState } from "react";
import type { MonthlyOperatingReport } from "@/lib/generated/api";

const series = {
  income: "Income",
  expenses: "Expenses",
  profit: "Operating profit",
} as const;

export function OperatingTrend({ report }: { report: MonthlyOperatingReport }) {
  const [metric, setMetric] = useState<keyof typeof series>("profit");
  const points = report.days.map((day) => ({
    date: day.date,
    amount: day.operating[metric],
    height: Number(day.operating[metric]),
  }));
  const values = points.map((point) => point.height);
  const high = Math.max(0, ...values);
  const low = Math.min(0, ...values);
  const span = high - low;
  const zero = span ? (high / span) * 100 : 50;
  return (
    <Stack spacing={1}>
      <Stack
        direction="row"
        role="group"
        aria-label="Chart measure"
        sx={{ flexWrap: "wrap", gap: 1 }}
      >
        {(Object.keys(series) as (keyof typeof series)[]).map((key) => (
          <Button
            key={key}
            size="small"
            aria-pressed={key === metric}
            variant={key === metric ? "contained" : "text"}
            onClick={() => setMetric(key)}
          >
            {series[key]}
          </Button>
        ))}
      </Stack>
      <Box
        role="img"
        aria-label={`${series[metric]} by day for ${report.month} in ${report.baseCurrency}. Exact amounts in the table below.`}
      >
        <Box
          sx={{
            height: 160,
            position: "relative",
            display: "flex",
            gap: "2px",
            alignItems: "stretch",
          }}
        >
          <Box
            sx={{
              position: "absolute",
              width: "100%",
              top: `${zero}%`,
              borderTop: 1,
              borderColor: "text.secondary",
            }}
          />
          {points.map((point) => (
            <Box
              key={point.date}
              title={`${point.date}: ${point.amount} ${report.baseCurrency}`}
              sx={{ flex: 1, position: "relative" }}
            >
              <Box
                sx={{
                  position: "absolute",
                  left: "10%",
                  width: "80%",
                  bgcolor: point.height < 0 ? "error.main" : "primary.main",
                  top: `${point.height > 0 && span ? ((high - point.height) / span) * 100 : zero}%`,
                  height: `${span ? (Math.abs(point.height) / span) * 100 : 0}%`,
                }}
              />
            </Box>
          ))}
        </Box>
        <Stack
          direction="row"
          sx={{
            justifyContent: "space-between",
            mt: 1,
            color: "text.secondary",
          }}
        >
          {points.map((point, index) => (
            <Typography
              key={point.date}
              variant="caption"
              sx={{ flex: 1, textAlign: "center" }}
            >
              {index === 0 ||
              index === points.length - 1 ||
              (index + 1) % 7 === 0
                ? point.date.slice(-2)
                : ""}
            </Typography>
          ))}
        </Stack>
      </Box>
    </Stack>
  );
}
