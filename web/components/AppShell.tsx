"use client";

import {
  ClerkFailed,
  OrganizationSwitcher,
  SignInButton,
  SignOutButton,
  UserButton,
  useAuth,
} from "@clerk/react";
import {
  Alert,
  Box,
  Button,
  Container,
  Drawer,
  IconButton,
  Link,
  Stack,
  Typography,
  useMediaQuery,
} from "@mui/material";
import Close from "@mui/icons-material/Close";
import AssessmentOutlined from "@mui/icons-material/AssessmentOutlined";
import ReceiptLongOutlined from "@mui/icons-material/ReceiptLongOutlined";
import CurrencyExchange from "@mui/icons-material/CurrencyExchange";
import AccountBalanceOutlined from "@mui/icons-material/AccountBalanceOutlined";
import HomeOutlined from "@mui/icons-material/HomeOutlined";
import Logout from "@mui/icons-material/Logout";
import Menu from "@mui/icons-material/Menu";
import SettingsOutlined from "@mui/icons-material/SettingsOutlined";
import { useState, useSyncExternalStore, type ReactNode } from "react";

const links = [
  { href: "/dashboard/", label: "Dashboard", icon: HomeOutlined },
  { href: "/accounts/", label: "Accounts", icon: AccountBalanceOutlined },
  { href: "/transactions/", label: "Transactions", icon: ReceiptLongOutlined },
  { href: "/reports/", label: "Reports", icon: AssessmentOutlined },
  { href: "/rates/", label: "Exchange rates", icon: CurrencyExchange },
  { href: "/settings/", label: "Settings", icon: SettingsOutlined },
];

// Static-export navigation reloads the document; there is no router in the browser fixture.
const subscribe = () => () => {};

function OrganisationShell({ children }: { children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const desktop = useMediaQuery("(min-width:900px)");
  const path = useSyncExternalStore(
    subscribe,
    () => window.location.pathname,
    () => "",
  );
  const picker = (
    <Box
      sx={{
        minWidth: 0,
        flex: 1,
        "& .cl-organizationSwitcherTrigger": {
          maxWidth: "100%",
          color: "inherit",
        },
        "& .cl-organizationPreviewMainIdentifier": {
          color: "inherit",
          overflow: "hidden",
          textOverflow: "ellipsis",
          whiteSpace: "nowrap",
        },
      }}
    >
      <OrganizationSwitcher
        hidePersonal
        organizationProfileMode="modal"
        afterSelectOrganizationUrl="/dashboard/"
        afterCreateOrganizationUrl="/dashboard/"
      />
    </Box>
  );
  const panel = (
    <Stack
      component="aside"
      aria-label="Organisation navigation"
      sx={{
        width: "min(264px, 88vw)",
        height: "100dvh",
        position: "sticky",
        top: 0,
        bgcolor: "#101119",
        borderRight: 1,
        borderColor: "divider",
        overflowY: "auto",
      }}
    >
      <Stack
        direction="row"
        sx={{
          alignItems: "center",
          minHeight: 72,
          px: 2,
          gap: 1,
          borderBottom: 1,
          borderColor: "divider",
        }}
      >
        {desktop ? (
          picker
        ) : (
          <Link
            href="/"
            sx={{
              mr: "auto",
              display: "flex",
              bgcolor: "#fffaf1",
              p: 0.5,
              borderRadius: 1.5,
            }}
          >
            <Box
              component="img"
              src="/img/04-accounting-mark.svg"
              alt="Alizep Accounting home"
              sx={{ height: 38, width: 38 }}
            />
          </Link>
        )}
        {!desktop && (
          <IconButton
            aria-label="Close navigation"
            onClick={() => setOpen(false)}
          >
            <Close />
          </IconButton>
        )}
      </Stack>
      <Stack
        component="nav"
        aria-label="Main navigation"
        sx={{ p: 1.5, gap: 0.5, flex: 1 }}
      >
        {links.map(({ href, label, icon: Icon }) => (
          <Button
            key={href}
            href={href}
            color="inherit"
            startIcon={<Icon />}
            aria-current={path === href ? "page" : undefined}
            sx={{
              justifyContent: "flex-start",
              minHeight: 44,
              px: 2,
              textTransform: "none",
              fontSize: "0.95rem",
              borderRadius: 2,
              color: "text.secondary",
              "&[aria-current]": { bgcolor: "#272832", color: "text.primary" },
            }}
          >
            {label}
          </Button>
        ))}
      </Stack>
      <Box sx={{ borderTop: 1, borderColor: "divider", p: 1.5 }}>
        <SignOutButton redirectUrl="/">
          <Button
            color="inherit"
            fullWidth
            startIcon={<Logout />}
            sx={{
              justifyContent: "flex-start",
              minHeight: 44,
              px: 2,
              textTransform: "none",
            }}
          >
            Sign out
          </Button>
        </SignOutButton>
      </Box>
    </Stack>
  );
  return (
    <Box sx={{ display: "flex", bgcolor: "#191a23", minHeight: "100dvh" }}>
      <Link href="#main-content" className="skip-link">
        Skip to content
      </Link>
      {desktop ? (
        panel
      ) : (
        <Drawer
          open={open}
          onClose={() => setOpen(false)}
          slotProps={{ paper: { "aria-label": "Organisation menu" } }}
        >
          {panel}
        </Drawer>
      )}
      <Box sx={{ flex: 1, minWidth: 0 }}>
        <Stack
          component="header"
          direction="row"
          sx={{
            minHeight: 72,
            px: { xs: 2, md: 4 },
            gap: 2,
            alignItems: "center",
            borderBottom: 1,
            borderColor: "divider",
          }}
        >
          {!desktop && (
            <IconButton
              aria-label="Open navigation"
              aria-expanded={open}
              onClick={() => setOpen(true)}
            >
              <Menu />
            </IconButton>
          )}
          {desktop ? (
            <Link
              href="/"
              sx={{
                display: "flex",
                mr: "auto",
                borderRadius: 1.5,
                p: 0.5,
                bgcolor: "#fffaf1",
              }}
            >
              <Box
                component="img"
                src="/img/04-accounting.svg"
                alt="Alizep Accounting home"
                sx={{ height: 38, width: "auto" }}
              />
            </Link>
          ) : (
            picker
          )}
          <UserButton />
        </Stack>
        <Container
          component="main"
          id="main-content"
          tabIndex={-1}
          maxWidth="lg"
          sx={{ py: { xs: 3, md: 6 }, px: { xs: 2, md: 5 } }}
        >
          {children}
        </Container>
      </Box>
    </Box>
  );
}

export function SignInControl() {
  return (
    <SignInButton mode="modal">
      <Button variant="contained">Sign in</Button>
    </SignInButton>
  );
}

export function AppShell({ children }: { children: ReactNode }) {
  const { isLoaded, isSignedIn } = useAuth();
  if (isLoaded && isSignedIn)
    return <OrganisationShell>{children}</OrganisationShell>;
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
              <Link href="/dashboard/">Dashboard</Link>
              <Link href="/settings/">Settings</Link>
            </Stack>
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
          Alizep · Accounting
        </Typography>
      </Container>
    </>
  );
}
