"use client";

import {
  ClerkFailed,
  OrganizationSwitcher,
  SignInButton,
  UserButton,
  useAuth,
} from "@clerk/react";
import {
  Alert,
  Box,
  Button,
  Container,
  Link,
  Stack,
  Typography,
} from "@mui/material";
import type { ReactNode } from "react";

export function SignInControl() {
  return (
    <SignInButton mode="modal">
      <Button variant="contained">Sign in</Button>
    </SignInButton>
  );
}

export function AppShell({ children }: { children: ReactNode }) {
  const { isLoaded, isSignedIn } = useAuth();
  return (
    <>
      <Link href="#main-content" className="skip-link">
        Skip to content
      </Link>
      <Box
        component="header"
        sx={{ borderBottom: 1, borderColor: "divider", py: 2 }}
      >
        <Container maxWidth="lg">
          <Stack
            direction="row"
            sx={{ alignItems: "center", gap: 2, flexWrap: "wrap" }}
          >
            <Link
              href="/"
              color="inherit"
              underline="none"
              sx={{ fontSize: "1.25rem", fontWeight: 700 }}
            >
              Alizep
            </Link>
            <Stack
              component="nav"
              aria-label="Main navigation"
              direction="row"
              sx={{ flexGrow: 1, gap: 2 }}
            >
              <Link href="/dashboard/">Workspace</Link>
              <Link href="/settings/">Settings</Link>
            </Stack>
            {isLoaded && isSignedIn && (
              <>
                <OrganizationSwitcher
                  hidePersonal
                  organizationProfileMode="modal"
                  afterSelectOrganizationUrl="/dashboard/"
                  afterCreateOrganizationUrl="/onboarding/"
                />
                <UserButton />
              </>
            )}
          </Stack>
        </Container>
      </Box>
      <Container
        component="main"
        id="main-content"
        tabIndex={-1}
        maxWidth="md"
        sx={{ py: { xs: 4, md: 6 } }}
      >
        <ClerkFailed>
          <Alert severity="error" sx={{ mb: 3 }}>
            Sign-in service could not load. Check your connection and reload
            this page.
          </Alert>
        </ClerkFailed>
        {children}
      </Container>
      <Container component="footer" maxWidth="md" sx={{ pb: 4 }}>
        <Typography variant="body2" color="text.secondary">
          Alizep · Workspace configuration
        </Typography>
      </Container>
    </>
  );
}
