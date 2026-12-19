"use client";

import { useAuth } from "@clerk/react";
import { CssBaseline, ThemeProvider } from "@mui/material";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { useEffect, useState, type ReactNode } from "react";
import theme from "@/components/ThemeRegistry/theme";

function QueryScope({ children }: { children: ReactNode }) {
  const [client] = useState(
    () =>
      new QueryClient({
        defaultOptions: {
          queries: { retry: false },
          mutations: { retry: false },
        },
      }),
  );
  useEffect(
    () => () => {
      void client.cancelQueries();
      client.clear();
    },
    [client],
  );
  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}

export function Providers({ children }: { children: ReactNode }) {
  const { userId, orgId, sessionId, orgRole, isLoaded, isSignedIn } = useAuth();
  const scope = JSON.stringify([
    isLoaded,
    isSignedIn,
    userId,
    sessionId,
    orgId,
    orgRole,
  ]);
  return (
    <ThemeProvider theme={theme}>
      <CssBaseline />
      <QueryScope key={scope}>{children}</QueryScope>
    </ThemeProvider>
  );
}
