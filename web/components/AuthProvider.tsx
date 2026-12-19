"use client";

import { ClerkProvider } from "@clerk/react";
import type { ReactNode } from "react";

// The Next SDK imports Server Actions, which cannot be included in output: "export".
export function AuthProvider({ children }: { children: ReactNode }) {
  const publishableKey = process.env.NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY;
  if (!publishableKey)
    throw new Error("NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY is required");
  return (
    <ClerkProvider
      publishableKey={publishableKey}
      afterSignOutUrl="/"
      signInFallbackRedirectUrl="/dashboard/"
      signUpFallbackRedirectUrl="/dashboard/"
      appearance={{
        variables: {
          colorPrimary: "#90caf9",
          colorPrimaryForeground: "#121212",
          colorBackground: "#121212",
          colorForeground: "#ffffff",
          colorMutedForeground: "#b3b3b3",
          colorInput: "#1e1e1e",
          colorInputForeground: "#ffffff",
          fontFamily:
            'system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif',
        },
      }}
    >
      {children}
    </ClerkProvider>
  );
}
